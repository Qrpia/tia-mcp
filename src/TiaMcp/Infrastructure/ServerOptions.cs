using System;
using System.IO;

namespace TiaMcp.Infrastructure
{
    /// <summary>Command line options of the server.</summary>
    public sealed class ServerOptions
    {
        /// <summary>--read-only: blocks every tool that changes the project (import_scl, hardware edits, tia_save_project).</summary>
        public bool ReadOnly { get; private set; }

        /// <summary>--log-file &lt;path&gt;: log file. Default: %LOCALAPPDATA%\tia-mcp\logs\tia-mcp-yyyyMMdd.log</summary>
        public string LogFile { get; private set; } = DefaultLogFile();

        /// <summary>--backup-dir &lt;path&gt;: where project backups go. Default: &lt;folder next to the project&gt;\tia-mcp-backups</summary>
        public string? BackupDir { get; private set; }

        public static ServerOptions Parse(string[] args)
        {
            var options = new ServerOptions();
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                switch (arg.ToLowerInvariant())
                {
                    case "--read-only":
                    case "--readonly":
                        options.ReadOnly = true;
                        break;
                    case "--log-file":
                        options.LogFile = RequireValue(args, ref i, arg);
                        break;
                    case "--backup-dir":
                        options.BackupDir = RequireValue(args, ref i, arg);
                        break;
                    case "--help":
                    case "-h":
                    case "/?":
                        options.ShowHelp = true;
                        break;
                    default:
                        throw new ArgumentException($"Unknown argument: {arg}. Use --help.");
                }
            }
            return options;
        }

        public bool ShowHelp { get; private set; }

        public const string HelpText =
            "TiaMcp - MCP server (stdio) for Siemens TIA Portal V20 Openness\n" +
            "\n" +
            "Usage: TiaMcp.exe [--read-only] [--log-file <path>] [--backup-dir <dir>]\n" +
            "\n" +
            "  --read-only         block import_scl, hardware edits, tia_save_project and simulator changes\n" +
            "                      (sim_download, sim_write_tag, sim_memory_reset, sim_run_tests)\n" +
            "  --log-file <path>   log file (default %LOCALAPPDATA%\\tia-mcp\\logs\\tia-mcp-<date>.log)\n" +
            "  --backup-dir <dir>  folder for project backups (default: tia-mcp-backups next to the project folder)\n" +
            "\n" +
            "stdout carries only the MCP protocol. Logs go to stderr and to the log file.\n";

        private static string RequireValue(string[] args, ref int i, string name)
        {
            if (i + 1 >= args.Length)
                throw new ArgumentException($"Missing value for {name}.");
            i++;
            return args[i];
        }

        private static string DefaultLogFile()
        {
            var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(baseDir))
                baseDir = Path.GetTempPath();
            return Path.Combine(baseDir, "tia-mcp", "logs", $"tia-mcp-{DateTime.Now:yyyyMMdd}.log");
        }
    }
}
