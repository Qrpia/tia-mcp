using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;
using TiaMcp.Infrastructure;

namespace TiaMcp.Tia
{
    public static class BlockService
    {
        // ---------------------------------------------------------------- list

        public static string ListBlocks(PlcEntry plc)
        {
            var sb = new StringBuilder();
            var count = 0;
            sb.AppendLine($"PLC {plc.Name} (device {plc.DevicePath}) - Program blocks");
            sb.AppendLine("Format: name [type number] language");
            WriteGroup(plc.Software.BlockGroup, 1, sb, ref count);
            sb.AppendLine($"Total: {count} block(s)");
            return sb.ToString().TrimEnd();
        }

        private static void WriteGroup(PlcBlockGroup group, int depth, StringBuilder sb, ref int count)
        {
            var indent = new string(' ', depth * 2);
            foreach (var block in group.Blocks.OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase))
            {
                count++;
                sb.AppendLine($"{indent}{block.Name} [{BlockType(block)}{NumberText(block)}] {Language(block)}");
            }
            foreach (var sub in group.Groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase))
            {
                sb.AppendLine($"{indent}{sub.Name}/");
                WriteGroup(sub, depth + 1, sb, ref count);
            }
        }

        public static string BlockType(PlcBlock block)
        {
            switch (block)
            {
                case OB _: return "OB";
                case FB _: return "FB";
                case FC _: return "FC";
                case InstanceDB _: return "DB(instance)";
                case ArrayDB _: return "DB(array)";
                case GlobalDB _: return "DB";
                default: return block.GetType().Name;
            }
        }

        private static string NumberText(PlcBlock block)
        {
            try { return " " + block.Number; }
            catch { return ""; }
        }

        public static string Language(PlcBlock block)
        {
            try { return block.ProgrammingLanguage.ToString(); }
            catch { return "?"; }
        }

        // ---------------------------------------------------------------- find

        /// <summary>Finds a block by name, or by "Group/Sub/Name". Case-insensitive.</summary>
        public static PlcBlock FindBlock(PlcEntry plc, string nameOrPath)
        {
            if (string.IsNullOrWhiteSpace(nameOrPath))
                throw new ToolException("block is empty.");
            var wanted = nameOrPath.Trim().Trim('/').Replace('\\', '/');
            var all = new List<(PlcBlock Block, string Path)>();
            Walk(plc.Software.BlockGroup, "", all);

            var matches = all.Where(b => string.Equals(b.Path, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0)
                matches = all.Where(b => string.Equals(b.Block.Name, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0 && TryParseTypeNumber(wanted, out var type, out var number))
                matches = all.Where(b => BlockType(b.Block).StartsWith(type, StringComparison.OrdinalIgnoreCase)
                                         && SafeNumber(b.Block) == number).ToList();

            if (matches.Count == 1)
                return matches[0].Block;
            if (matches.Count > 1)
                throw new ToolException($"'{nameOrPath}' matches more than one block: {string.Join(", ", matches.Select(m => m.Path))}");
            throw new ToolException($"Block '{nameOrPath}' not found in PLC {plc.Name}. Use list_blocks to see the names.");
        }

        private static void Walk(PlcBlockGroup group, string prefix, List<(PlcBlock, string)> result)
        {
            foreach (var block in group.Blocks)
                result.Add((block, prefix + block.Name));
            foreach (var sub in group.Groups)
                Walk(sub, prefix + sub.Name + "/", result);
        }

        private static int? SafeNumber(PlcBlock block)
        {
            try { return block.Number; } catch { return null; }
        }

        /// <summary>Accepts "FB10", "DB 5", "OB1".</summary>
        private static bool TryParseTypeNumber(string text, out string type, out int number)
        {
            type = "";
            number = 0;
            var t = text.Replace(" ", "").ToUpperInvariant();
            foreach (var prefix in new[] { "OB", "FB", "FC", "DB" })
            {
                if (t.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(t.Substring(prefix.Length), out number))
                {
                    type = prefix;
                    return true;
                }
            }
            return false;
        }

        // ---------------------------------------------------------------- export

        public static string ExportSource(PlcEntry plc, PlcBlock block, bool withDependencies)
        {
            var language = Language(block);
            var extension = SourceExtension(language);
            if (extension == null)
                throw new ToolException($"Block {block.Name} is written in {language}. TIA Portal can generate text sources " +
                                        "only for SCL, STL and data blocks; LAD/FBD/GRAPH blocks cannot be exported as SCL.");

            var dir = TempDir();
            try
            {
                var file = new FileInfo(Path.Combine(dir, SafeFileName(block.Name) + extension));
                plc.Software.ExternalSourceGroup.GenerateSource(
                    new List<IGenerateSource> { block },
                    file,
                    withDependencies ? GenerateOptions.WithDependencies : GenerateOptions.None);
                file.Refresh();
                if (!file.Exists)
                    throw new ToolException($"TIA Portal produced no source file for {block.Name}. Compile the block in TIA Portal and try again.");
                var text = File.ReadAllText(file.FullName); // detects the BOM; TIA writes UTF-8
                return text;
            }
            finally
            {
                TryDelete(dir);
            }
        }

        /// <summary>
        /// SimaticML (XML) export of a block. ExportOptions.None is the form that PlcBlockComposition.Import
        /// accepts back unchanged.
        /// </summary>
        public static string ExportXml(PlcBlock block)
        {
            var dir = TempDir();
            try
            {
                var file = new FileInfo(Path.Combine(dir, SafeFileName(block.Name) + ".xml"));
                block.Export(file, ExportOptions.None);
                return File.ReadAllText(file.FullName);
            }
            finally
            {
                TryDelete(dir);
            }
        }

        /// <summary>
        /// TIA refuses to export an inconsistent block (e.g. right after an XML import).
        /// If the plain export fails, compile only this block and try once more.
        /// note says what was done (null = plain export worked).
        /// </summary>
        public static string ExportXmlCompilingIfNeeded(PlcBlock block, out string? note)
        {
            note = null;
            try
            {
                return ExportXml(block);
            }
            catch (Exception first) when (!IsSessionLoss(first))
            {
                var firstMessage = ErrorFormatter.Unwrap(first).Message;
                var compilable = block.GetService<Siemens.Engineering.Compiler.ICompilable>();
                if (compilable == null)
                    throw new ToolException($"export failed ({firstMessage}) and the block cannot be compiled on its own");
                Log.Info($"Export of {block.Name} failed ({firstMessage}); compiling the block and retrying");
                var result = compilable.Compile();
                note = $"block {block.Name} was inconsistent, compiled it alone: {result.State} (errors: {result.ErrorCount}, warnings: {result.WarningCount})";
                try
                {
                    return ExportXml(block);
                }
                catch (Exception second) when (!IsSessionLoss(second))
                {
                    throw new ToolException($"export failed even after compiling the block ({note}): {ErrorFormatter.Unwrap(second).Message}");
                }
            }
        }

        // ---------------------------------------------------------------- XML import

        /// <summary>Finds a block group by "Folder/Sub" path; empty = the PLC's root block group.</summary>
        public static PlcBlockGroup FindGroup(PlcEntry plc, string? groupPath)
        {
            PlcBlockGroup group = plc.Software.BlockGroup;
            if (string.IsNullOrWhiteSpace(groupPath))
                return group;
            foreach (var segment in groupPath!.Replace('\\', '/').Split('/').Select(x => x.Trim()).Where(x => x.Length > 0))
            {
                group = group.Groups.FirstOrDefault(g => string.Equals(g.Name, segment, StringComparison.OrdinalIgnoreCase))
                        ?? throw new ToolException($"Block folder '{segment}' not found in '{groupPath}'. Use list_blocks to see the folders.");
            }
            return group;
        }

        /// <summary>The group that directly contains a block, or null.</summary>
        public static PlcBlockGroup? GroupOf(PlcEntry plc, PlcBlock block)
        {
            PlcBlockGroup? Search(PlcBlockGroup g)
            {
                if (g.Blocks.Any(b => ReferenceEquals(b, block) || b.Name == block.Name))
                    return g;
                foreach (var sub in g.Groups)
                {
                    var found = Search(sub);
                    if (found != null) return found;
                }
                return null;
            }
            return Search(plc.Software.BlockGroup);
        }

        public static PlcBlock? TryFindByName(PlcEntry plc, string name)
        {
            var all = new List<(PlcBlock Block, string Path)>();
            Walk(plc.Software.BlockGroup, "", all);
            return all.FirstOrDefault(b => string.Equals(b.Block.Name, name, StringComparison.OrdinalIgnoreCase)).Block;
        }

        /// <summary>
        /// Imports one SimaticML block document. Before replacing an existing block its XML is exported;
        /// after the import the block is exported again and the texts are compared three ways
        /// (before / incoming XML / after), so lost Program_Alarm texts are reported.
        /// </summary>
        public static string ImportXml(PlcEntry plc, string xmlText, string? groupPath, bool overwrite)
        {
            var info = SimaticMl.Parse(xmlText, out var incomingDoc);
            var existing = TryFindByName(plc, info.Name);
            if (existing != null && !overwrite)
                throw new ToolException($"Block '{existing.Name}' [{BlockType(existing)}{NumberText(existing)}] already exists in PLC {plc.Name}. " +
                                        "Nothing was changed. Call again with overwrite=true to replace it.");

            PlcBlockGroup target;
            if (!string.IsNullOrWhiteSpace(groupPath))
                target = FindGroup(plc, groupPath);
            else if (existing != null)
                target = GroupOf(plc, existing) ?? plc.Software.BlockGroup; // replace in place
            else
                target = plc.Software.BlockGroup;

            // Snapshot before the import.
            Dictionary<string, string>? before = null;
            var beforeAlarms = new List<string>();
            string? snapshotError = null;
            var compileNotes = new List<string>();
            if (existing != null)
            {
                try
                {
                    var beforeXml = ExportXmlCompilingIfNeeded(existing, out var beforeNote);
                    if (beforeNote != null) compileNotes.Add("before import: " + beforeNote);
                    var beforeInfo = SimaticMl.Parse(beforeXml, out var beforeDoc);
                    before = SimaticMl.Texts(beforeDoc);
                    beforeAlarms = beforeInfo.ProgramAlarmMembers;
                }
                catch (Exception ex) when (!IsSessionLoss(ex))
                {
                    snapshotError = ErrorFormatter.Unwrap(ex).Message;
                }
            }

            var dir = TempDir();
            IList<PlcBlock> imported;
            try
            {
                var file = new FileInfo(Path.Combine(dir, SafeFileName(info.Name) + ".xml"));
                File.WriteAllText(file.FullName, xmlText, new UTF8Encoding(true));
                Log.Info($"Importing XML block {info.Summary} into PLC {plc.Name}, group '{target.Name}', overwrite={overwrite}");
                try
                {
                    imported = target.Blocks.Import(file, overwrite ? ImportOptions.Override : ImportOptions.None);
                }
                catch (Exception ex) when (!IsSessionLoss(ex))
                {
                    var inner = ErrorFormatter.Unwrap(ex);
                    var lines = new List<string> { inner.Message };
                    lines.AddRange(ErrorFormatter.DetailMessages(inner));
                    throw new ToolException("XML import FAILED. TIA Portal reported:" + Environment.NewLine +
                                            string.Join(Environment.NewLine, lines.Distinct()));
                }
            }
            finally
            {
                TryDelete(dir);
            }

            var sb = new StringBuilder();
            sb.AppendLine($"Imported {info.Summary} into PLC {plc.Name} (folder '{target.Name}'){(existing != null ? ", replacing the existing block" : "")}.");
            if (imported != null && imported.Count > 0)
                sb.AppendLine("TIA reports: " + string.Join(", ", imported.Select(b => $"{b.Name} [{BlockType(b)}{NumberText(b)}]")));

            // Verification after the import.
            var alarmMembers = info.ProgramAlarmMembers.Union(beforeAlarms).ToList();
            try
            {
                var now = TryFindByName(plc, info.Name) ?? throw new ToolException("the block cannot be found after the import");
                var afterXml = ExportXmlCompilingIfNeeded(now, out var afterNote);
                if (afterNote != null) compileNotes.Add("after import: " + afterNote);
                SimaticMl.Parse(afterXml, out var afterDoc);
                var after = SimaticMl.Texts(afterDoc);
                var incoming = SimaticMl.Texts(incomingDoc);

                if (alarmMembers.Count > 0)
                {
                    var alarm = SimaticMl.Compare(before, incoming, after, k => SimaticMl.IsAlarmKey(k, alarmMembers));
                    sb.AppendLine(SimaticMl.Format(alarm, $"Program_Alarm texts ({string.Join(", ", alarmMembers)}):"));
                    if (alarm.Lost.Count + alarm.Intended.Count + alarm.Unchanged.Count == 0)
                        sb.AppendLine("  !!! No alarm text was found in the XML for these Program_Alarm instances, so their texts could NOT be verified. " +
                                      "Check them in TIA Portal.");
                }
                else
                {
                    sb.AppendLine("No Program_Alarm in this block.");
                }

                var other = SimaticMl.Compare(before, incoming, after, k => !SimaticMl.IsAlarmKey(k, alarmMembers));
                if (other.Lost.Count > 0)
                {
                    sb.AppendLine($"Other texts (comments/titles): {other.Lost.Count} differ from the XML:");
                    foreach (var l in other.Lost.Take(20)) sb.AppendLine("  " + l);
                }
                if (existing != null && before == null)
                    sb.AppendLine($"!!! The block could not be exported BEFORE the import ({snapshotError}); texts that are not in the XML could not be compared.");
            }
            catch (Exception ex) when (!IsSessionLoss(ex))
            {
                sb.AppendLine("!!! Text verification could NOT run: " + ErrorFormatter.Unwrap(ex).Message +
                              ". Do not assume the alarm texts were kept; check them in TIA Portal.");
            }

            foreach (var n in compileNotes)
                sb.AppendLine("Note: " + n + ".");
            sb.AppendLine(compileNotes.Count > 0
                ? "Only this block was compiled. Run compile to check the whole PLC."
                : "The block is not compiled yet: run compile.");
            return sb.ToString().TrimEnd();
        }

        private static bool IsSessionLoss(Exception ex)
        {
            var name = ErrorFormatter.Unwrap(ex).GetType().Name;
            return name == "EngineeringObjectDisposedException" || name == "NonRecoverableException";
        }

        private static string? SourceExtension(string language)
        {
            switch (language.ToUpperInvariant())
            {
                case "SCL": return ".scl";
                case "STL": return ".awl";
                case "DB": return ".db";
                case "F_DB": return ".db";
                default: return null;
            }
        }

        // ---------------------------------------------------------------- import

        public sealed class ImportResult
        {
            public bool Success;
            public List<string> Blocks = new List<string>();
            public string Message = "";
        }

        /// <summary>
        /// Writes the text to a temporary .scl file, registers it under External sources,
        /// generates blocks from it and removes the external source again.
        /// </summary>
        public static ImportResult ImportScl(PlcEntry plc, string sclText)
        {
            if (string.IsNullOrWhiteSpace(sclText))
                throw new ToolException("scl_text is empty.");

            var result = new ImportResult();
            var dir = TempDir();
            var sourceName = $"tia_mcp_{DateTime.Now:yyyyMMdd_HHmmss_fff}.scl";
            var path = Path.Combine(dir, sourceName);
            File.WriteAllText(path, NormalizeNewlines(sclText), new UTF8Encoding(true));

            var sources = plc.Software.ExternalSourceGroup.ExternalSources;
            PlcExternalSource? source = null;
            try
            {
                source = sources.CreateFromFile(sourceName, path);
                Log.Info($"Generating blocks from {sourceName} in PLC {plc.Name}");
                var generated = source.GenerateBlocksFromSource(GenerateBlockOption.None);
                result.Success = true;
                if (generated != null)
                    foreach (var obj in generated)
                        result.Blocks.Add(obj is PlcBlock b ? $"{b.Name} [{BlockType(b)}{NumberText(b)}]" : obj?.ToString() ?? "?");
                result.Message = "Blocks generated from source.";
            }
            catch (Exception ex) when (!(ex is ToolException))
            {
                var unwrapped = ErrorFormatter.Unwrap(ex);
                if (unwrapped.GetType().Name == "EngineeringObjectDisposedException")
                    throw;
                result.Success = false;
                var lines = new List<string> { unwrapped.Message };
                lines.AddRange(ErrorFormatter.DetailMessages(unwrapped));
                result.Message = string.Join(Environment.NewLine, lines.Distinct());
                Log.Warn("GenerateBlocksFromSource failed", unwrapped);
            }
            finally
            {
                try { source?.Delete(); }
                catch (Exception ex) { Log.Warn($"Could not delete external source {sourceName}: {ex.Message}"); }
                TryDelete(dir);
            }
            return result;
        }

        private static string NormalizeNewlines(string text) =>
            text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");

        // ---------------------------------------------------------------- helpers

        private static string TempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "tia-mcp", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void TryDelete(string dir)
        {
            try { Directory.Delete(dir, true); }
            catch (Exception ex) { Log.Debug($"Temp folder {dir} not deleted: {ex.Message}"); }
        }

        private static string SafeFileName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        }
    }
}
