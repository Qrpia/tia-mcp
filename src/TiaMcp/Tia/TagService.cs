using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.SW.Tags;

namespace TiaMcp.Tia
{
    public static class TagService
    {
        public static string ListTagTables(PlcEntry plc)
        {
            var tables = new List<(PlcTagTable Table, string Path)>();
            Walk(plc.Software.TagTableGroup, "", tables);
            var sb = new StringBuilder();
            sb.AppendLine($"PLC {plc.Name} - PLC tag tables ({tables.Count})");
            foreach (var (table, path) in tables)
            {
                int tags, constants;
                try { tags = table.Tags.Count(); } catch { tags = -1; }
                try { constants = table.UserConstants.Count(); } catch { constants = -1; }
                var isDefault = false;
                try { isDefault = table.IsDefault; } catch { /* optional */ }
                sb.AppendLine($"  {path}{(isDefault ? " (default)" : "")}: {Count(tags)} tag(s), {Count(constants)} constant(s)");
            }
            return sb.ToString().TrimEnd();
        }

        public static string ExportTagTable(PlcEntry plc, string tableName)
        {
            var table = FindTable(plc, tableName);
            var sb = new StringBuilder();
            sb.AppendLine($"Tag table '{table.Name}' (PLC {plc.Name})");
            sb.AppendLine();
            sb.AppendLine("| Name | Data type | Address | Comment |");
            sb.AppendLine("|---|---|---|---|");
            var n = 0;
            foreach (var tag in table.Tags)
            {
                n++;
                sb.AppendLine($"| {Cell(tag.Name)} | {Cell(tag.DataTypeName)} | {Cell(tag.LogicalAddress)} | {Cell(CommentText(tag.Comment))} |");
            }
            if (n == 0)
                sb.AppendLine("| (no tags) | | | |");

            var constants = table.UserConstants.ToList();
            if (constants.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("User constants:");
                sb.AppendLine();
                sb.AppendLine("| Name | Data type | Value | Comment |");
                sb.AppendLine("|---|---|---|---|");
                foreach (var c in constants)
                    sb.AppendLine($"| {Cell(c.Name)} | {Cell(c.DataTypeName)} | {Cell(c.Value)} | {Cell(CommentText(c.Comment))} |");
            }
            return sb.ToString().TrimEnd();
        }

        private static PlcTagTable FindTable(PlcEntry plc, string tableName)
        {
            if (string.IsNullOrWhiteSpace(tableName))
                throw new ToolException("table is empty.");
            var wanted = tableName.Trim().Trim('/').Replace('\\', '/');
            var tables = new List<(PlcTagTable Table, string Path)>();
            Walk(plc.Software.TagTableGroup, "", tables);
            var matches = tables.Where(t => string.Equals(t.Path, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0)
                matches = tables.Where(t => string.Equals(t.Table.Name, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 1)
                return matches[0].Table;
            if (matches.Count > 1)
                throw new ToolException($"'{tableName}' matches more than one tag table: {string.Join(", ", matches.Select(m => m.Path))}");
            throw new ToolException($"Tag table '{tableName}' not found. Available: {string.Join(", ", tables.Select(t => t.Path))}");
        }

        private static void Walk(PlcTagTableGroup group, string prefix, List<(PlcTagTable, string)> result)
        {
            foreach (var table in group.TagTables)
                result.Add((table, prefix + table.Name));
            foreach (var sub in group.Groups)
                Walk(sub, prefix + sub.Name + "/", result);
        }

        /// <summary>First non-empty text of a multilingual comment.</summary>
        private static string CommentText(MultilingualText? text)
        {
            if (text == null)
                return "";
            try
            {
                foreach (var item in text.Items)
                    if (!string.IsNullOrWhiteSpace(item.Text))
                        return item.Text;
            }
            catch
            {
                // comment is optional
            }
            return "";
        }

        private static string Cell(string? value) =>
            (value ?? "").Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ").Trim();

        private static string Count(int value) => value < 0 ? "?" : value.ToString();
    }
}
