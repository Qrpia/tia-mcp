using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using Siemens.Simatic.Simulation.Runtime;
using TiaMcp.Infrastructure;
using TiaMcp.Tia;

namespace TiaMcp.Sim
{
    /// <summary>
    /// S7-PLCSIM Advanced through its Runtime API. Only simulated controllers: the API cannot reach real hardware.
    /// Every call holds one lock; the API itself is thread safe, but tag lists and instance handles are cached here.
    /// </summary>
    public static class PlcSimService
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, IInstance> Instances = new Dictionary<string, IInstance>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Dictionary<string, STagInfo>> TagCache =
            new Dictionary<string, Dictionary<string, STagInfo>>(StringComparer.OrdinalIgnoreCase);

        private const uint PowerTimeoutMs = 60000;
        private const uint ModeTimeoutMs = 30000;
        private const int MaxTagsPerRead = 500;

        public static T Locked<T>(Func<T> work)
        {
            lock (Gate)
            {
                EnsureRuntime();
                return work();
            }
        }

        // ---------------------------------------------------------------- instances

        public static string ListInstances()
        {
            var infos = SimulationRuntimeManager.RegisteredInstanceInfo;
            var sb = new StringBuilder();
            sb.AppendLine($"PLCSIM Advanced runtime {FormatVersion(SimulationRuntimeManager.Version)}, network mode {SimulationRuntimeManager.NetworkMode}.");
            if (infos.Length == 0)
            {
                sb.Append("No instances registered. Create one with sim_power(instance=..., on=true, create=true).");
                return sb.ToString();
            }
            sb.AppendLine("Instances:");
            foreach (var info in infos)
            {
                try
                {
                    var i = Get(info.Name);
                    sb.AppendLine($"  {info.Name}: {i.OperatingState}, CPU {i.CPUType}" +
                                  (string.IsNullOrEmpty(i.ControllerName) ? "" : $" ('{i.ControllerName}')") +
                                  $", IP {string.Join(", ", SafeIps(i))}, interface {i.CommunicationInterface}, licence {i.LicenseStatus}");
                }
                catch (Exception ex)
                {
                    sb.AppendLine($"  {info.Name}: cannot read state ({ErrorFormatter.Unwrap(ex).Message})");
                }
            }
            return sb.ToString().TrimEnd();
        }

        public static string Power(string name, bool on, bool create, string? cpuType = null)
        {
            ECPUType? type = string.IsNullOrWhiteSpace(cpuType) ? (ECPUType?)null : ParseCpuType(cpuType!);
            var exists = SimulationRuntimeManager.RegisteredInstanceInfo.Any(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
            if (!exists)
            {
                if (!on)
                    return $"Instance '{name}' does not exist; nothing to power off.";
                if (!create)
                    throw new ToolException($"Instance '{name}' does not exist. Existing: {ExistingNames()}. " +
                                            "Pass create=true to register a new instance.");
                if (type == null)
                    throw new ToolException("Pass cpu_type for a new instance: it must match the PLC family in the project, otherwise the download " +
                                            "stops with 'online module 6ES7 SIM-... not compatible'. Use ET200SP_Unspecified for an ET 200SP CPU, " +
                                            "CPU1500_Unspecified for an S7-1500, CPU1500_SW_OC_Unspecified for a software/Open Controller.");
                Log.Info($"PLCSIM: registering instance {name} ({type})");
                var created = SimulationRuntimeManager.RegisterInstance(type.Value, name);
                Instances[name] = created;
            }

            var instance = Get(name);
            if (exists && type != null && instance.CPUType != type.Value)
            {
                if (instance.OperatingState != EOperatingState.Off)
                    throw new ToolException($"Instance '{name}' is {instance.CPUType} and powered on. Power it off first (sim_power on=false), " +
                                            $"then call sim_power again with cpu_type={type}.");
                Log.Info($"PLCSIM: {name} CPU type {instance.CPUType} -> {type}");
                instance.CPUType = type.Value;
            }
            if (on)
            {
                if (instance.OperatingState != EOperatingState.Off)
                    return $"Instance '{name}' is already powered on ({instance.OperatingState}).";
                Log.Info($"PLCSIM: power on {name}");
                var code = instance.PowerOn(PowerTimeoutMs);
                if (code != ERuntimeErrorCode.OK && !code.ToString().StartsWith("Warning", StringComparison.Ordinal))
                    throw new ToolException($"PowerOn of '{name}' returned {code}." + LicenceHint(instance));
                TagCache.Remove(name);
                return $"Instance '{name}' powered on: {instance.OperatingState}, IP {string.Join(", ", SafeIps(instance))}, licence {instance.LicenseStatus}." +
                       (exists ? "" : " (new instance)");
            }

            if (instance.OperatingState == EOperatingState.Off)
                return $"Instance '{name}' is already off.";
            Log.Info($"PLCSIM: power off {name}");
            instance.PowerOff(PowerTimeoutMs);
            TagCache.Remove(name);
            return $"Instance '{name}' powered off.";
        }

        public static string SetMode(string name, string mode)
        {
            var instance = RequireOn(name);
            switch ((mode ?? "").Trim().ToLowerInvariant())
            {
                case "run":
                    instance.Run(ModeTimeoutMs);
                    break;
                case "stop":
                    instance.Stop(ModeTimeoutMs);
                    break;
                default:
                    throw new ToolException("mode must be 'run' or 'stop'.");
            }
            var state = instance.OperatingState;
            if (mode!.Trim().Equals("run", StringComparison.OrdinalIgnoreCase) && state != EOperatingState.Run)
                throw new ToolException($"'{name}' did not go to RUN (state {state}). Is a program downloaded? Check the diagnostic buffer in TIA Portal.");
            return $"Instance '{name}': {state}.";
        }

        public static string MemoryReset(string name)
        {
            var instance = RequireOn(name);
            instance.MemoryReset(PowerTimeoutMs);
            TagCache.Remove(name);
            return $"Instance '{name}' memory reset: {instance.OperatingState}.";
        }

        /// <summary>For sim_download: the instance must be on, and no other powered-on instance may use the target IP.</summary>
        public static string PrepareDownload(string name, IReadOnlyCollection<string> projectIps, string? family = null, string? projectCpu = null)
        {
            var instance = RequireOn(name);
            if (family != null && Enum.TryParse<ECPUType>(family, out var wanted) && !SameFamily(instance.CPUType, wanted))
                throw new ToolException($"Instance '{name}' is {instance.CPUType}, but the PLC in the project is {projectCpu} and needs a {wanted} " +
                                        "instance. TIA would stop in Load preview with 'online module 6ES7 SIM-... not compatible with the configured module'. " +
                                        $"Fix: sim_power(instance='{name}', on=false), then sim_power(instance='{name}', on=true, cpu_type='{wanted}').");
            var ips = SafeIps(instance);
            if (instance.CommunicationInterface != ECommunicationInterface.Softbus)
                throw new ToolException($"Instance '{name}' uses {instance.CommunicationInterface}. sim_download goes only through the " +
                                        "PLCSIM (Softbus) interface, so the instance must be in PLCSIM mode (set it in the PLCSIM Advanced control panel).");
            if (projectIps.Count > 0)
            {
                foreach (var other in SimulationRuntimeManager.RegisteredInstanceInfo.Where(i => !string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)))
                {
                    IInstance o;
                    try { o = Get(other.Name); } catch { continue; }
                    if (o.OperatingState == EOperatingState.Off)
                        continue;
                    var clash = SafeIps(o).Intersect(projectIps).ToList();
                    if (clash.Count > 0)
                        throw new ToolException($"Instance '{other.Name}' is powered on with IP {string.Join(", ", clash)}, the address of the PLC " +
                                                $"in the project. The download could land there instead of '{name}'. Power it off (sim_power) or use it as the target.");
                }
            }
            TagCache.Remove(name);
            return $"target instance '{name}' ({instance.OperatingState}, IP {string.Join(", ", ips)})";
        }

        // ---------------------------------------------------------------- tags

        public static string ListTags(string name, string? filter, int max)
        {
            var tags = Tags(name, refresh: true);
            var shown = tags.Values
                .Where(t => string.IsNullOrWhiteSpace(filter) || t.Name.IndexOf(filter!.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(t => t.Index)
                .ToList();
            var sb = new StringBuilder();
            sb.AppendLine($"{shown.Count} tag(s) in '{name}'" + (string.IsNullOrWhiteSpace(filter) ? "" : $" matching '{filter}'") +
                          (shown.Count > max ? $", first {max} shown" : "") + ":");
            foreach (var t in shown.Take(max))
                sb.AppendLine($"  {t.Name}  {t.DataType}{(t.Dimension != null && t.Dimension.Length > 0 ? DimText(t) : "")}  [{t.Area}]");
            if (shown.Count == 0)
                sb.AppendLine("  (none) - after a download the tag list holds the PLC tags and the DBs that are not 'optimized only in PLC'.");
            return sb.ToString().TrimEnd();
        }

        public static string ReadTags(string name, IReadOnlyList<string> requested)
        {
            if (requested == null || requested.Count == 0)
                throw new ToolException("Pass at least one tag name.");
            var instance = RequireOn(name);
            var sb = new StringBuilder();
            var rows = 0;
            foreach (var raw in requested)
            {
                var leaves = Expand(name, raw, out var resolved);
                if (leaves.Count == 0)
                {
                    sb.AppendLine($"{raw}: NOT FOUND" + Suggest(name, raw));
                    continue;
                }
                foreach (var leaf in leaves)
                {
                    if (rows++ >= MaxTagsPerRead)
                    {
                        sb.AppendLine($"... stopped after {MaxTagsPerRead} values; read a narrower name.");
                        return sb.ToString().TrimEnd();
                    }
                    try
                    {
                        sb.AppendLine($"{leaf.Name} = {ReadText(instance, leaf)}  ({leaf.DataType})");
                    }
                    catch (Exception ex)
                    {
                        sb.AppendLine($"{leaf.Name}: read error {ErrorFormatter.Unwrap(ex).Message}");
                    }
                }
            }
            return sb.ToString().TrimEnd();
        }

        public static string WriteTag(string name, string tag, string value)
        {
            var instance = RequireOn(name);
            var leaves = Expand(name, tag, out _);
            if (leaves.Count == 0)
                throw new ToolException($"Tag '{tag}' not found in '{name}'." + Suggest(name, tag));
            if (leaves.Count > 1 || leaves[0].PrimitiveDataType == EPrimitiveDataType.Struct)
                throw new ToolException($"'{tag}' is a structure or array with {leaves.Count} elements; write one element, e.g. {leaves[0].Name}.");
            var info = leaves[0];
            var data = Parse(info, value);
            var before = SafeRead(instance, info.Name);
            instance.Write(info.Name, data);
            var after = SafeRead(instance, info.Name);
            return $"{info.Name}: {before} -> {after}";
        }

        /// <summary>Reads one primitive by any accepted spelling; returns null when the tag does not exist.</summary>
        public static SDataValue? TryRead(string name, string tag)
        {
            var leaves = Expand(name, tag, out _);
            if (leaves.Count != 1)
                return null;
            return Get(name).Read(leaves[0].Name);
        }

        /// <summary>Tag names (quotes removed) that end with the given suffix, e.g. ".bRunTests".</summary>
        public static List<string> FindTags(string name, string suffix)
        {
            var tags = Tags(name, refresh: false);
            return tags.Keys.Select(k => k.Replace("\"", ""))
                .Where(k => k.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        private static bool IsText(STagInfo t) => t.DataType == EDataType.String || t.DataType == EDataType.WString;

        /// <summary>One leaf as text: STRING/WSTRING through ReadString, everything else through Read.</summary>
        private static string ReadText(IInstance instance, STagInfo leaf)
        {
            if (leaf.DataType == EDataType.String)
                return "'" + instance.ReadString(leaf.Name) + "'";
            if (leaf.DataType == EDataType.WString)
                return "'" + instance.ReadWString(leaf.Name) + "'";
            return Format(instance.Read(leaf.Name));
        }

        /// <summary>A text or number value of one leaf, by any accepted spelling; null when the tag does not exist.</summary>
        public static string? TryReadText(string name, string tag)
        {
            var leaves = Expand(name, tag, out _);
            return leaves.Count == 1 ? ReadText(Get(name), leaves[0]) : null;
        }

        public static void WriteBool(string name, string tag, bool value)
        {
            var leaves = Expand(name, tag, out _);
            if (leaves.Count != 1 || leaves[0].PrimitiveDataType != EPrimitiveDataType.Bool)
                throw new ToolException($"BOOL tag '{tag}' not found in '{name}'." + Suggest(name, tag));
            Get(name).WriteBool(leaves[0].Name, value);
        }

        public static IInstance RequireOn(string name)
        {
            var instance = Get(name);
            if (instance.OperatingState == EOperatingState.Off)
                throw new ToolException($"Instance '{name}' is powered off. Call sim_power(instance='{name}', on=true).");
            return instance;
        }

        public static string Format(SDataValue v)
        {
            switch (v.Type)
            {
                case EPrimitiveDataType.Bool: return v.Bool ? "TRUE" : "FALSE";
                case EPrimitiveDataType.Int8: return v.Int8.ToString(CultureInfo.InvariantCulture);
                case EPrimitiveDataType.Int16: return v.Int16.ToString(CultureInfo.InvariantCulture);
                case EPrimitiveDataType.Int32: return v.Int32.ToString(CultureInfo.InvariantCulture);
                case EPrimitiveDataType.Int64: return v.Int64.ToString(CultureInfo.InvariantCulture);
                case EPrimitiveDataType.UInt8: return v.UInt8.ToString(CultureInfo.InvariantCulture);
                case EPrimitiveDataType.UInt16: return v.UInt16.ToString(CultureInfo.InvariantCulture);
                case EPrimitiveDataType.UInt32: return v.UInt32.ToString(CultureInfo.InvariantCulture);
                case EPrimitiveDataType.UInt64: return v.UInt64.ToString(CultureInfo.InvariantCulture);
                case EPrimitiveDataType.Float: return v.Float.ToString("R", CultureInfo.InvariantCulture);
                case EPrimitiveDataType.Double: return v.Double.ToString("R", CultureInfo.InvariantCulture);
                case EPrimitiveDataType.Char: return "'" + (char)(byte)v.Char + "'";
                case EPrimitiveDataType.WChar: return "'" + v.WChar + "'";
                default: return $"({v.Type})";
            }
        }

        // ---------------------------------------------------------------- plumbing

        private static void EnsureRuntime()
        {
            if (!SimulationRuntimeManager.IsInitialized)
                throw new ToolException("The PLCSIM Advanced Runtime Manager is not available. Start S7-PLCSIM Advanced (control panel) once, then try again.");
        }

        private static IInstance Get(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ToolException("instance is empty. Existing instances: " + ExistingNames());
            name = name.Trim();
            if (Instances.TryGetValue(name, out var cached))
            {
                try
                {
                    _ = cached.OperatingState; // still valid?
                    return cached;
                }
                catch
                {
                    Instances.Remove(name);
                    TagCache.Remove(name);
                    try { cached.Dispose(); } catch { /* gone */ }
                }
            }
            if (!SimulationRuntimeManager.RegisteredInstanceInfo.Any(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new ToolException($"PLCSIM Advanced instance '{name}' not found. Existing: {ExistingNames()}.");
            var instance = SimulationRuntimeManager.CreateInterface(name);
            Instances[name] = instance;
            return instance;
        }

        private static string ExistingNames()
        {
            var names = SimulationRuntimeManager.RegisteredInstanceInfo.Select(i => i.Name).ToList();
            return names.Count == 0 ? "(none)" : string.Join(", ", names);
        }

        private static Dictionary<string, STagInfo> Tags(string name, bool refresh)
        {
            if (!refresh && TagCache.TryGetValue(name, out var cached))
                return cached;
            var instance = RequireOn(name);
            instance.UpdateTagList(ETagListDetails.IOMCTDB, true);
            var map = new Dictionary<string, STagInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in instance.TagInfos)
                map[t.Name] = t;
            TagCache[name] = map;
            return map;
        }

        /// <summary>
        /// The leaves (primitive elements) for a name: the tag itself, or all elements of a structure/array below it.
        /// Accepts "DB".tag, DB.tag and quotes around any part; refreshes the tag list once when nothing matches.
        /// </summary>
        private static List<STagInfo> Expand(string instanceName, string requested, out string? resolved)
        {
            for (var pass = 0; pass < 2; pass++)
            {
                var tags = Tags(instanceName, refresh: pass == 1);
                foreach (var candidate in Spellings(requested))
                {
                    var prefixDot = candidate + ".";
                    var prefixIdx = candidate + "[";
                    var hits = tags.Values.Where(t =>
                            string.Equals(t.Name, candidate, StringComparison.OrdinalIgnoreCase)
                            || t.Name.StartsWith(prefixDot, StringComparison.OrdinalIgnoreCase)
                            || t.Name.StartsWith(prefixIdx, StringComparison.OrdinalIgnoreCase))
                        .Where(t => t.PrimitiveDataType != EPrimitiveDataType.Struct
                                    && (t.PrimitiveDataType != EPrimitiveDataType.Unspecific || IsText(t)))
                        .OrderBy(t => t.Index)
                        .ToList();
                    if (hits.Count > 0)
                    {
                        resolved = candidate;
                        return hits;
                    }
                }
            }
            resolved = null;
            return new List<STagInfo>();
        }

        private static IEnumerable<string> Spellings(string requested)
        {
            var s = (requested ?? "").Trim();
            yield return s;
            var unquoted = s.Replace("\"", "");
            if (unquoted != s)
                yield return unquoted;
            // quote the first segment: DB_Test.x -> "DB_Test".x
            var dot = unquoted.IndexOfAny(new[] { '.', '[' });
            var first = dot < 0 ? unquoted : unquoted.Substring(0, dot);
            var rest = dot < 0 ? "" : unquoted.Substring(dot);
            yield return "\"" + first + "\"" + rest;
        }

        private static string Suggest(string name, string requested)
        {
            var key = (requested ?? "").Replace("\"", "");
            var dot = key.IndexOfAny(new[] { '.', '[' });
            var head = dot < 0 ? key : key.Substring(0, dot);
            var tags = Tags(name, refresh: false);
            var near = tags.Keys.Where(k => k.Replace("\"", "").StartsWith(head, StringComparison.OrdinalIgnoreCase)).Take(10).ToList();
            if (near.Count > 0)
                return " Similar: " + string.Join(", ", near);
            if (tags.Count == 0)
                return " The tag list is empty: is a program downloaded (sim_download)?";
            return " Use sim_list_tags to see the names. DBs with 'Optimized block access' are visible; tags of blocks marked 'accessible from HMI/OPC UA' = false are not.";
        }

        private static SDataValue Parse(STagInfo info, string text)
        {
            var s = (text ?? "").Trim();
            var v = new SDataValue { Type = info.PrimitiveDataType };
            var ci = CultureInfo.InvariantCulture;
            try
            {
                switch (info.PrimitiveDataType)
                {
                    case EPrimitiveDataType.Bool:
                        v.Bool = s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase);
                        if (!v.Bool && !(s == "0" || s.Equals("false", StringComparison.OrdinalIgnoreCase)))
                            throw new FormatException();
                        break;
                    case EPrimitiveDataType.Int8: v.Int8 = sbyte.Parse(s, ci); break;
                    case EPrimitiveDataType.Int16: v.Int16 = short.Parse(s, ci); break;
                    case EPrimitiveDataType.Int32: v.Int32 = int.Parse(s, ci); break;
                    case EPrimitiveDataType.Int64: v.Int64 = long.Parse(s, ci); break;
                    case EPrimitiveDataType.UInt8: v.UInt8 = ParseUnsigned(s, byte.MaxValue, x => (byte)x); break;
                    case EPrimitiveDataType.UInt16: v.UInt16 = ParseUnsigned(s, ushort.MaxValue, x => (ushort)x); break;
                    case EPrimitiveDataType.UInt32: v.UInt32 = ParseUnsigned(s, uint.MaxValue, x => (uint)x); break;
                    case EPrimitiveDataType.UInt64: v.UInt64 = ParseUnsigned(s, ulong.MaxValue, x => x); break;
                    case EPrimitiveDataType.Float: v.Float = float.Parse(s.Replace(',', '.'), NumberStyles.Float, ci); break;
                    case EPrimitiveDataType.Double: v.Double = double.Parse(s.Replace(',', '.'), NumberStyles.Float, ci); break;
                    case EPrimitiveDataType.Char:
                        if (s.Length != 1) throw new FormatException();
                        v.Char = (sbyte)s[0];
                        break;
                    case EPrimitiveDataType.WChar:
                        if (s.Length != 1) throw new FormatException();
                        v.WChar = s[0];
                        break;
                    default:
                        throw new ToolException($"Writing {info.DataType} ({info.PrimitiveDataType}) is not supported.");
                }
            }
            catch (Exception ex) when (ex is FormatException || ex is OverflowException)
            {
                throw new ToolException($"'{text}' is not a valid {info.DataType} value for {info.Name}.");
            }
            return v;
        }

        /// <summary>Unsigned values: decimal, 16#FF or 0xFF (WORD/DWORD/BYTE are unsigned here).</summary>
        private static T ParseUnsigned<T>(string s, ulong max, Func<ulong, T> convert)
        {
            ulong value;
            if (s.StartsWith("16#", StringComparison.Ordinal))
                value = ulong.Parse(s.Substring(3).Replace("_", ""), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            else if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                value = ulong.Parse(s.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            else
                value = ulong.Parse(s, CultureInfo.InvariantCulture);
            if (value > max)
                throw new OverflowException();
            return convert(value);
        }

        private static string SafeRead(IInstance instance, string tag)
        {
            try { return Format(instance.Read(tag)); }
            catch (Exception ex) { return "?" + ErrorFormatter.Unwrap(ex).Message; }
        }

        private static string DimText(STagInfo t) =>
            "[" + string.Join(",", t.Dimension.Select(d => $"{d.StartIndex}..{d.StartIndex + d.Count - 1}")) + "]";

        public static List<string> SafeIps(IInstance instance)
        {
            try { return (instance.ControllerIP ?? Array.Empty<string>()).Where(ip => !string.IsNullOrWhiteSpace(ip)).ToList(); }
            catch { return new List<string>(); }
        }

        private static string LicenceHint(IInstance instance)
        {
            try
            {
                var lic = instance.LicenseStatus;
                return lic == ERuntimeErrorCode.OK ? "" : $" Licence status: {lic}.";
            }
            catch { return ""; }
        }

        /// <summary>Accepts an ECPUType name, case-insensitive, plus the aliases ET200SP, S71500, OpenController.</summary>
        private static ECPUType ParseCpuType(string text)
        {
            var key = text.Trim().Replace(" ", "").Replace("-", "").Replace("_", "");
            switch (key.ToUpperInvariant())
            {
                case "ET200SP": return ECPUType.ET200SP_Unspecified;
                case "S71500": case "CPU1500": return ECPUType.CPU1500_Unspecified;
                case "OPENCONTROLLER": case "SOFTWARECONTROLLER": return ECPUType.CPU1500_SW_OC_Unspecified;
                case "ET200PRO": return ECPUType.ET200PRO_Unspecified;
            }
            foreach (var n in Enum.GetNames(typeof(ECPUType)))
                if (string.Equals(n.Replace("_", ""), key, StringComparison.OrdinalIgnoreCase))
                    return (ECPUType)Enum.Parse(typeof(ECPUType), n);
            throw new ToolException($"Unknown cpu_type '{text}'. Use one of: ET200SP_Unspecified, CPU1500_Unspecified, " +
                                    "CPU1500_SW_OC_Unspecified, ET200PRO_Unspecified, or an exact type: " + string.Join(", ", Enum.GetNames(typeof(ECPUType))));
        }

        /// <summary>Family of a CPU type: the *_Unspecified entry that precedes it in ECPUType.</summary>
        private static string Family(ECPUType t)
        {
            var names = Enum.GetNames(typeof(ECPUType));
            var values = (ECPUType[])Enum.GetValues(typeof(ECPUType));
            var idx = Array.IndexOf(values, t);
            for (var i = idx; i >= 0; i--)
                if (names[i].EndsWith("_Unspecified", StringComparison.Ordinal))
                    return names[i];
            return names[Math.Max(idx, 0)];
        }

        private static bool SameFamily(ECPUType a, ECPUType b) => Family(a) == Family(b);

        private static string FormatVersion(uint v) => $"{v >> 16}.{(v >> 8) & 0xFF}";

        /// <summary>Polls until the condition holds or the timeout passes. Returns false on timeout.</summary>
        public static bool WaitUntil(Func<bool> condition, TimeSpan timeout, TimeSpan poll)
        {
            var end = DateTime.UtcNow + timeout;
            while (true)
            {
                if (condition())
                    return true;
                if (DateTime.UtcNow >= end)
                    return false;
                Thread.Sleep(poll);
            }
        }
    }
}
