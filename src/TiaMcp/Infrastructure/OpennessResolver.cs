using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.Win32;

namespace TiaMcp.Infrastructure
{
    /// <summary>
    /// Loads Siemens.Engineering*.dll from the TIA Portal V20 installation at run time (AssemblyResolve).
    /// The assemblies are never copied next to the exe or into the repository.
    ///
    /// Folders are tried in this order, and the first one that contains Siemens.Engineering*.dll wins:
    ///   1. %TiaPublicApiDir%                          (explicit folder with the DLLs)
    ///   2. %TiaPortalLocation%\PublicAPI\V20[\net48]  (TIA installation folder)
    ///   3. Registry: HKLM\SOFTWARE\Siemens\Automation\Openness\20.*\PublicAPI\* (paths of the DLLs)
    ///   4. Registry: INSTALLPATH of "Totally Integrated Automation Portal V20" + \PublicAPI\V20[\net48]
    ///   5. C:\Program Files\Siemens\Automation\Portal V20\PublicAPI\V20[\net48]
    ///
    /// A folder is accepted only when its Siemens.Engineering.dll has the same assembly version the server
    /// was compiled against (V20 = 20.0.0.0). The registry lists every API version TIA ships (V17, V18, ...),
    /// and loading an older one makes types and members disappear at run time.
    ///
    /// This class must not reference any Siemens type.
    /// </summary>
    public static class OpennessResolver
    {
        private const string DefaultInstallDir = @"C:\Program Files\Siemens\Automation\Portal V20";
        private static readonly string[] PublicApiSuffixes = { @"PublicAPI\V20\net48", @"PublicAPI\V20" };

        private static readonly object Gate = new object();
        private static string? _selectedDir;
        private static List<string>? _checked;

        public static void Register()
        {
            AppDomain.CurrentDomain.AssemblyResolve -= OnAssemblyResolve;
            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
        }

        /// <summary>The folder the assemblies are loaded from, or null when nothing was found.</summary>
        public static string? SelectedDirectory
        {
            get { EnsureSelected(); return _selectedDir; }
        }

        /// <summary>Human readable list of the places that were checked.</summary>
        public static string Diagnostics()
        {
            EnsureSelected();
            var lines = new List<string>();
            lines.Add(_selectedDir != null
                ? $"Openness assemblies folder: {_selectedDir}"
                : "No usable Openness assemblies found" + (CompiledAgainst != null ? $" (need Siemens.Engineering {CompiledAgainst})." : "."));
            lines.Add("Checked:");
            lines.AddRange((_checked ?? new List<string>()).Select(c => "  - " + c));
            if (_selectedDir == null)
                lines.Add("Fix: install TIA Portal V20 with the 'TIA Openness' option, or set TiaPortalLocation " +
                          "(TIA install folder) or TiaPublicApiDir (folder with Siemens.Engineering*.dll).");
            return string.Join(Environment.NewLine, lines);
        }

        private static Assembly? OnAssemblyResolve(object? sender, ResolveEventArgs args)
        {
            var name = new AssemblyName(args.Name).Name;
            if (name == null || !name.StartsWith("Siemens.Engineering", StringComparison.OrdinalIgnoreCase))
                return null;

            var dir = SelectedDirectory;
            if (dir == null)
            {
                Log.Error($"AssemblyResolve: {name} requested but no Openness folder was found.{Environment.NewLine}{Diagnostics()}");
                return null;
            }

            var path = Path.Combine(dir, name + ".dll");
            if (!File.Exists(path))
            {
                Log.Warn($"AssemblyResolve: {path} does not exist.");
                return null;
            }

            var loaded = Assembly.LoadFrom(path);
            Log.Info($"AssemblyResolve: {args.Name} -> {path} ({loaded.GetName().Version})");
            return loaded;
        }

        private static void EnsureSelected()
        {
            lock (Gate)
            {
                if (_checked != null)
                    return;
                var checkedList = new List<string>();
                foreach (var candidate in Candidates(checkedList))
                {
                    if (string.IsNullOrWhiteSpace(candidate))
                        continue;
                    var dir = candidate.Trim().Trim('"');
                    if (checkedList.Any(c => c.StartsWith(dir + " ->", StringComparison.OrdinalIgnoreCase)))
                        continue;
                    var version = OpennessVersion(dir);
                    if (version == null)
                    {
                        checkedList.Add($"{dir} -> no Siemens.Engineering.dll");
                        continue;
                    }
                    var expected = CompiledAgainst;
                    var ok = expected == null || version == expected;
                    checkedList.Add($"{dir} -> Siemens.Engineering {version}" +
                                    (ok ? " OK" : $" (skipped: server was built against {expected})"));
                    if (ok)
                    {
                        _selectedDir = dir;
                        break;
                    }
                }
                _checked = checkedList;
            }
        }

        /// <summary>
        /// Assembly version of Siemens.Engineering the server references, or null for a build against the
        /// compile-only stub (version 1.0.0.0), where any installed version is accepted.
        /// </summary>
        public static Version? CompiledAgainst
        {
            get
            {
                var reference = typeof(OpennessResolver).Assembly.GetReferencedAssemblies()
                    .FirstOrDefault(a => string.Equals(a.Name, "Siemens.Engineering", StringComparison.OrdinalIgnoreCase));
                if (reference?.Version == null || reference.Version == new Version(1, 0, 0, 0))
                    return null;
                return reference.Version;
            }
        }

        /// <summary>Assembly version of Siemens.Engineering.dll in a folder (read without loading it), or null.</summary>
        private static Version? OpennessVersion(string dir)
        {
            try
            {
                var path = Path.Combine(dir, "Siemens.Engineering.dll");
                if (!File.Exists(path))
                    return null;
                return AssemblyName.GetAssemblyName(path).Version;
            }
            catch
            {
                return null;
            }
        }

        private static IEnumerable<string> Candidates(List<string> notes)
        {
            var explicitDir = Environment.GetEnvironmentVariable("TiaPublicApiDir");
            if (!string.IsNullOrWhiteSpace(explicitDir))
                yield return explicitDir!;
            else
                notes.Add("env TiaPublicApiDir: not set");

            var location = Environment.GetEnvironmentVariable("TiaPortalLocation");
            if (!string.IsNullOrWhiteSpace(location))
            {
                foreach (var suffix in PublicApiSuffixes)
                    yield return Path.Combine(location!.Trim().Trim('"'), suffix);
            }
            else
            {
                notes.Add("env TiaPortalLocation: not set");
            }

            foreach (var dir in OpennessRegistryDirs(notes))
                yield return dir;

            foreach (var installDir in InstallPathsFromRegistry(notes))
                foreach (var suffix in PublicApiSuffixes)
                    yield return Path.Combine(installDir, suffix);

            foreach (var suffix in PublicApiSuffixes)
                yield return Path.Combine(DefaultInstallDir, suffix);
        }

        /// <summary>HKLM\SOFTWARE\Siemens\Automation\Openness\20.x\PublicAPI\&lt;version&gt; holds the DLL paths as values.</summary>
        private static IEnumerable<string> OpennessRegistryDirs(List<string> notes)
        {
            var result = new List<string>();
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var openness = hklm.OpenSubKey(@"SOFTWARE\Siemens\Automation\Openness");
                if (openness == null)
                {
                    notes.Add(@"registry HKLM\SOFTWARE\Siemens\Automation\Openness: not found");
                    return result;
                }
                foreach (var versionName in openness.GetSubKeyNames().Where(n => n.StartsWith("20", StringComparison.Ordinal)))
                {
                    using var publicApi = openness.OpenSubKey(versionName + @"\PublicAPI");
                    if (publicApi == null)
                        continue;
                    // 20.x first; older API versions (17.0.0.0 ...) are listed too and are skipped by the version check.
                    foreach (var apiVersion in publicApi.GetSubKeyNames().OrderByDescending(n => n, StringComparer.Ordinal))
                    {
                        using var apiKey = publicApi.OpenSubKey(apiVersion);
                        if (apiKey == null)
                            continue;
                        foreach (var valueName in apiKey.GetValueNames())
                        {
                            if (apiKey.GetValue(valueName) is string value
                                && value.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                                && Path.GetFileName(value).StartsWith("Siemens.Engineering", StringComparison.OrdinalIgnoreCase))
                            {
                                var dir = Path.GetDirectoryName(value);
                                if (!string.IsNullOrEmpty(dir) && !result.Contains(dir!, StringComparer.OrdinalIgnoreCase))
                                    result.Add(dir!);
                            }
                        }
                    }
                }
                if (result.Count == 0)
                    notes.Add(@"registry HKLM\SOFTWARE\Siemens\Automation\Openness\20.*: no DLL paths");
            }
            catch (Exception ex)
            {
                notes.Add($"registry Openness: {ex.Message}");
            }
            return result;
        }

        private static IEnumerable<string> InstallPathsFromRegistry(List<string> notes)
        {
            var result = new List<string>();
            var keys = new[]
            {
                @"SOFTWARE\Siemens\Automation\InstalledApps\Totally Integrated Automation Portal V20",
                @"SOFTWARE\Siemens\Automation\_InstalledSW\TIAP20\Global",
            };
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                foreach (var keyPath in keys)
                {
                    try
                    {
                        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                        using var key = hklm.OpenSubKey(keyPath);
                        if (key == null)
                            continue;
                        var path = (key.GetValue("INSTALLPATH") ?? key.GetValue("Path")) as string;
                        if (!string.IsNullOrWhiteSpace(path) && !result.Contains(path!, StringComparer.OrdinalIgnoreCase))
                            result.Add(path!.Trim().Trim('"'));
                    }
                    catch (Exception ex)
                    {
                        notes.Add($@"registry HKLM\{keyPath}: {ex.Message}");
                    }
                }
            }
            if (result.Count == 0)
                notes.Add("registry install path of TIA Portal V20: not found");
            return result;
        }
    }
}
