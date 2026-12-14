using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace TiaMcp.Tia
{
    /// <summary>
    /// Reads SimaticML block documents (Siemens-free, works without TIA).
    ///
    /// Text comparison does not assume where TIA stores Program_Alarm texts. Every
    /// MultilingualTextItem and every Text/Comment-like value is collected under a stable key
    /// built from the element path (element names, Name/CompositionName attributes, culture),
    /// with the volatile ID attributes left out. Before/after exports can then be compared key by key.
    /// </summary>
    public static class SimaticMl
    {
        public sealed class BlockInfo
        {
            public string Type = "";     // FB, FC, OB, GlobalDB, InstanceDB, ArrayDB
            public string Name = "";
            public string Number = "";
            public string Language = "";
            public List<string> ProgramAlarmMembers = new List<string>();
            public string Summary =>
                $"{Name} [{Type}{(Number.Length > 0 ? " " + Number : "")}]" + (Language.Length > 0 ? " " + Language : "") +
                (ProgramAlarmMembers.Count > 0 ? $", Program_Alarm instances: {string.Join(", ", ProgramAlarmMembers)}" : "");
        }

        /// <summary>Parses and validates: well-formed XML, root Document, exactly one SW.Blocks.* element.</summary>
        public static BlockInfo Parse(string xml, out XDocument doc)
        {
            if (string.IsNullOrWhiteSpace(xml))
                throw new ToolException("xml_text is empty.");
            try
            {
                doc = XDocument.Parse(xml.TrimStart('﻿'), LoadOptions.None);
            }
            catch (XmlException ex)
            {
                throw new ToolException($"xml_text is not well-formed XML (line {ex.LineNumber}, position {ex.LinePosition}): {ex.Message}");
            }

            var root = doc.Root;
            if (root == null || root.Name.LocalName != "Document")
                throw new ToolException("Not a SimaticML document: the root element must be <Document>.");
            var blocks = root.Elements().Where(e => e.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal)).ToList();
            if (blocks.Count != 1)
                throw new ToolException($"Expected exactly one block (<SW.Blocks.*>) in the document, found {blocks.Count}.");

            var block = blocks[0];
            var attributes = block.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeList");
            string Attr(string name) => attributes?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? "";

            var info = new BlockInfo
            {
                Type = block.Name.LocalName.Substring("SW.Blocks.".Length),
                Name = Attr("Name"),
                Number = Attr("Number"),
                Language = Attr("ProgrammingLanguage"),
            };
            if (info.Name.Length == 0)
                throw new ToolException("The block in the XML has no <Name> in its AttributeList.");

            info.ProgramAlarmMembers = block.Descendants()
                .Where(e => e.Name.LocalName == "Member"
                            && string.Equals((string?)e.Attribute("Datatype")?.Value?.Trim('"'), "Program_Alarm", StringComparison.OrdinalIgnoreCase))
                .Select(MemberPath)
                .Distinct()
                .ToList();
            return info;
        }

        /// <summary>Dotted path of an interface member (Section/Outer.Inner).</summary>
        private static string MemberPath(XElement member)
        {
            var names = member.AncestorsAndSelf()
                .Where(e => e.Name.LocalName == "Member" || e.Name.LocalName == "Section")
                .Reverse()
                .Select(e => (string?)e.Attribute("Name") ?? "?");
            return string.Join(".", names);
        }

        /// <summary>
        /// All texts of the block with a stable key. Includes MultilingualTextItem texts (with culture),
        /// member comments and any element named *Text* that holds plain text.
        /// </summary>
        public static Dictionary<string, string> Texts(XDocument doc)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var e in doc.Descendants())
            {
                var local = e.Name.LocalName;
                if (local == "MultilingualTextItem")
                {
                    var attrs = e.Elements().FirstOrDefault(x => x.Name.LocalName == "AttributeList");
                    var culture = attrs?.Elements().FirstOrDefault(x => x.Name.LocalName == "Culture")?.Value ?? "?";
                    var text = attrs?.Elements().FirstOrDefault(x => x.Name.LocalName == "Text")?.Value ?? "";
                    Add(result, Key(e.Parent ?? e) + " [" + culture + "]", text);
                }
                else if (!e.HasElements
                         && e.Ancestors().All(a => a.Name.LocalName != "MultilingualTextItem")
                         && (local.IndexOf("Text", StringComparison.OrdinalIgnoreCase) >= 0
                             || local.IndexOf("Alarm", StringComparison.OrdinalIgnoreCase) >= 0
                             || local == "Comment"
                             || InsideProgramAlarm(e)))
                {
                    var lang = (string?)e.Attribute("Lang") ?? (string?)e.Attribute("Culture");
                    Add(result, Key(e) + (lang != null ? " [" + lang + "]" : ""), e.Value);
                }
            }
            return result;
        }

        /// <summary>Everything inside a Program_Alarm member counts: we do not know in advance where TIA keeps its texts.</summary>
        private static bool InsideProgramAlarm(XElement e) =>
            e.Ancestors().Any(a => a.Name.LocalName == "Member"
                                   && string.Equals((string?)a.Attribute("Datatype")?.Value?.Trim('"'), "Program_Alarm", StringComparison.OrdinalIgnoreCase));

        private static void Add(Dictionary<string, string> dict, string key, string value)
        {
            var k = key;
            var n = 2;
            while (dict.ContainsKey(k))
                k = key + " #" + n++;
            dict[k] = value;
        }

        /// <summary>Stable path: element names plus Name / CompositionName / Datatype hints, without ID attributes.</summary>
        private static string Key(XElement e)
        {
            var parts = new List<string>();
            foreach (var a in e.AncestorsAndSelf().Reverse())
            {
                var local = a.Name.LocalName;
                if (local == "Document" || local == "ObjectList" || local == "AttributeList" || local == "Sections")
                    continue;
                var label = local;
                var name = (string?)a.Attribute("Name");
                var composition = (string?)a.Attribute("CompositionName");
                if (name != null) label += "(" + name + ")";
                else if (composition != null) label += "(" + composition + ")";
                if (local == "MultilingualText" || local == "CompileUnit")
                {
                    // Several siblings share CompositionName; their order is stable within a block.
                    var index = a.Parent?.Elements(a.Name).Where(s => (string?)s.Attribute("CompositionName") == composition).ToList().IndexOf(a) ?? 0;
                    if (index > 0) label += "#" + index;
                }
                parts.Add(label);
            }
            return string.Join("/", parts);
        }

        /// <summary>Is this text key related to an alarm (Program_Alarm member path, or 'Alarm' in the path)?</summary>
        public static bool IsAlarmKey(string key, IEnumerable<string> alarmMembers)
        {
            if (key.IndexOf("Alarm", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            foreach (var member in alarmMembers)
            {
                var leaf = member.Split('.').Last();
                if (key.IndexOf("Member(" + leaf + ")", StringComparison.Ordinal) >= 0)
                    return true;
            }
            return false;
        }

        public sealed class Comparison
        {
            public List<string> Lost = new List<string>();        // before had it, incoming had it, after lost/changed it
            public List<string> Intended = new List<string>();    // incoming changed it on purpose and after has it
            public List<string> Unchanged = new List<string>();
            public List<string> Other = new List<string>();       // keys only in after (added by TIA) etc.
        }

        /// <summary>
        /// Three-way comparison of texts: before (old block), incoming (XML being imported), after (new export).
        /// A text is expected to end up as the incoming XML says. Anything else is reported as a loss.
        /// </summary>
        public static Comparison Compare(Dictionary<string, string>? before, Dictionary<string, string> incoming,
                                         Dictionary<string, string> after, Func<string, bool> filter)
        {
            var c = new Comparison();
            var keys = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var k in incoming.Keys.Concat(after.Keys).Concat(before?.Keys ?? Enumerable.Empty<string>()))
                if (filter(k))
                    keys.Add(k);

            foreach (var key in keys)
            {
                string? b = null, i = null, a = null;
                before?.TryGetValue(key, out b);
                incoming.TryGetValue(key, out i);
                after.TryGetValue(key, out a);

                if (i != null)
                {
                    if (a == i)
                    {
                        if (b != null && b != i) c.Intended.Add($"{key}: '{b}' -> '{i}'");
                        else if (b == null) c.Intended.Add($"{key}: (new) '{i}'");
                        else c.Unchanged.Add($"{key}: '{a}'");
                    }
                    else
                    {
                        c.Lost.Add($"{key}: XML had '{i}', block now has {(a == null ? "NOTHING" : "'" + a + "'")}" +
                                   (b != null ? $" (before import: '{b}')" : ""));
                    }
                }
                else if (b != null)
                {
                    // The incoming XML does not contain this text at all.
                    if (a == b) c.Unchanged.Add($"{key}: '{a}' (not in XML, kept)");
                    else c.Lost.Add($"{key}: before '{b}', now {(a == null ? "NOTHING" : "'" + a + "'")} (the XML did not contain this text)");
                }
                else if (a != null)
                {
                    c.Other.Add($"{key}: '{a}' (added by TIA)");
                }
            }
            return c;
        }

        public static string Format(Comparison c, string title)
        {
            var sb = new StringBuilder();
            sb.AppendLine(title);
            if (c.Lost.Count > 0)
            {
                sb.AppendLine($"!!! WARNING: {c.Lost.Count} TEXT(S) LOST OR CHANGED WITHOUT BEING CHANGED IN THE XML !!!");
                foreach (var l in c.Lost) sb.AppendLine("  LOST   " + l);
            }
            foreach (var l in c.Intended) sb.AppendLine("  CHANGE " + l);
            foreach (var l in c.Unchanged) sb.AppendLine("  same   " + l);
            foreach (var l in c.Other) sb.AppendLine("  added  " + l);
            if (c.Lost.Count + c.Intended.Count + c.Unchanged.Count + c.Other.Count == 0)
                sb.AppendLine("  (no texts found)");
            return sb.ToString().TrimEnd();
        }
    }
}
