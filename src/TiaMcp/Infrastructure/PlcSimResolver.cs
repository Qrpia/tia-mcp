using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace TiaMcp.Infrastructure
{
    /// <summary>
    /// Loads the S7-PLCSIM Advanced Runtime API (Siemens.Simatic.Simulation.Runtime.Api.x64.dll) from its installation
    /// at run time (AssemblyResolve). The DLL is never copied next to the exe: it needs the native PLCSIM Advanced
    /// files that sit in its own folder.
    ///
    /// Folders tried, first match wins:
    ///   1. %PlcSimAdvApiDir%                                   (explicit folder with the DLL)
    ///   2. %CommonProgramFiles(x86)%\Siemens\PLCSIMADV\API\&lt;highest version&gt;
    ///   3. %CommonProgramFiles%\Siemens\PLCSIMADV\API\&lt;highest version&gt;
    ///
    /// This class must not reference any PLCSIM type.
    /// </summary>
    public static class PlcSimResolver
    {
        public const string AssemblyName = "Siemens.Simatic.Simulation.Runtime.Api.x64";

        private static readonly object Gate = new object();
        private static bool _searched;
        private static string? _selectedDir;
        private static readonly List<string> Checked = new List<string>();

        public static void Register()
        {
            AppDomain.CurrentDomain.AssemblyResolve -= OnAssemblyResolve;
            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
        }

        /// <summary>Folder with the API DLL, or null when PLCSIM Advanced is not installed.</summary>
        public static string? SelectedDirectory
        {
            get { EnsureSelected(); return _selectedDir; }
        }

        public static string Diagnostics()
        {
            EnsureSelected();
            var lines = new List<string>
            {
                _selectedDir != null
                    ? $"PLCSIM Advanced API folder: {_selectedDir}"
                    : "S7-PLCSIM Advanced Runtime API not found.",
                "Checked:",
            };
            lines.AddRange(Checked.Select(c => "  - " + c));
            if (_selectedDir == null)
                lines.Add("Fix: install S7-PLCSIM Advanced (V7.0 or newer), or set PlcSimAdvApiDir to the folder with " + AssemblyName + ".dll.");
            return string.Join(Environment.NewLine, lines);
        }

        private static Assembly? OnAssemblyResolve(object? sender, ResolveEventArgs args)
        {
            var name = new AssemblyName(args.Name).Name;
            if (!string.Equals(name, AssemblyName, StringComparison.OrdinalIgnoreCase))
                return null;
            var dir = SelectedDirectory;
            if (dir == null)
            {
                Log.Error("AssemblyResolve: PLCSIM Advanced API requested but not found." + Environment.NewLine + Diagnostics());
                return null;
            }
            var path = Path.Combine(dir, AssemblyName + ".dll");
            Log.Info($"Loading {path}");
            return Assembly.LoadFrom(path);
        }

        private static void EnsureSelected()
        {
            lock (Gate)
            {
                if (_searched)
                    return;
                _searched = true;
                foreach (var dir in Candidates())
                {
                    var file = Path.Combine(dir, AssemblyName + ".dll");
                    if (File.Exists(file))
                    {
                        Checked.Add(file + " (found)");
                        _selectedDir = dir;
                        return;
                    }
                    Checked.Add(file + " (missing)");
                }
            }
        }

        private static IEnumerable<string> Candidates()
        {
            var explicitDir = Environment.GetEnvironmentVariable("PlcSimAdvApiDir");
            if (!string.IsNullOrWhiteSpace(explicitDir))
                yield return explicitDir!.Trim().Trim('"');

            var roots = new[]
            {
                Environment.GetEnvironmentVariable("CommonProgramFiles(x86)"),
                Environment.GetEnvironmentVariable("CommonProgramFiles"),
                @"C:\Program Files (x86)\Common Files",
            };
            foreach (var root in roots.Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var apiRoot = Path.Combine(root!, "Siemens", "PLCSIMADV", "API");
                if (!Directory.Exists(apiRoot))
                {
                    Checked.Add(apiRoot + " (missing)");
                    continue;
                }
                // Version folders: 3.0, 4.0, ..., 7.0. Newest first.
                var versions = Directory.GetDirectories(apiRoot)
                    .Select(d => new { Dir = d, Ok = Version.TryParse(Path.GetFileName(d), out var v), V = v })
                    .Where(x => x.Ok)
                    .OrderByDescending(x => x.V)
                    .Select(x => x.Dir);
                foreach (var dir in versions)
                    yield return dir;
            }
        }
    }
}
