using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TiaMcp.Tia
{
    /// <summary>
    /// Minimal reader/patcher for the single-sheet XLSX files that TIA Portal writes for project texts and
    /// alarm instance texts. Reads shared and inline strings; patches cells as inline strings.
    /// Only the first worksheet (xl/worksheets/sheet.xml) is used: TIA puts the data there.
    /// </summary>
    public sealed class XlsxSheet
    {
        private static readonly XNamespace Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private const string SheetEntry = "xl/worksheets/sheet.xml";
        private const string SharedEntry = "xl/sharedStrings.xml";

        private readonly XDocument _sheet;
        private readonly List<string> _shared;

        /// <summary>Rows by row number; each row maps column letters to values.</summary>
        public SortedDictionary<int, Dictionary<string, string>> Rows { get; } = new SortedDictionary<int, Dictionary<string, string>>();

        private XlsxSheet(XDocument sheet, List<string> shared)
        {
            _sheet = sheet;
            _shared = shared;
            foreach (var row in _sheet.Descendants(Ns + "row"))
            {
                var r = int.Parse((string)row.Attribute("r"));
                var cells = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var c in row.Elements(Ns + "c"))
                    cells[Column((string)c.Attribute("r"))] = CellValue(c);
                Rows[r] = cells;
            }
        }

        public static XlsxSheet Load(string path)
        {
            using (var zip = ZipFile.OpenRead(path))
            {
                var shared = new List<string>();
                var se = zip.GetEntry(SharedEntry);
                if (se != null)
                    using (var s = se.Open())
                        shared = XDocument.Load(s).Root!.Elements(Ns + "si").Select(si => string.Concat(si.Descendants(Ns + "t").Select(t => t.Value))).ToList();
                var we = zip.GetEntry(SheetEntry) ?? throw new ToolException($"{Path.GetFileName(path)}: no worksheet found");
                using (var s = we.Open())
                    return new XlsxSheet(XDocument.Load(s), shared);
            }
        }

        /// <summary>Header row (row 1): column letter -> header text.</summary>
        public Dictionary<string, string> Header => Rows.TryGetValue(1, out var h) ? h : new Dictionary<string, string>();

        public string Get(int row, string column) =>
            Rows.TryGetValue(row, out var cells) && cells.TryGetValue(column, out var v) ? v : "";

        /// <summary>Sets a cell to an inline string (creates the cell if needed).</summary>
        public void Set(int row, string column, string value)
        {
            var rowEl = _sheet.Descendants(Ns + "row").First(x => (string)x.Attribute("r") == row.ToString());
            var reference = column + row;
            var cell = rowEl.Elements(Ns + "c").FirstOrDefault(c => (string)c.Attribute("r") == reference);
            if (cell == null)
            {
                cell = new XElement(Ns + "c", new XAttribute("r", reference));
                var after = rowEl.Elements(Ns + "c").LastOrDefault(c => ColumnIndex(Column((string)c.Attribute("r"))) < ColumnIndex(column));
                if (after == null) rowEl.AddFirst(cell); else after.AddAfterSelf(cell);
            }
            cell.RemoveNodes();
            cell.SetAttributeValue("t", "inlineStr");
            cell.Add(new XElement(Ns + "is", new XElement(Ns + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), value)));
            Rows[row][column] = value;
        }

        /// <summary>Writes the patched sheet into a copy of the original file.</summary>
        public void SaveAs(string originalPath, string newPath)
        {
            File.Copy(originalPath, newPath, true);
            using (var zip = ZipFile.Open(newPath, ZipArchiveMode.Update))
            {
                zip.GetEntry(SheetEntry)?.Delete();
                var entry = zip.CreateEntry(SheetEntry);
                using (var s = entry.Open())
                using (var w = new StreamWriter(s, new UTF8Encoding(false)))
                    _sheet.Save(w, SaveOptions.DisableFormatting);
            }
        }

        private string CellValue(XElement c)
        {
            var type = (string)c.Attribute("t");
            if (type == "inlineStr")
                return string.Concat(c.Descendants(Ns + "t").Select(t => t.Value));
            var v = c.Element(Ns + "v")?.Value ?? "";
            if (type == "s" && int.TryParse(v, out var i) && i >= 0 && i < _shared.Count)
                return _shared[i];
            return v;
        }

        private static string Column(string reference) => Regex.Match(reference ?? "", "^[A-Z]+").Value;

        private static int ColumnIndex(string column) => column.Aggregate(0, (acc, ch) => acc * 26 + (ch - 'A' + 1));
    }
}
