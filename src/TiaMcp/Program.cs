using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using TiaMcp.Infrastructure;
using TiaMcp.Tools;

namespace TiaMcp
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            // Must run before anything touches Siemens.Engineering.
            OpennessResolver.Register();
            PlcSimResolver.Register();

            // stdout belongs to MCP. Anything else that writes to Console.Out (Openness, libraries) goes to stderr.
            // The MCP stdio transport writes to the raw stdout stream, not to Console.Out.
            var stderr = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true };
            Console.SetError(stderr);
            Console.SetOut(stderr);

            ServerOptions options;
            try
            {
                options = ServerOptions.Parse(args);
            }
            catch (ArgumentException ex)
            {
                stderr.WriteLine(ex.Message);
                stderr.WriteLine(ServerOptions.HelpText);
                return 2;
            }
            if (options.ShowHelp)
            {
                stderr.WriteLine(ServerOptions.HelpText);
                return 0;
            }

            Log.Init(options.LogFile, stderr);
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                Log.Error("Unhandled exception (server is terminating)", e.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                Log.Error("Unobserved task exception", e.Exception);
                e.SetObserved();
            };

            Log.Info($"tia-mcp {typeof(Program).Assembly.GetName().Version} starting. read-only={options.ReadOnly}, " +
                     $"log={Log.FilePath ?? "(stderr only)"}, x64={Environment.Is64BitProcess}");
            Log.Info(OpennessResolver.Diagnostics().Replace(Environment.NewLine, " | "));
            Log.Info(PlcSimResolver.Diagnostics().Replace(Environment.NewLine, " | "));

            try
            {
                RunAsync(options).GetAwaiter().GetResult();
                return 0;
            }
            catch (Exception ex)
            {
                Log.Error("Server stopped with an error", ex);
                return 1;
            }
        }

        private static async Task RunAsync(ServerOptions options)
        {
            Tia.TiaSessionOptions.Apply(options);

            var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
            {
                Args = Array.Empty<string>(),
                ContentRootPath = AppDomain.CurrentDomain.BaseDirectory,
            });
            builder.Logging.ClearProviders(); // the default console logger would write to stdout
            builder.Logging.AddProvider(new LogProvider(LogLevel.Information));
            builder.Logging.SetMinimumLevel(LogLevel.Information);

            builder.Services.AddSingleton(options);
            builder.Services.AddSingleton<OpennessThread>();
            var mcp = builder.Services
                .AddMcpServer(o =>
                {
                    o.ServerInfo = new Implementation { Name = "tia-mcp", Version = "0.1.0" };
                    o.ServerInstructions =
                        "Offline access to a Siemens TIA Portal V20 project through Openness. " +
                        "Start with tia_attach (running TIA Portal) or tia_open_project (.ap20). " +
                        "Read with list_plcs, list_blocks, export_block_scl, list_tag_tables, export_tag_table. " +
                        "Change code with import_scl, then compile, then tia_save_project. " +
                        "Existing blocks with Program_Alarm cannot be replaced by import_scl or import_block_xml: both empty the alarm " +
                        "texts on V20, so the server refuses; tell the user to change such blocks in TIA Portal by hand. " +
                        "Hardware: list_hardware, get_hw_attributes, set_hw_attribute, plug_module, delete_hw_item, create_device; " +
                        "TypeIdentifier = 'OrderNumber:<MLFB>/<firmware>' (search_hw_catalog or build_type_identifier). " +
                        "No download to a real PLC and no online functions. " +
                        "Simulation (S7-PLCSIM Advanced, simulated controllers only): sim_list_instances, sim_power, sim_set_mode, " +
                        "sim_download (compile first; goes only over the PLCSIM interface), sim_list_tags, sim_read_tags, sim_write_tag, " +
                        "sim_run_tests (FB_TestRunner: bRunTests, iPassed, iFailed, bAllPassed, statResults).";
                })
                .WithStdioServerTransport()
                .WithTools<TiaTools>();
#if PLCSIM
            mcp.WithTools<SimTools>();
#endif

            using var host = builder.Build();
            var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
            var openness = host.Services.GetRequiredService<OpennessThread>();
            lifetime.ApplicationStopping.Register(() =>
            {
                Log.Info("Stopping: releasing TIA Portal");
                try
                {
                    openness.Run(() => { Tia.TiaSessionOptions.Shutdown(); return true; })
                        .Wait(TimeSpan.FromSeconds(60));
                }
                catch (Exception ex)
                {
                    Log.Warn("Error while releasing TIA Portal", ex);
                }
            });

            await host.RunAsync().ConfigureAwait(false);
            Log.Info("Stopped.");
        }
    }
}
