using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Siemens.Engineering.SW.Blocks;
using TiaMcp.Infrastructure;

namespace TiaMcp.Tia
{
    /// <summary>
    /// Finds the Program_Alarm blocks an import would replace. Alarm texts, class and priority are not part of
    /// an SCL source or of block XML (tested on V20), so replacing such a block resets them. Texts can be restored
    /// (AlarmTexts); the class and priority set in the FB that declares the Program_Alarm cannot. The guard
    /// therefore tells apart blocks that declare Program_Alarm themselves (Direct) from blocks that only use an
    /// FB with Program_Alarm as multi-instance or are its instance DB (Indirect).
    /// </summary>
    public static class AlarmGuard
    {
        private static readonly Regex BlockHeader = new Regex(
            @"^\s*(FUNCTION_BLOCK|FUNCTION|ORGANIZATION_BLOCK|DATA_BLOCK)\s+(""(?<name>[^""]+)""|(?<name>[A-Za-z_]\w*))",
            RegexOptions.Multiline | RegexOptions.IgnoreCase);

        private static readonly Regex QuotedName = new Regex(@"""([^""\r\n]+)""");
        private static readonly Regex ProgramAlarm = new Regex(@"\bProgram_Alarm\b", RegexOptions.IgnoreCase);
        private const int MaxDepth = 6;

        public sealed class Verdict
        {
            /// <summary>Existing blocks that use Program_Alarm (directly or through a multi-instance).</summary>
            public List<string> Confirmed = new List<string>();

            /// <summary>Blocks that declare Program_Alarm themselves: replacing them resets the alarm class and
            /// priority set in the block (no V20 API can keep them). Subset of Confirmed.</summary>
            public List<string> Direct = new List<string>();

            /// <summary>Blocks that see Program_Alarm only through a multi-instance FB or as instance DB:
            /// the alarm type settings stay in the other FB; only texts can change and they are restored.</summary>
            public List<string> Indirect = new List<string>();

            /// <summary>Blocks that could not be checked (e.g. LAD/FBD blocks have no text source).</summary>
            public List<string> Unverified = new List<string>();
        }

        /// <summary>Names of the blocks defined in an SCL source text.</summary>
        public static List<string> DefinedBlocks(string sclText) =>
            BlockHeader.Matches(sclText).Cast<Match>()
                .Select(m => m.Groups["name"].Value.Trim())
                .Where(n => n.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        public static Verdict Check(PlcEntry plc, string sclText) => CheckBlocks(plc, DefinedBlocks(sclText));

        /// <summary>Checks the existing blocks with these names (new names are ignored).</summary>
        public static Verdict CheckBlocks(PlcEntry plc, IEnumerable<string> names)
        {
            var index = new Dictionary<string, PlcBlock>(StringComparer.OrdinalIgnoreCase);
            Index(plc.Software.BlockGroup, index);

            var verdict = new Verdict();
            var cache = new Dictionary<string, Result>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in names)
            {
                if (!index.TryGetValue(name, out var existing))
                    continue; // new block: nothing to lose
                var trail = new List<string>();
                var r = Inspect(plc, existing, index, cache, 0, trail);
                if (r == Result.HasAlarm)
                {
                    var label = trail.Count > 0 ? $"{name} (via {string.Join(" -> ", trail)})" : name;
                    verdict.Confirmed.Add(label);
                    (trail.Count > 0 ? verdict.Indirect : verdict.Direct).Add(label);
                }
                else if (r == Result.Unknown)
                    verdict.Unverified.Add(trail.Count > 0 ? $"{name} (cannot read {string.Join(" -> ", trail)})" : name);
            }
            return verdict;
        }

        private enum Result { NoAlarm, HasAlarm, Unknown }

        private static Result Inspect(PlcEntry plc, PlcBlock block, Dictionary<string, PlcBlock> index,
                                      Dictionary<string, Result> cache, int depth, List<string> trail)
        {
            if (cache.TryGetValue(block.Name, out var cached))
                return cached;
            cache[block.Name] = Result.NoAlarm; // cycle guard

            // An instance DB carries the alarms of its FB (and may hold instance-specific texts).
            if (block is InstanceDB)
            {
                var fbName = ReadString(block, "InstanceOfName");
                if (fbName != null && index.TryGetValue(fbName, out var fb))
                {
                    var sub = new List<string>();
                    var r = Inspect(plc, fb, index, cache, depth + 1, sub);
                    if (r != Result.NoAlarm)
                    {
                        trail.Add(fb.Name);
                        trail.AddRange(sub);
                    }
                    return cache[block.Name] = r;
                }
                return cache[block.Name] = Result.NoAlarm;
            }
            if (!(block is FB) && !(block is FC) && !(block is OB))
                return cache[block.Name] = Result.NoAlarm; // global/array DBs have no Program_Alarm

            string text;
            try
            {
                text = BlockService.ExportSource(plc, block, withDependencies: false);
            }
            catch (Exception ex)
            {
                Log.Debug($"AlarmGuard: cannot read {block.Name}: {ex.Message}");
                return cache[block.Name] = Result.Unknown;
            }

            if (ProgramAlarm.IsMatch(text))
                return cache[block.Name] = Result.HasAlarm;
            if (depth >= MaxDepth)
                return cache[block.Name] = Result.Unknown;

            var unknown = false;
            foreach (var referenced in QuotedName.Matches(text).Cast<Match>().Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (string.Equals(referenced, block.Name, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!index.TryGetValue(referenced, out var refBlock) || !(refBlock is FB))
                    continue; // only FBs can be multi-instances that carry alarms
                var sub = new List<string>();
                var r = Inspect(plc, refBlock, index, cache, depth + 1, sub);
                if (r == Result.HasAlarm)
                {
                    trail.Add(refBlock.Name);
                    trail.AddRange(sub);
                    return cache[block.Name] = Result.HasAlarm;
                }
                if (r == Result.Unknown && !unknown)
                {
                    unknown = true;
                    trail.Add(refBlock.Name);
                    trail.AddRange(sub);
                }
            }
            return cache[block.Name] = unknown ? Result.Unknown : Result.NoAlarm;
        }

        private static void Index(PlcBlockGroup group, Dictionary<string, PlcBlock> index)
        {
            foreach (var block in group.Blocks)
                if (!index.ContainsKey(block.Name))
                    index[block.Name] = block;
            foreach (var sub in group.Groups)
                Index(sub, index);
        }

        private static string? ReadString(object target, string property)
        {
            try { return target.GetType().GetProperty(property)?.GetValue(target, null) as string; }
            catch { return null; }
        }
    }
}
