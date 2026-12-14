using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering;
using TiaMcp.Infrastructure;

namespace TiaMcp.Tia
{
    /// <summary>
    /// The connection to TIA Portal and the open project. Used only from the Openness thread.
    /// </summary>
    public sealed class TiaSession
    {
        private static TiaSession? _current;

        private TiaPortal? _portal;
        private bool _ownsPortal;
        private Project? _project;
        private volatile bool _portalDisposed;
        private string? _backupPath;
        private string? _backupForProject;

        private TiaSession() { }

        public static TiaSession Current
        {
            get
            {
                if (_current == null)
                {
                    _current = new TiaSession();
                    TiaSessionOptions.ShutdownHook = _current.Shutdown;
                }
                return _current;
            }
        }

        private static ServerOptions Options => TiaSessionOptions.Current;

        public string? BackupPath => _backupPath;

        // ---------------------------------------------------------------- connect

        public string Attach(int? processId)
        {
            var processes = TiaPortal.GetProcesses();
            if (processes.Count == 0)
                throw new ToolException("No running TIA Portal was found. Start TIA Portal V20 and open your project, or use tia_open_project.");

            TiaPortalProcess process;
            if (processId.HasValue)
            {
                process = processes.FirstOrDefault(p => p.Id == processId.Value)
                          ?? throw new ToolException($"No TIA Portal process with id {processId}. Running: {DescribeProcesses(processes)}");
            }
            else
            {
                var withUi = processes.Where(p => p.Mode == TiaPortalMode.WithUserInterface).ToList();
                var pool = withUi.Count > 0 ? withUi : processes.ToList();
                var withProject = pool.Where(p => p.ProjectPath != null).ToList();
                if (withProject.Count > 1)
                    throw new ToolException("More than one TIA Portal has a project open. Call tia_attach again with process_id. Running: "
                                            + DescribeProcesses(processes));
                process = withProject.FirstOrDefault() ?? pool.First();
            }

            if (_portal != null && !_portalDisposed && !_ownsPortal && _attachedProcessId == process.Id)
                return Describe("Already attached");

            ReleasePortal();
            Log.Info($"Attaching to TIA Portal process {process.Id} ({process.ProjectPath?.FullName ?? "no project"}). " +
                     "On the first attach TIA Portal shows an access prompt - confirm it there.");
            _portal = process.Attach();
            _ownsPortal = false;
            _attachedProcessId = process.Id;
            HookDisposed(_portal);
            _project = _portal.Projects.FirstOrDefault();
            return Describe("Attached to TIA Portal process " + process.Id);
        }

        private int? _attachedProcessId;

        public string OpenProject(string path, bool withUserInterface)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ToolException("path is empty.");
            var file = new FileInfo(path.Trim().Trim('"'));
            if (!file.Exists)
                throw new ToolException($"Project file not found: {file.FullName}");
            var ext = file.Extension.ToLowerInvariant();
            if (ext != ".ap20")
                throw new ToolException($"Expected a TIA Portal V20 project (*.ap20), got '{file.Name}'. " +
                                        "Older projects must be upgraded in TIA Portal first; this server does not upgrade projects.");

            CheckPortal();
            if (_project != null)
            {
                if (string.Equals(_project.Path.FullName, file.FullName, StringComparison.OrdinalIgnoreCase))
                    return Describe("Project already open");
                if (!_ownsPortal)
                    throw new ToolException($"The attached TIA Portal already has project '{_project.Name}' open. " +
                                            "Close it in TIA Portal first, or start a separate instance with tia_open_project after detaching.");
                if (_project.IsModified)
                    throw new ToolException($"Project '{_project.Name}' has unsaved changes. Call tia_save_project first.");
                Log.Info($"Closing project {_project.Name}");
                _project.Close();
                _project = null;
            }

            if (_portal == null)
            {
                var mode = withUserInterface ? TiaPortalMode.WithUserInterface : TiaPortalMode.WithoutUserInterface;
                Log.Info($"Starting TIA Portal ({mode}). This can take a minute.");
                _portal = new TiaPortal(mode);
                _ownsPortal = true;
                _attachedProcessId = null;
                HookDisposed(_portal);
            }

            Log.Info($"Opening project {file.FullName}");
            _project = _portal.Projects.Open(file);
            return Describe("Project opened");
        }

        public Project RequireProject()
        {
            CheckPortal();
            if (_portal == null)
                throw new ToolException("Not connected to TIA Portal. Call tia_attach (running TIA) or tia_open_project (path to .ap20) first.");
            if (_project == null)
            {
                _project = _portal.Projects.FirstOrDefault();
                if (_project == null)
                    throw new ToolException("TIA Portal has no project open. Open one in TIA Portal or call tia_open_project.");
            }
            return _project;
        }

        public TiaPortal RequirePortal()
        {
            RequireProject();
            return _portal!;
        }

        public string Status()
        {
            CheckPortal();
            if (_portal == null)
                return "Not connected. Use tia_attach or tia_open_project.";
            return Describe("Connected");
        }

        // ---------------------------------------------------------------- write support

        public void RequireWritable(string toolName)
        {
            if (Options.ReadOnly)
                throw new ToolException($"{toolName} is blocked: the server runs with --read-only.");
        }

        /// <summary>
        /// Makes one backup of the project per session, before the first write. Returns the backup path.
        /// Archive (.zap20) first; if that fails, a copy of the project folder. If both fail, the write is refused.
        /// </summary>
        public string EnsureBackup(out bool createdNow)
        {
            var project = RequireProject();
            var projectFile = project.Path.FullName;
            createdNow = false;
            if (_backupPath != null && string.Equals(_backupForProject, projectFile, StringComparison.OrdinalIgnoreCase))
                return _backupPath;

            var projectDir = project.Path.Directory ?? throw new ToolException("Cannot determine the project folder.");
            var backupRoot = Options.BackupDir
                             ?? Path.Combine(projectDir.Parent?.FullName ?? projectDir.FullName, "tia-mcp-backups");
            Directory.CreateDirectory(backupRoot);
            var stamp = $"{project.Name}_{DateTime.Now:yyyyMMdd_HHmmss}";

            string backup;
            try
            {
                Log.Info($"Archiving project to {backupRoot}\\{stamp}.zap20");
                project.Archive(new DirectoryInfo(backupRoot), stamp + ".zap20", ProjectArchivationMode.Compressed);
                backup = Directory.GetFiles(backupRoot, stamp + "*").FirstOrDefault()
                         ?? throw new IOException("Archive returned but no archive file was found.");
            }
            catch (Exception archiveError)
            {
                Log.Warn("Project archive failed, falling back to a folder copy", archiveError);
                var target = Path.Combine(backupRoot, stamp);
                var failed = CopyDirectory(projectDir.FullName, target);
                if (failed.Count > 0)
                    throw new ToolException("Write refused: could not back up the project. Archive failed ("
                                            + ErrorFormatter.Unwrap(archiveError).Message + ") and the folder copy skipped "
                                            + failed.Count + " file(s), e.g. " + string.Join(", ", failed.Take(3)));
                backup = target;
            }

            _backupPath = backup;
            _backupForProject = projectFile;
            createdNow = true;
            Log.Info($"Backup created: {backup}");
            return backup;
        }

        public string Save()
        {
            var project = RequireProject();
            project.Save();
            return $"Project '{project.Name}' saved ({project.Path.FullName}).";
        }

        // ---------------------------------------------------------------- lifetime

        /// <summary>Forgets the connection (after TIA Portal was closed).</summary>
        public void Reset()
        {
            _project = null;
            _portal = null;
            _ownsPortal = false;
            _attachedProcessId = null;
            _portalDisposed = false;
        }

        public void Shutdown()
        {
            try { ReleasePortal(); }
            catch (Exception ex) { Log.Warn("Error while releasing TIA Portal", ex); }
        }

        private void ReleasePortal()
        {
            if (_portal == null)
                return;
            if (_ownsPortal && _project != null && !_portalDisposed)
            {
                bool modified;
                try { modified = _project.IsModified; } catch { modified = false; }
                if (modified)
                    Log.Warn($"Closing TIA Portal started by this server: unsaved changes in '{_project.Name}' are discarded.");
            }
            try
            {
                if (!_portalDisposed)
                    _portal.Dispose(); // owned: closes the instance; attached: only detaches
            }
            finally
            {
                Reset();
            }
        }

        private void HookDisposed(TiaPortal portal)
        {
            _portalDisposed = false;
            try
            {
                portal.Disposed += (s, e) =>
                {
                    _portalDisposed = true;
                    Log.Warn("TIA Portal connection was disposed (TIA closed?).");
                };
            }
            catch (Exception ex)
            {
                Log.Debug("Could not subscribe to TiaPortal.Disposed: " + ex.Message);
            }
        }

        private void CheckPortal()
        {
            if (_portalDisposed)
                Reset();
        }

        private string Describe(string headline)
        {
            var sb = new StringBuilder();
            sb.AppendLine(headline + ".");
            sb.AppendLine(_ownsPortal ? "Mode: TIA Portal started by this server" : $"Mode: attached to running TIA Portal (process {_attachedProcessId})");
            if (_project != null)
            {
                sb.AppendLine($"Project: {_project.Name}");
                sb.AppendLine($"Path: {_project.Path.FullName}");
                try { sb.AppendLine($"Unsaved changes: {(_project.IsModified ? "yes" : "no")}"); } catch { /* optional */ }
            }
            else
            {
                sb.AppendLine("Project: none open");
            }
            sb.AppendLine($"Write access: {(Options.ReadOnly ? "blocked (--read-only)" : "enabled")}");
            if (_backupPath != null)
                sb.AppendLine($"Backup of this session: {_backupPath}");
            return sb.ToString().TrimEnd();
        }

        private static string DescribeProcesses(IEnumerable<TiaPortalProcess> processes)
        {
            return string.Join("; ", processes.Select(p =>
                $"id {p.Id} ({p.Mode}, {(p.ProjectPath != null ? p.ProjectPath.FullName : "no project")})"));
        }

        /// <summary>Copies a folder, reading files that TIA keeps open with shared access. Returns files that failed.</summary>
        private static List<string> CopyDirectory(string source, string target)
        {
            var failed = new List<string>();
            foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(dir.Replace(source, target));
            Directory.CreateDirectory(target);
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var dest = file.Replace(source, target);
                try
                {
                    using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write);
                    input.CopyTo(output);
                }
                catch (Exception ex)
                {
                    Log.Warn($"Backup copy failed for {file}: {ex.Message}");
                    failed.Add(Path.GetFileName(file));
                }
            }
            return failed;
        }
    }
}
