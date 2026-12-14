using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.SW.Alarm;
using TiaMcp.Infrastructure;

namespace TiaMcp.Tia
{
    /// <summary>
    /// Snapshot and restore of Program_Alarm texts around a block import.
    ///
    /// Tested live on TIA Portal V20 (2026-12-14):
    /// - Block SimaticML and SCL sources do not contain Program_Alarm texts; replacing a block empties them.
    /// - Type texts (set in the FB) are project texts: Project.ExportProjectTexts gives rows of category
    ///   &lt;FormattedUserAlarmTextCategory&gt; keyed by ViewPath ("...\Program blocks\FB_X\alarm\Alarm text").
    ///   After a re-import the rows get new internal IDs, so a restore must patch a fresh export by ViewPath.
    /// - Instance texts and the instance alarm class come from PlcAlarmTextProvider (PlcSoftware service),
    ///   keyed by Location (DB) and Alarm name; its import matches rows by name, not by ID.
    /// - The alarm class and priority set in the FB TYPE are in no public V20 API and cannot be kept.
    /// </summary>
    public static class AlarmTexts
    {
        private const string AlarmCategory = "<FormattedUserAlarmTextCategory>";
        private const PlcAlarmTextXlsxExportOption InstanceOptions =
            PlcAlarmTextXlsxExportOption.IncludeInfoText | PlcAlarmTextXlsxExportOption.IncludeAdditionalTexts | PlcAlarmTextXlsxExportOption.IncludeAlarmClass;

        public sealed class Snapshot
        {
            /// <summary>"type|ViewPath|culture" or "inst|Location|Alarm name|column header" -> value.</summary>
            public Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.Ordinal);
            public List<string> Errors = new List<string>();
        }

        public static Snapshot Take(Project project, PlcEntry plc)
        {
            var snap = new Snapshot();
            var dir = TempDir();
            try
            {
                foreach (var culture in Cultures(project, out var reference))
                {
                    try
                    {
                        var sheet = ExportProjectTexts(project, reference, culture, dir, out _);
                        foreach (var row in AlarmRows(sheet))
                        {
                            var path = sheet.Get(row, "B");
                            snap.Values[$"type|{path}|{culture.Name}"] = sheet.Get(row, "F");
                        }
                    }
                    catch (Exception ex) when (!(ex is OutOfMemoryException))
                    {
                        snap.Errors.Add($"project texts {culture.Name}: {ErrorFormatter.Unwrap(ex).Message}");
                    }
                }
                try
                {
                    var sheet = ExportInstanceTexts(project, plc, dir, out _);
                    foreach (var (row, key, column, header) in InstanceCells(sheet))
                        snap.Values[$"inst|{key}|{header}"] = sheet.Get(row, column);
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    snap.Errors.Add($"alarm instance texts: {ErrorFormatter.Unwrap(ex).Message}");
                }
            }
            finally
            {
                TryDelete(dir);
            }
            return snap;
        }

        /// <summary>
        /// Compares the current texts with the snapshot, writes back every alarm text (and instance alarm class)
        /// that changed, checks again and returns the report.
        /// </summary>
        public static string RestoreAndReport(Project project, PlcEntry plc, Snapshot before)
        {
            var sb = new StringBuilder();
            if (before.Errors.Count > 0)
            {
                sb.AppendLine("!!! Alarm texts could NOT be read before the import: " + string.Join("; ", before.Errors));
                sb.AppendLine("    Do not assume the alarm texts were kept; check them in TIA Portal.");
                return sb.ToString().TrimEnd();
            }

            var afterImport = Take(project, plc);
            var changed = before.Values.Where(kv => afterImport.Values.TryGetValue(kv.Key, out var now) && now != kv.Value)
                                       .Select(kv => kv.Key).ToList();
            var gone = before.Values.Keys.Where(k => !afterImport.Values.ContainsKey(k)).ToList();
            var restoreNotes = new List<string>();

            if (changed.Count > 0)
            {
                var dir = TempDir();
                try
                {
                    RestoreProjectTexts(project, before, changed, dir, restoreNotes);
                    RestoreInstanceTexts(project, plc, before, changed, dir, restoreNotes);
                }
                finally
                {
                    TryDelete(dir);
                }
            }

            var final = changed.Count > 0 ? Take(project, plc) : afterImport;
            var restored = changed.Where(k => final.Values.TryGetValue(k, out var v) && v == before.Values[k]).ToList();
            var lost = changed.Except(restored).ToList();

            var kept = before.Values.Count - changed.Count - gone.Count;
            sb.AppendLine($"Program_Alarm texts (project texts + alarm instances): {before.Values.Count} value(s) checked, {kept} unchanged, " +
                          $"{restored.Count} restored, {lost.Count} LOST, {gone.Count} no longer present.");
            foreach (var k in restored.Take(40))
                sb.AppendLine($"  restored  {Describe(k)} = '{before.Values[k]}'");
            if (restored.Count > 40) sb.AppendLine($"  ... and {restored.Count - 40} more restored");
            foreach (var k in lost)
            {
                final.Values.TryGetValue(k, out var now);
                sb.AppendLine($"  !!! LOST {Describe(k)}: was '{before.Values[k]}', now '{now}'");
            }
            foreach (var k in gone.Take(40))
                sb.AppendLine($"  gone      {Describe(k)} (was '{before.Values[k]}'; the alarm was removed or renamed)");
            foreach (var n in restoreNotes)
                sb.AppendLine("  note: " + n);
            if (final.Errors.Count > 0)
                sb.AppendLine("  !!! Check after restore incomplete: " + string.Join("; ", final.Errors));
            if (lost.Count > 0)
                sb.AppendLine("!!! Some alarm texts could not be restored. Enter them again in TIA Portal or go back to the backup.");
            return sb.ToString().TrimEnd();
        }

        // ------------------------------------------------------------------ restore

        private static void RestoreProjectTexts(Project project, Snapshot before, List<string> changed, string dir, List<string> notes)
        {
            var byCulture = changed.Where(k => k.StartsWith("type|", StringComparison.Ordinal))
                                   .GroupBy(k => k.Substring(k.LastIndexOf('|') + 1));
            foreach (var group in byCulture)
            {
                var cultures = Cultures(project, out var reference);
                var culture = cultures.FirstOrDefault(c => c.Name == group.Key);
                if (culture == null) continue;
                var sheet = ExportProjectTexts(project, reference, culture, dir, out var file);
                var patched = 0;
                foreach (var row in AlarmRows(sheet))
                {
                    var key = $"type|{sheet.Get(row, "B")}|{culture.Name}";
                    if (!group.Contains(key)) continue;
                    var value = before.Values[key];
                    sheet.Set(row, "F", value);
                    if (string.Equals(reference.Name, culture.Name, StringComparison.OrdinalIgnoreCase))
                        sheet.Set(row, "E", value);
                    patched++;
                }
                if (patched == 0) continue;
                var patchedFile = Path.Combine(dir, $"restore_texts_{culture.Name}.xlsx");
                sheet.SaveAs(file, patchedFile);
                var result = project.ImportProjectTexts(new FileInfo(patchedFile), true);
                Log.Info($"Alarm text restore ({culture.Name}): {patched} cell(s), ImportProjectTexts state {result.State}");
                if (result.State.ToString() == "Error")
                    notes.Add($"ImportProjectTexts ({culture.Name}) reported Error, log: {result.Path?.FullName}");
            }
        }

        private static void RestoreInstanceTexts(Project project, PlcEntry plc, Snapshot before, List<string> changed, string dir, List<string> notes)
        {
            var wanted = new HashSet<string>(changed.Where(k => k.StartsWith("inst|", StringComparison.Ordinal)), StringComparer.Ordinal);
            if (wanted.Count == 0) return;
            var sheet = ExportInstanceTexts(project, plc, dir, out var file);
            var patched = 0;
            foreach (var (row, key, column, header) in InstanceCells(sheet).ToList())
            {
                var full = $"inst|{key}|{header}";
                if (!wanted.Contains(full)) continue;
                sheet.Set(row, column, before.Values[full]);
                patched++;
            }
            if (patched == 0) return;
            var patchedFile = Path.Combine(dir, "restore_instances.xlsx");
            sheet.SaveAs(file, patchedFile);
            var result = Provider(plc).ImportInstanceTextsFromXlsx(new FileInfo(patchedFile), ActiveLanguages(project));
            Log.Info($"Alarm instance restore: {patched} cell(s), state {result.State}");
            if (result.State != PlcAlarmTextXlsxResultState.OK)
                notes.Add($"ImportInstanceTextsFromXlsx reported {result.State}, log: {result.LogFilePath?.FullName}");
        }

        // ------------------------------------------------------------------ export helpers

        private static XlsxSheet ExportProjectTexts(Project project, CultureInfo reference, CultureInfo target, string dir, out string file)
        {
            file = Path.Combine(dir, $"texts_{target.Name}_{Guid.NewGuid():N}.xlsx");
            project.ExportProjectTexts(new FileInfo(file), reference, target);
            return XlsxSheet.Load(file);
        }

        private static XlsxSheet ExportInstanceTexts(Project project, PlcEntry plc, string dir, out string file)
        {
            file = Path.Combine(dir, $"instances_{Guid.NewGuid():N}.xlsx");
            var result = Provider(plc).ExportInstanceTextsToXlsx(new FileInfo(file), ActiveLanguages(project), InstanceOptions);
            if (result.State == PlcAlarmTextXlsxResultState.Error)
                throw new ToolException($"ExportInstanceTextsToXlsx failed, log: {result.LogFilePath?.FullName}");
            if (!File.Exists(file))
                throw new ToolException("ExportInstanceTextsToXlsx wrote no file");
            return XlsxSheet.Load(file);
        }

        private static PlcAlarmTextProvider Provider(PlcEntry plc) =>
            plc.Software.GetService<PlcAlarmTextProvider>() ?? throw new ToolException("PlcAlarmTextProvider is not available for this PLC");

        private static List<Language> ActiveLanguages(Project project) =>
            project.LanguageSettings.ActiveLanguages.ToList();

        private static List<CultureInfo> Cultures(Project project, out CultureInfo reference)
        {
            var refCulture = project.LanguageSettings.ReferenceLanguage.Culture;
            reference = refCulture;
            var list = ActiveLanguages(project).Select(l => l.Culture).ToList();
            if (!list.Any(c => c.Name == refCulture.Name)) list.Insert(0, refCulture);
            return list;
        }

        private static IEnumerable<int> AlarmRows(XlsxSheet sheet) =>
            sheet.Rows.Keys.Where(r => r > 1 && sheet.Get(r, "A") == AlarmCategory && sheet.Get(r, "B").Length > 0);

        /// <summary>Data cells of the instance sheet: (row, "Location|Alarm name", column, header).</summary>
        private static IEnumerable<(int Row, string Key, string Column, string Header)> InstanceCells(XlsxSheet sheet)
        {
            var header = sheet.Header;
            string? Col(string name) => header.FirstOrDefault(h => h.Value == name).Key;
            var location = Col("Location") ?? "A";
            var alarm = Col("Alarm name") ?? "B";
            var dataColumns = header.Where(h => h.Key != location && h.Key != alarm && h.Value.Length > 0 &&
                                                !h.Value.StartsWith("FieldInfo", StringComparison.Ordinal)).ToList();
            foreach (var row in sheet.Rows.Keys.Where(r => r > 1))
            {
                var key = sheet.Get(row, location) + "|" + sheet.Get(row, alarm);
                if (key == "|") continue;
                foreach (var c in dataColumns)
                    yield return (row, key, c.Key, c.Value);
            }
        }

        private static string Describe(string key)
        {
            var p = key.Split('|');
            if (p[0] == "type" && p.Length >= 3)
                return $"{TrimProject(p[1])} [{p[2]}]";
            if (p[0] == "inst" && p.Length >= 4)
                return $"{p[1]} > {p[2]} : {ShortHeader(p[3])}";
            return key;
        }

        private static string TrimProject(string viewPath)
        {
            var i = viewPath.IndexOf("\\Program blocks\\", StringComparison.Ordinal);
            return i >= 0 ? viewPath.Substring(i + "\\Program blocks\\".Length) : viewPath;
        }

        private static string ShortHeader(string header)
        {
            // '"Alarm text" - English (United States) / [en-US] / Event text' -> 'Alarm text [en-US]'
            var q = header.Split('"');
            var lang = System.Text.RegularExpressions.Regex.Match(header, @"\[[^\]]+\]").Value;
            return q.Length >= 3 ? (q[1] + " " + lang).Trim() : header;
        }

        private static string TempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "tia-mcp", "alarmtexts_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void TryDelete(string dir)
        {
            try { Directory.Delete(dir, true); }
            catch (Exception ex) { Log.Debug($"Temp folder {dir} not deleted: {ex.Message}"); }
        }
    }
}
