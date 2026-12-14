using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Siemens.Engineering.Compiler;
using TiaMcp.Infrastructure;

namespace TiaMcp.Tia
{
    public static class CompileService
    {
        public static string Compile(PlcEntry plc, bool includeInfo)
        {
            var compilable = plc.Software.GetService<ICompilable>()
                             ?? throw new ToolException($"PLC {plc.Name} does not offer compilation (ICompilable).");
            Log.Info($"Compiling PLC {plc.Name}");
            var result = compilable.Compile();

            var rows = new List<(string State, string Path, string Text)>();
            foreach (var message in result.Messages)
                Flatten(message, new List<string>(), rows);

            var sb = new StringBuilder();
            sb.AppendLine($"Compile {plc.Name}: {result.State} (errors: {result.ErrorCount}, warnings: {result.WarningCount})");
            var shown = rows.Where(r => includeInfo || r.State == "Error" || r.State == "Warning").ToList();
            foreach (var row in shown.OrderBy(r => r.State == "Error" ? 0 : r.State == "Warning" ? 1 : 2))
                sb.AppendLine($"[{row.State}] {row.Path}: {row.Text}");
            if (shown.Count == 0)
                sb.AppendLine(result.ErrorCount + result.WarningCount == 0 ? "No errors or warnings." : "No individual messages returned.");
            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// The result is a tree (PLC > folder > block > network ...). Every node has a Description;
        /// the leaves carry the actual error text. Path is built from the ancestors.
        /// </summary>
        private static void Flatten(CompilerResultMessage message, List<string> ancestors, List<(string, string, string)> rows)
        {
            var path = ReadString(message, "Path");
            var description = message.Description ?? "";
            var state = message.State.ToString();
            var children = message.Messages.ToList();

            var label = !string.IsNullOrWhiteSpace(path) ? path! : description;
            var here = new List<string>(ancestors);
            if (!string.IsNullOrWhiteSpace(label) && (here.Count == 0 || here[here.Count - 1] != label))
                here.Add(label);

            if (children.Count == 0)
            {
                var location = string.Join(" > ", ancestors.Concat(string.IsNullOrWhiteSpace(path) ? Enumerable.Empty<string>() : new[] { path! }));
                rows.Add((NormalizeState(state), location.Length > 0 ? location : "(project)", description));
                return;
            }

            foreach (var child in children)
                Flatten(child, here, rows);
        }

        private static string NormalizeState(string state) =>
            state == "Error" ? "Error" : state == "Warning" ? "Warning" : "Info";

        /// <summary>Path exists on CompilerResultMessage in the real API; read it by reflection to stay version-tolerant.</summary>
        private static string? ReadString(object target, string property)
        {
            try { return target.GetType().GetProperty(property)?.GetValue(target, null) as string; }
            catch { return null; }
        }
    }
}
