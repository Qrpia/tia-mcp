using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Infrastructure;
using TiaMcp.Sim;
using TiaMcp.Tia;

namespace TiaMcp.Tools
{
    /// <summary>
    /// S7-PLCSIM Advanced tools. They reach simulated controllers only: the Runtime API cannot talk to hardware,
    /// and sim_download always uses the PLCSIM (Softbus) PC interface.
    /// --read-only blocks every tool that changes a simulator (write, download, run tests).
    /// </summary>
    [McpServerToolType]
    public sealed class SimTools
    {
        private readonly OpennessThread _openness;
        private readonly ServerOptions _options;

        public SimTools(OpennessThread openness, ServerOptions options)
        {
            _openness = openness;
            _options = options;
        }

        [McpServerTool(Name = "sim_list_instances", ReadOnly = true, Idempotent = true)]
        [Description("List the S7-PLCSIM Advanced instances: name, operating state (Off/Stop/Run), CPU type, IP, interface (PLCSIM/TCPIP), licence.")]
        public Task<CallToolResult> SimListInstances()
            => Sim("sim_list_instances", PlcSimService.ListInstances);

        [McpServerTool(Name = "sim_power", Destructive = false)]
        [Description("Power a PLCSIM Advanced instance on or off. With create=true and cpu_type a missing instance is registered first " +
                     "(new instances start empty: download a program with sim_download).")]
        public Task<CallToolResult> SimPower(
            [Description("Instance name as shown by sim_list_instances.")] string instance,
            [Description("true = power on, false = power off.")] bool on = true,
            [Description("Register the instance when it does not exist. Default false.")] bool create = false,
            [Description("CPU family of the instance; it must match the PLC in the project or TIA rejects the download as incompatible: " +
                         "ET200SP_Unspecified (ET 200SP CPU, e.g. 1512SP), CPU1500_Unspecified (S7-1500), CPU1500_SW_OC_Unspecified " +
                         "(software / Open Controller), ET200PRO_Unspecified, or an exact ECPUType. Required with create=true; " +
                         "for an existing instance it changes the type (only while powered off).")] string? cpu_type = null)
            => Sim("sim_power", () => PlcSimService.Power(instance, on, create, cpu_type));

        [McpServerTool(Name = "sim_set_mode", Destructive = false)]
        [Description("Switch a powered-on PLCSIM Advanced instance to RUN or STOP.")]
        public Task<CallToolResult> SimSetMode(
            [Description("Instance name.")] string instance,
            [Description("'run' or 'stop'.")] string mode)
            => Sim("sim_set_mode", () => PlcSimService.SetMode(instance, mode));

        [McpServerTool(Name = "sim_memory_reset", Destructive = true)]
        [Description("Memory reset (MRES) of a PLCSIM Advanced instance: retentive data and DB actual values go back to their start values. " +
                     "Blocked with --read-only.")]
        public Task<CallToolResult> SimMemoryReset([Description("Instance name.")] string instance)
            => Sim("sim_memory_reset", () => PlcSimService.MemoryReset(instance), writes: true);

        [McpServerTool(Name = "sim_list_tags", ReadOnly = true, Idempotent = true)]
        [Description("List the tags the simulator exposes (PLC tags, I/Q/M, DB members), optionally filtered by a text, " +
                     "to find the exact names for sim_read_tags / sim_write_tag.")]
        public Task<CallToolResult> SimListTags(
            [Description("Instance name.")] string instance,
            [Description("Only names containing this text, e.g. 'DB_Test' or 'statResults'.")] string? filter = null,
            [Description("Maximum names to return. Default 200.")] int max = 200)
            => Sim("sim_list_tags", () => PlcSimService.ListTags(instance, filter, Math.Max(1, Math.Min(max, 5000))));

        [McpServerTool(Name = "sim_read_tags", ReadOnly = true, Idempotent = true)]
        [Description("Read current values from a running simulator. Names like \"DB_Test\".rValue, DB_Test.rValue or a PLC tag name. " +
                     "A structure, array or whole DB returns all its elements (up to 500 values).")]
        public Task<CallToolResult> SimReadTags(
            [Description("Instance name.")] string instance,
            [Description("Tag names to read.")] string[] tags)
            => Sim("sim_read_tags", () => PlcSimService.ReadTags(instance, tags));

        [McpServerTool(Name = "sim_write_tag", Destructive = false)]
        [Description("Write one elementary value (BOOL, INT, DINT, REAL, WORD as 16#.., CHAR, ...) in the simulator. " +
                     "Blocked with --read-only.")]
        public Task<CallToolResult> SimWriteTag(
            [Description("Instance name.")] string instance,
            [Description("Tag name, e.g. \"DB_Test\".bStart.")] string tag,
            [Description("Value as text: TRUE/FALSE, 42, 3.14, 16#00FF.")] string value)
            => Sim("sim_write_tag", () => PlcSimService.WriteTag(instance, tag, value), writes: true);

        [McpServerTool(Name = "sim_download", Destructive = true)]
        [Description("Download a PLC of the open TIA project to a PLCSIM Advanced instance (Openness DownloadProvider over the " +
                     "PLCSIM/Softbus interface ONLY; it cannot reach a real PLC). Compile first. Answers the download dialogs for a " +
                     "simulator (stop, reinitialize DBs, overwrite system data, start afterwards) and lists every answer. " +
                     "Refuses when another powered-on instance has the PLC's IP address, or when the instance CPU family (cpu_type) does not match the PLC. " +
                     "Blocked with --read-only.")]
        public async Task<CallToolResult> SimDownload(
            [Description("Target PLCSIM Advanced instance (must be powered on, PLCSIM mode).")] string instance,
            [Description("PLC name in the project. May be omitted when the project has one PLC.")] string? plc = null,
            [Description("Also load the hardware configuration. Default true (needed for the first download into an instance).")] bool hardware = true,
            [Description("Set the CPU to RUN after the download. Default true.")] bool start = true)
        {
            const string tool = "sim_download";
            if (_options.ReadOnly)
                return Result($"{tool} is blocked: the server runs with --read-only.", true);
            if (OpennessResolver.SelectedDirectory == null)
                return Result("TIA Portal V20 Openness is not available on this computer." + Environment.NewLine + OpennessResolver.Diagnostics(), true);
            Log.Info($"tool {tool}: start");
            try
            {
                string? family = null, cpuText = null;
                var ips = await _openness.Run(() =>
                {
                    var entry = PlcLocator.Resolve(TiaSession.Current.RequireProject(), plc);
                    family = DownloadService.SimCpuFamily(entry, out var described);
                    cpuText = described;
                    return DownloadService.ProjectIps(entry);
                }).ConfigureAwait(false);
                var targetText = await Task.Run(() => PlcSimService.Locked(() =>
                    PlcSimService.PrepareDownload(instance, ips, family, cpuText))).ConfigureAwait(false);
                var report = await _openness.Run(() =>
                    DownloadService.Download(PlcLocator.Resolve(TiaSession.Current.RequireProject(), plc), hardware, start)).ConfigureAwait(false);
                var after = await Task.Run(() => PlcSimService.Locked(() =>
                {
                    var i = PlcSimService.RequireOn(instance);
                    return $"Instance '{instance}' now: {i.OperatingState}, IP {string.Join(", ", PlcSimService.SafeIps(i))}.";
                })).ConfigureAwait(false);
                Log.Info($"tool {tool}: ok");
                var isError = report.IndexOf(": Error (", StringComparison.Ordinal) >= 0;
                return Result($"Project PLC IP: {(ips.Count == 0 ? "(none)" : string.Join(", ", ips))}; {targetText}" + Environment.NewLine +
                              report + Environment.NewLine + after, isError);
            }
            catch (Exception ex)
            {
                return Fail(tool, ex);
            }
        }

        [McpServerTool(Name = "sim_run_tests", Destructive = false)]
        [Description("Run the PLC unit tests of FB_TestRunner in a simulator: the instance must be in RUN with the test program downloaded. " +
                     "Gives <test DB>.bRunTests a rising edge, waits for bFinished (or, without it, for bRunTests to reset / the counters to " +
                     "settle), then returns iPassed, iFailed, bAllPassed, sInfo and one line per case of statResults " +
                     "(iStatus, iFailStep, sMsg). Blocked with --read-only.")]
        public Task<CallToolResult> SimRunTests(
            [Description("Instance name.")] string instance,
            [Description("Instance DB of FB_TestRunner (e.g. 'DB_TestRunner' or 'FB_TestRunner_DB'). Default: the only DB with a bRunTests member.")] string? runner = null,
            [Description("Seconds to wait for the tests to finish. Default 30.")] int timeout_s = 30)
            => Sim("sim_run_tests", () => TestRunner.Run(instance, runner, TimeSpan.FromSeconds(Math.Max(1, Math.Min(timeout_s, 600)))), writes: true);

        // ---------------------------------------------------------------- plumbing

        private async Task<CallToolResult> Sim(string tool, Func<string> body, bool writes = false)
        {
            if (writes && _options.ReadOnly)
                return Result($"{tool} is blocked: the server runs with --read-only.", true);
            if (PlcSimResolver.SelectedDirectory == null)
                return Result("S7-PLCSIM Advanced is not available on this computer." + Environment.NewLine + PlcSimResolver.Diagnostics(), true);
            var started = DateTime.UtcNow;
            Log.Info($"tool {tool}: start");
            try
            {
                var text = await Task.Run(() => PlcSimService.Locked(body)).ConfigureAwait(false);
                Log.Info($"tool {tool}: ok ({(DateTime.UtcNow - started).TotalSeconds:0.0}s)");
                return Result(text, false);
            }
            catch (Exception ex)
            {
                return Fail(tool, ex);
            }
        }

        private static CallToolResult Fail(string tool, Exception ex)
        {
            var inner = ErrorFormatter.Unwrap(ex);
            string message;
            if (inner.GetType().Namespace == "Siemens.Simatic.Simulation.Runtime")
            {
                message = $"PLCSIM Advanced error: {inner.Message}";
                if (inner.Message.IndexOf("IsEmpty", StringComparison.Ordinal) >= 0)
                    message += " - the instance has no program. Download one with sim_download.";
                else if (inner.Message.IndexOf("License", StringComparison.OrdinalIgnoreCase) >= 0)
                    message += " - check the PLCSIM Advanced licence in the Automation License Manager.";
                else if (inner.Message.IndexOf("NotAllowedDuringDownload", StringComparison.Ordinal) >= 0)
                    message += " - a download is running; try again when it is finished.";
            }
            else
                message = ErrorFormatter.Format(ex, out _);
            if (inner is ToolException)
                Log.Warn($"tool {tool}: {message}");
            else
                Log.Error($"tool {tool} failed", ex);
            return Result(message, true);
        }

        private static CallToolResult Result(string text, bool isError) => new CallToolResult
        {
            IsError = isError,
            Content = new List<ContentBlock> { new TextContentBlock { Text = text } },
        };
    }
}
