using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using TiaMcp.Infrastructure;

namespace TiaMcp.Tia
{
    /// <summary>
    /// Download of a PLC to S7-PLCSIM Advanced through Openness (DownloadProvider).
    /// SAFETY: the connection is always the PC interface named "PLCSIM" (Softbus), which reaches only simulated
    /// controllers. There is no parameter to choose another interface, so this code cannot load a real PLC.
    ///
    /// The Download API is called by reflection: it keeps the compile-only Openness stub small and tolerates
    /// configuration types that differ between TIA versions.
    /// </summary>
    public static class DownloadService
    {
        public const string SimInterfaceName = "PLCSIM";
        private const string SimModeName = "PN/IE";

        /// <summary>IP addresses configured on the interfaces of the PLC's device.</summary>
        public static List<string> ProjectIps(PlcEntry plc)
        {
            var result = new List<string>();
            var cpu = plc.Cpu ?? throw new ToolException($"PLC {plc.Name}: the CPU device item is unknown.");
            Collect(cpu, result);
            // Interfaces are usually children of the CPU; on some devices they sit next to it.
            if (result.Count == 0 && ParentOf(cpu) is DeviceItem parent)
                Collect(parent, result);
            return result.Distinct().ToList();
        }

        /// <summary>
        /// The PLCSIM Advanced CPU family (an ECPUType name) that matches the PLC in the project, or null when unknown.
        /// A download into an instance of another family stops in Load preview with "online module ... not compatible
        /// with the configured module" (e.g. 6ES7 SIM-01500-APLC vs. an ET 200SP CPU).
        /// </summary>
        public static string? SimCpuFamily(PlcEntry plc, out string described)
        {
            var cpu = plc.Cpu ?? throw new ToolException($"PLC {plc.Name}: the CPU device item is unknown.");
            var order = Attr.Text(cpu, "OrderNumber");
            object? node = cpu;
            var deviceType = "";
            for (var i = 0; i < 10 && node != null; i++)
            {
                if (node.GetType().Name == "Device")
                {
                    deviceType = Attr.Text(node, "TypeIdentifier");
                    break;
                }
                node = ParentOf(node);
            }
            described = $"{plc.DeviceItemName} {order} (device type {(deviceType.Length > 0 ? deviceType : "?")})";
            var key = (deviceType + " " + order + " " + Attr.Text(cpu, "TypeName")).ToUpperInvariant().Replace(" ", "");
            if (key.Contains("6ES7672-") || key.Contains("SOFTWARECONTROLLER") || key.Contains("OPENCONTROLLER") || key.Contains("1505SP")
                || key.Contains("1507S") || key.Contains("1508S"))
                return "CPU1500_SW_OC_Unspecified";
            if (key.Contains("ET200SP") || System.Text.RegularExpressions.Regex.IsMatch(key, @"CPU15\d\d[A-Z]*SP"))
                return "ET200SP_Unspecified";
            if (key.Contains("ET200PRO"))
                return "ET200PRO_Unspecified";
            if (key.Contains("S71500") || key.StartsWith("SYSTEM:DEVICE.S71500", StringComparison.Ordinal))
                return "CPU1500_Unspecified";
            return null;
        }

        private static void Collect(DeviceItem item, List<string> ips)
        {
            try
            {
                var ni = item.GetService<NetworkInterface>();
                if (ni != null)
                    foreach (var node in ni.Nodes)
                    {
                        var ip = Attr.Text(node, "Address");
                        if (ip.Length > 0) ips.Add(ip);
                    }
            }
            catch
            {
                // not every item is a network interface
            }
            foreach (var child in item.DeviceItems)
                Collect(child, ips);
        }

        public static string Download(PlcEntry plc, bool hardware, bool startAfter)
        {
            var cpu = plc.Cpu ?? throw new ToolException($"PLC {plc.Name}: the CPU device item is unknown.");
            var engineering = cpu.GetType().Assembly;
            var providerType = engineering.GetType("Siemens.Engineering.Download.DownloadProvider", true)!;
            var delegateType = engineering.GetType("Siemens.Engineering.Download.DownloadConfigurationDelegate", true)!;
            var optionsType = engineering.GetType("Siemens.Engineering.Download.DownloadOptions", true)!;

            var getService = typeof(DeviceItem).GetMethods()
                .First(m => m.Name == "GetService" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
            var provider = getService.MakeGenericMethod(providerType).Invoke(cpu, null)
                           ?? throw new ToolException($"{plc.Name} ({plc.DeviceItemName}) offers no download (DownloadProvider).");

            var configuration = Get(provider, "Configuration");
            var modes = Get(configuration, "Modes");
            if (modes is IEnumerable all && !all.Cast<object>().Any())
                throw new ToolException("TIA Portal reports no PG/PC interfaces at all (the connection configuration is empty), so it cannot " +
                                        "download anywhere, not even to PLCSIM. The same shows in TIA as an empty 'Type of the PG/PC interface' list. " +
                                        "This is a problem of the SIMATIC online stack (Simatic OAM / S7DOS) on this PC, not of the project: " +
                                        "check 'Communication Settings' in the Windows control panel and repair the TIA Portal installation.");
            var mode = Call(modes, "Find", SimModeName)
                       ?? throw new ToolException($"Connection mode '{SimModeName}' not found. Available: {Names(modes)}");
            var pcInterfaces = Get(mode, "PcInterfaces");
            var pcInterface = Call(pcInterfaces, "Find", SimInterfaceName, 1)
                              ?? throw new ToolException($"PC interface '{SimInterfaceName}' not found in mode {SimModeName}. " +
                                                         $"Is S7-PLCSIM Advanced installed and set to PLCSIM (Softbus)? Available: {Names(pcInterfaces)}");
            var pcName = Get(pcInterface, "Name") as string ?? "";
            if (!pcName.StartsWith(SimInterfaceName, StringComparison.OrdinalIgnoreCase))
                throw new ToolException($"Refusing to download: the selected PC interface is '{pcName}', not {SimInterfaceName}.");

            var targets = ((IEnumerable)Get(pcInterface, "TargetInterfaces")!).Cast<object>().ToList();
            if (targets.Count == 0)
                throw new ToolException($"{plc.Name} has no target interface reachable over {SimInterfaceName}. Check that the CPU has a PROFINET interface with an IP address.");
            var target = targets[0];

            var handler = new Handler(startAfter);
            var pre = Delegate.CreateDelegate(delegateType, handler, typeof(Handler).GetMethod(nameof(Handler.Pre))!);
            var post = Delegate.CreateDelegate(delegateType, handler, typeof(Handler).GetMethod(nameof(Handler.Post))!);
            var options = Enum.Parse(optionsType, hardware ? "Hardware, Software" : "Software");

            var download = providerType.GetMethods().First(m => m.Name == "Download" && m.GetParameters().Length == 4);
            Log.Info($"Download {plc.Name} -> {pcName} / {Get(target, "Name")} ({options})");
            object result;
            try
            {
                result = download.Invoke(provider, new[] { target, pre, post, options })!;
            }
            catch (Exception ex)
            {
                var inner = ErrorFormatter.Unwrap(ex);
                throw new ToolException("TIA Portal refused the download: " + inner.Message.Trim() + Environment.NewLine +
                                        $"Used: mode {SimModeName}, PC interface {pcName}, target {Get(target, "Name")}." + Environment.NewLine +
                                        "Connection configuration:" + Environment.NewLine + DescribeConfiguration(configuration) +
                                        (handler.Decisions.Count > 0 ? Environment.NewLine + "Dialog answers so far:" + Environment.NewLine + "  " + string.Join(Environment.NewLine + "  ", handler.Decisions) : ""));
            }

            var sb = new StringBuilder();
            sb.AppendLine($"Download {plc.Name} over {pcName} ({Get(target, "Name")}), options {options}: " +
                          $"{Get(result, "State")} (errors: {Get(result, "ErrorCount")}, warnings: {Get(result, "WarningCount")})");
            var lines = new List<string>();
            Flatten(Get(result, "Messages"), 0, lines);
            foreach (var line in lines.Take(80))
                sb.AppendLine(line);
            if (handler.Decisions.Count > 0)
            {
                sb.AppendLine("Download dialog answers:");
                foreach (var d in handler.Decisions)
                    sb.AppendLine("  " + d);
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>Modes, PC interfaces (with number), their target interfaces and addresses: for error reports.</summary>
        private static string DescribeConfiguration(object? configuration)
        {
            var sb = new StringBuilder();
            try
            {
                foreach (var mode in Items(Get(configuration, "Modes")))
                {
                    sb.AppendLine($"  mode {Get(mode, "Name")}");
                    foreach (var pc in Items(Get(mode, "PcInterfaces")))
                    {
                        sb.AppendLine($"    PC interface '{Get(pc, "Name")}' #{Get(pc, "Number")}" +
                                      $" addresses [{string.Join(", ", Items(Get(pc, "Addresses")).Select(a => Get(a, "Name")))}]" +
                                      $" subnets [{string.Join(", ", Items(Get(pc, "Subnets")).Select(a => Get(a, "Name")))}]");
                        foreach (var t in Items(Get(pc, "TargetInterfaces")))
                            sb.AppendLine($"      target '{Get(t, "Name")}' addresses [{string.Join(", ", Items(Get(t, "Addresses")).Select(a => Get(a, "Name")))}]");
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("  (could not read: " + ErrorFormatter.Unwrap(ex).Message + ")");
            }
            return sb.ToString().TrimEnd();
        }

        private static IEnumerable<object> Items(object? composition) =>
            composition is IEnumerable e ? e.Cast<object>().ToList() : new List<object>();

        /// <summary>Answers the download dialogs the way a test download to a simulator needs.</summary>
        private sealed class Handler
        {
            private readonly bool _start;
            public readonly List<string> Decisions = new List<string>();

            public Handler(bool start) { _start = start; }

            private static readonly Dictionary<string, string> Preferred = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["TargetForSoftware"] = "PlcSimulationAdvanced",
                ["StopModules"] = "StopAll",
                ["AlarmTextLibrariesDownload"] = "ConsistentDownload",
                ["AllBlocksDownload"] = "DownloadAllBlocks",
                ["ConsistentBlocksDownload"] = "ConsistentDownload",
                ["DataBlockReinitialization"] = "StopPlcAndReinitialize",
                ["DifferentTargetConfiguration"] = "AcceptAll",
                ["ExpandDownload"] = "Download",
                ["InitializeMemory"] = "AcceptAll",
                ["LoadIdentificationData"] = "LoadNothing",
                ["OverwriteSystemData"] = "Overwrite",
                ["ProtectionLevelChanged"] = "ContinueDownloading",
                ["SelectiveDeleteDownload"] = "AcceptAll",
                ["UserManagementDownload"] = "DownloadAllUserManagementDataResetToProject",
                ["ActiveTestCanBeAborted"] = "AcceptAll",
                ["ActiveTestCanPreventDownload"] = "AcceptAll",
                ["OverwriteOnMemoryCard"] = "Load",
                ["ResetModule"] = "NoAction",
                ["WaitOnReboot"] = "Wait",
            };

            private static readonly HashSet<string> LeaveUnchecked = new HashSet<string>(StringComparer.Ordinal)
            {
                "DeleteWebApplication", "DownloadWebApplication", "UpdateWebApplication",
            };

            public void Pre(object configuration) => Answer(configuration, post: false);

            public void Post(object configuration) => Answer(configuration, post: true);

            private void Answer(object configuration, bool post)
            {
                var type = configuration.GetType().Name;
                var message = SafeGet(configuration, "Message") as string;
                try
                {
                    var selection = configuration.GetType().GetProperty("CurrentSelection");
                    var check = configuration.GetType().GetProperty("Checked");
                    if (selection != null && selection.CanWrite && selection.PropertyType.IsEnum)
                    {
                        string wanted;
                        if (type == "StartModules" || type == "StartBackupModules")
                            wanted = _start ? "StartModule" : "NoAction";
                        else if (!Preferred.TryGetValue(type, out wanted!))
                            wanted = "";
                        var names = Enum.GetNames(selection.PropertyType);
                        if (wanted.Length > 0 && names.Contains(wanted))
                        {
                            selection.SetValue(configuration, Enum.Parse(selection.PropertyType, wanted), null);
                            Decisions.Add($"{(post ? "after" : "before")}: {type} -> {wanted}" + Short(message));
                        }
                        else
                        {
                            Decisions.Add($"{(post ? "after" : "before")}: {type} left at {selection.GetValue(configuration, null)} (options: {string.Join(", ", names)})" + Short(message));
                        }
                    }
                    else if (check != null && check.CanWrite && check.PropertyType == typeof(bool))
                    {
                        var value = !LeaveUnchecked.Contains(type);
                        check.SetValue(configuration, value, null);
                        Decisions.Add($"{(post ? "after" : "before")}: {type} -> {(value ? "checked" : "unchecked")}" + Short(message));
                    }
                    else if (type.EndsWith("Password", StringComparison.Ordinal))
                    {
                        Decisions.Add($"{(post ? "after" : "before")}: {type} needs a password; the simulator download cannot answer it. " +
                                      "Remove the CPU protection/password in the project copy used for simulation." + Short(message));
                    }
                    else
                    {
                        Decisions.Add($"{(post ? "after" : "before")}: {type} (no answer needed)" + Short(message));
                    }
                }
                catch (Exception ex)
                {
                    Decisions.Add($"{type}: could not answer ({ErrorFormatter.Unwrap(ex).Message})");
                    Log.Warn($"Download dialog {type} could not be answered", ex);
                }
            }

            private static string Short(string? message) =>
                string.IsNullOrWhiteSpace(message) ? "" : "  [" + (message!.Length > 160 ? message.Substring(0, 160) + "..." : message) + "]";
        }

        private static void Flatten(object? messages, int depth, List<string> lines)
        {
            if (!(messages is IEnumerable items) || depth > 6)
                return;
            foreach (var m in items)
            {
                var text = Get(m, "Message") as string;
                if (!string.IsNullOrWhiteSpace(text))
                    lines.Add(new string(' ', 2 + depth * 2) + $"[{Get(m, "State")}] {text}");
                Flatten(Get(m, "Messages"), depth + 1, lines);
            }
        }

        private static object? Get(object? target, string property) =>
            target?.GetType().GetProperty(property)?.GetValue(target, null);

        /// <summary>Parent of an Openness object; the property may be declared only on the IEngineeringObject interface.</summary>
        private static object? ParentOf(object node)
        {
            try
            {
                var prop = node.GetType().GetProperty("Parent")
                           ?? node.GetType().GetInterfaces().Select(i => i.GetProperty("Parent")).FirstOrDefault(p => p != null);
                return prop?.GetValue(node, null);
            }
            catch (AmbiguousMatchException)
            {
                var prop = node.GetType().GetProperties().First(p => p.Name == "Parent" && p.DeclaringType == node.GetType());
                return prop.GetValue(node, null);
            }
        }

        private static object? SafeGet(object target, string property)
        {
            try { return Get(target, property); }
            catch { return null; }
        }

        private static object? Call(object? target, string method, params object[] args)
        {
            if (target == null) return null;
            var m = target.GetType().GetMethods()
                .FirstOrDefault(x => x.Name == method && x.GetParameters().Length == args.Length);
            if (m == null)
                throw new ToolException($"{target.GetType().Name}.{method} not found in this Openness version.");
            return m.Invoke(target, args);
        }

        private static string Names(object? composition)
        {
            if (!(composition is IEnumerable items))
                return "(none)";
            var names = items.Cast<object>().Select(i => Get(i, "Name") as string ?? i.ToString()).ToList();
            return names.Count == 0 ? "(none)" : string.Join(", ", names);
        }
    }
}
