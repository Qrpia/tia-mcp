using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Infrastructure;
using TiaMcp.Tia;

namespace TiaMcp.Tools
{
    /// <summary>
    /// MCP tools. Every body runs on the Openness thread; every exception becomes a readable tool error,
    /// so a failing Openness call never takes the server down.
    /// Methods here must not touch Siemens types outside the lambdas passed to Run.
    /// </summary>
    [McpServerToolType]
    public sealed class TiaTools
    {
        private readonly OpennessThread _openness;

        public TiaTools(OpennessThread openness)
        {
            _openness = openness;
        }

        // ---------------------------------------------------------------- connection

        [McpServerTool(Name = "tia_attach", ReadOnly = true, Idempotent = true)]
        [Description("Attach to a running TIA Portal V20 (TiaPortal.GetProcesses -> Attach) and return the open project. " +
                     "On the very first attach TIA Portal shows an access prompt that the user must confirm.")]
        public Task<CallToolResult> TiaAttach(
            [Description("Optional TIA Portal process id when more than one TIA Portal with a project is running.")] int? process_id = null)
            => Run("tia_attach", () => TiaSession.Current.Attach(process_id));

        [McpServerTool(Name = "tia_open_project", ReadOnly = true)]
        [Description("Open a TIA Portal V20 project (*.ap20). Uses the attached TIA Portal if there is one without a project; " +
                     "otherwise starts TIA Portal in the background (takes about a minute).")]
        public Task<CallToolResult> TiaOpenProject(
            [Description("Full path to the .ap20 file.")] string path,
            [Description("Start TIA Portal with its window visible (only when no TIA Portal is connected). Default false.")] bool with_ui = false)
            => Run("tia_open_project", () => TiaSession.Current.OpenProject(path, with_ui));

        [McpServerTool(Name = "tia_status", ReadOnly = true, Idempotent = true)]
        [Description("Show the connection state: attached or started TIA Portal, open project, write mode and the backup of this session.")]
        public Task<CallToolResult> TiaStatus()
        {
            if (OpennessResolver.SelectedDirectory == null)
                return Task.FromResult(Result("Not connected." + Environment.NewLine + OpennessResolver.Diagnostics(), isError: false));
            return Run("tia_status", () => TiaSession.Current.Status() + Environment.NewLine + OpennessResolver.Diagnostics());
        }

        [McpServerTool(Name = "tia_save_project", Destructive = false)]
        [Description("Save the open project (Project.Save). Blocked with --read-only.")]
        public Task<CallToolResult> TiaSaveProject()
            => Run("tia_save_project", () =>
            {
                var session = TiaSession.Current;
                session.RequireWritable("tia_save_project");
                var backup = session.EnsureBackup(out var created);
                return session.Save() + Environment.NewLine + BackupLine(backup, created);
            });

        // ---------------------------------------------------------------- read

        [McpServerTool(Name = "list_plcs", ReadOnly = true, Idempotent = true)]
        [Description("List the PLCs of the open project (PlcSoftware found through SoftwareContainer).")]
        public Task<CallToolResult> ListPlcs()
            => Run("list_plcs", () =>
            {
                var project = TiaSession.Current.RequireProject();
                var plcs = PlcLocator.FindAll(project);
                if (plcs.Count == 0)
                    return $"Project '{project.Name}' contains no PLC.";
                var sb = new StringBuilder();
                sb.AppendLine($"PLCs in project '{project.Name}':");
                foreach (var p in plcs)
                    sb.AppendLine($"  {p.Name}  (device: {p.DevicePath}, CPU: {p.DeviceItemName})");
                return sb.ToString().TrimEnd();
            });

        [McpServerTool(Name = "list_blocks", ReadOnly = true, Idempotent = true)]
        [Description("Tree of the program blocks of a PLC with their folders: name, type (OB/FB/FC/DB), number, language.")]
        public Task<CallToolResult> ListBlocks(
            [Description("PLC name (or device name). May be omitted when the project has one PLC.")] string? plc = null)
            => Run("list_blocks", () => BlockService.ListBlocks(ResolvePlc(plc)));

        [McpServerTool(Name = "export_block_scl", ReadOnly = true, Idempotent = true)]
        [Description("Generate the text source of a block (PlcExternalSourceSystemGroup.GenerateSource) and return it. " +
                     "Works for SCL, STL and data blocks; not for LAD/FBD/GRAPH.")]
        public Task<CallToolResult> ExportBlockScl(
            [Description("Block name, folder path like 'Motors/FB_Motor', or type+number like 'FB10'.")] string block,
            [Description("PLC name. May be omitted when the project has one PLC.")] string? plc = null,
            [Description("Also include the blocks/types this block depends on. Default false.")] bool with_dependencies = false)
            => Run("export_block_scl", () =>
            {
                var entry = ResolvePlc(plc);
                var b = BlockService.FindBlock(entry, block);
                return BlockService.ExportSource(entry, b, with_dependencies);
            });

        [McpServerTool(Name = "export_block_xml", ReadOnly = true, Idempotent = true)]
        [Description("Export a block as SimaticML XML (PlcBlock.Export). The XML contains everything TIA stores for the block, " +
                     "unlike an SCL source, and import_block_xml accepts it back. NOTE: on TIA V20 it does NOT contain Program_Alarm texts. " +
                     "Block XML can be large: pass path to write it to a file.")]
        public Task<CallToolResult> ExportBlockXml(
            [Description("Block name, folder path like 'Motors/FB_Motor', or type+number like 'FB10'.")] string block,
            [Description("PLC name. May be omitted when the project has one PLC.")] string? plc = null,
            [Description("Optional file path. When given, the XML is written there and only a short summary is returned.")] string? path = null)
            => Run("export_block_xml", () =>
            {
                var entry = ResolvePlc(plc);
                var xml = BlockService.ExportXml(BlockService.FindBlock(entry, block));
                if (string.IsNullOrWhiteSpace(path))
                    return xml;
                var full = System.IO.Path.GetFullPath(path!.Trim().Trim('"'));
                var dir = System.IO.Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir))
                    System.IO.Directory.CreateDirectory(dir);
                System.IO.File.WriteAllText(full, xml, new UTF8Encoding(true));
                var info = SimaticMl.Parse(xml, out _);
                return $"Exported {info.Summary} to {full} ({xml.Length:N0} characters).";
            });

        [McpServerTool(Name = "import_block_xml", Destructive = true)]
        [Description("Import one block from SimaticML XML (PlcBlockComposition.Import). Creates new blocks, or replaces an existing " +
                     "one with overwrite=true. " + AlarmProtectionText + " Backup before the first write; blocked with --read-only.")]
        public Task<CallToolResult> ImportBlockXml(
            [Description("Complete SimaticML document with exactly one block (as returned by export_block_xml). Alternatively use xml_path.")] string? xml_text = null,
            [Description("PLC name. May be omitted when the project has one PLC.")] string? plc = null,
            [Description("Block folder path, e.g. 'Motors'. Default: the folder of the existing block, or the root folder for a new block.")] string? group = null,
            [Description("Replace an existing block with the same name (ImportOptions.Override). Default false.")] bool overwrite = false,
            [Description("Path of an XML file to import instead of xml_text (e.g. one written by export_block_xml with path).")] string? xml_path = null,
            [Description("Continue when the replaced block could not be checked for Program_Alarm (e.g. it uses LAD/FBD FBs). " +
                         "Default false; set true only when the user says so.")] bool allow_unverified = false,
            [Description(AcceptResetText)] bool accept_alarm_settings_reset = false)
        {
            string? xml = null;
            var alarmsInvolved = false;
            return Write("import_block_xml", () =>
            {
                var entry = ResolvePlc(plc);
                return WithAlarmTexts(entry, alarmsInvolved, () => BlockService.ImportXml(entry, xml!, group, overwrite));
            }, validate: () =>
            {
                // Everything here runs before the backup: a refused import must not touch the project.
                if (!string.IsNullOrWhiteSpace(xml_path))
                {
                    var full = System.IO.Path.GetFullPath(xml_path!.Trim().Trim('"'));
                    if (!System.IO.File.Exists(full))
                        throw new ToolException($"xml_path not found: {full}");
                    xml = System.IO.File.ReadAllText(full);
                }
                else
                {
                    xml = xml_text ?? "";
                }
                var info = SimaticMl.Parse(xml, out _);
                var entry = ResolvePlc(plc);
                var existing = BlockService.TryFindByName(entry, info.Name);
                if (existing == null)
                    return; // new block: no alarm text can be lost
                if (!overwrite)
                    return; // ImportXml refuses with its own message

                var verdict = AlarmGuard.CheckBlocks(entry, new[] { info.Name });
                if (info.ProgramAlarmMembers.Count > 0)
                {
                    var label = $"{info.Name} (the XML declares Program_Alarm: {string.Join(", ", info.ProgramAlarmMembers)})";
                    verdict.Direct.Add(label);
                    verdict.Confirmed.Add(label);
                }
                alarmsInvolved = CheckAlarmVerdict(verdict, allow_unverified, accept_alarm_settings_reset);
            });
        }

        private const string AlarmProtectionText =
            "PROGRAM_ALARM PROTECTION (tested on TIA V20): SCL sources and block XML carry no Program_Alarm texts, class or priority, " +
            "so replacing a block resets them. (1) A block that DECLARES Program_Alarm itself is REFUSED: the alarm class and priority set " +
            "in it cannot be kept by any V20 API. Recommended pattern: keep each Program_Alarm in a small alarm FB that is never replaced " +
            "(class/priority set there) and call it as multi-instance from the logic FBs. Override only with accept_alarm_settings_reset=true " +
            "when the user agrees. (2) A block that uses Program_Alarm only through multi-instance FBs, or an instance DB, is allowed: all " +
            "alarm texts (type and instance, every language) and instance alarm classes are read before the import, the PLC is compiled " +
            "after it, and every changed text is written back and reported (restored / LOST).";

        private const string AcceptResetText =
            "Replace a block that declares Program_Alarm itself although its alarm class and priority will be reset to the defaults " +
            "(texts are still restored). Default false; set true only when the user agrees to set class/priority again in TIA Portal.";

        /// <summary>Applies the Program_Alarm rules; returns true when alarm texts must be snapshot and restored.</summary>
        private static bool CheckAlarmVerdict(AlarmGuard.Verdict verdict, bool allowUnverified, bool acceptReset)
        {
            if (verdict.Direct.Count > 0 && !acceptReset)
                throw new ToolException(
                    "Import REFUSED: these blocks declare Program_Alarm themselves: " + string.Join("; ", verdict.Direct.Distinct()) + ". " +
                    "Replacing them resets the alarm class and priority set in the block, and TIA Portal V20 Openness has no way to read " +
                    "or restore them (texts could be restored). Nothing was changed. Options: change the block in TIA Portal by hand; or " +
                    "move each Program_Alarm into a small alarm FB that is never replaced and call it as multi-instance (then this block " +
                    "can be edited here); or, only if the user agrees to set class/priority again, call with accept_alarm_settings_reset=true.");
            if (verdict.Unverified.Count > 0 && !allowUnverified)
                throw new ToolException(
                    "Import REFUSED: could not verify that these blocks are free of Program_Alarm (no text source available): " +
                    string.Join("; ", verdict.Unverified) + ". Nothing was changed. Ask the user; if they confirm there are no " +
                    "Program_Alarm blocks involved, call again with allow_unverified=true.");
            return verdict.Confirmed.Count > 0 || verdict.Unverified.Count > 0;
        }

        /// <summary>
        /// Runs an import. When alarms are involved: snapshot of all alarm texts before, compile of the PLC after
        /// (TIA does not export texts of inconsistent blocks), restore of changed texts and a report.
        /// </summary>
        private static string WithAlarmTexts(PlcEntry entry, bool alarmsInvolved, Func<string> import)
        {
            if (!alarmsInvolved)
                return import();
            var project = TiaSession.Current.RequireProject();
            var before = AlarmTexts.Take(project, entry);
            var text = import();
            var sb = new StringBuilder(text.TrimEnd());
            sb.AppendLine();
            try
            {
                var compile = entry.Software.GetService<Siemens.Engineering.Compiler.ICompilable>()?.Compile();
                if (compile != null)
                    sb.AppendLine($"PLC {entry.Name} compiled for the alarm text check: {compile.State} (errors: {compile.ErrorCount}, " +
                                  $"warnings: {compile.WarningCount}). Run compile for the details.");
                sb.AppendLine(AlarmTexts.RestoreAndReport(project, entry, before));
            }
            catch (Exception ex) when (!(ErrorFormatter.Unwrap(ex).GetType().Name == "EngineeringObjectDisposedException"))
            {
                sb.AppendLine("!!! Alarm text check/restore FAILED: " + ErrorFormatter.Unwrap(ex).Message +
                              ". Do not assume the alarm texts were kept; check them in TIA Portal.");
            }
            return sb.ToString().TrimEnd();
        }

        [McpServerTool(Name = "list_tag_tables", ReadOnly = true, Idempotent = true)]
        [Description("List the PLC tag tables of a PLC with the number of tags and constants.")]
        public Task<CallToolResult> ListTagTables(
            [Description("PLC name. May be omitted when the project has one PLC.")] string? plc = null)
            => Run("list_tag_tables", () => TagService.ListTagTables(ResolvePlc(plc)));

        [McpServerTool(Name = "export_tag_table", ReadOnly = true, Idempotent = true)]
        [Description("Return a tag table as a readable table: name, data type, address, comment (plus user constants).")]
        public Task<CallToolResult> ExportTagTable(
            [Description("Tag table name or folder path, e.g. 'Default tag table'.")] string table,
            [Description("PLC name. May be omitted when the project has one PLC.")] string? plc = null)
            => Run("export_tag_table", () => TagService.ExportTagTable(ResolvePlc(plc), table));

        // ---------------------------------------------------------------- write / compile

        [McpServerTool(Name = "import_scl", Destructive = true)]
        [Description("Import SCL source text into a PLC: creates an external source from it and generates the blocks " +
                     "(existing blocks with the same name are replaced). Returns the generated blocks or the errors. " +
                     "Before the first write of the session the project is backed up and the backup path is returned. " +
                     "Changes are not saved automatically: call tia_save_project (or save in TIA Portal). Blocked with --read-only. " +
                     AlarmProtectionText)]
        public Task<CallToolResult> ImportScl(
            [Description("Complete SCL source text (FUNCTION_BLOCK/FUNCTION/ORGANIZATION_BLOCK/DATA_BLOCK/TYPE ... END_...).")] string scl_text,
            [Description("PLC name. May be omitted when the project has one PLC.")] string? plc = null,
            [Description("Continue when some replaced blocks could not be checked for Program_Alarm (e.g. they call LAD/FBD FBs). " +
                         "Default false; set true only when the user says so.")] bool allow_unverified = false,
            [Description(AcceptResetText)] bool accept_alarm_settings_reset = false)
            => Run("import_scl", () =>
            {
                var session = TiaSession.Current;
                session.RequireWritable("import_scl");
                var entry = ResolvePlc(plc);

                var alarmsInvolved = CheckAlarmVerdict(AlarmGuard.Check(entry, scl_text), allow_unverified, accept_alarm_settings_reset);

                var backup = session.EnsureBackup(out var created);
                BlockService.ImportResult? result = null;
                var report = WithAlarmTexts(entry, alarmsInvolved, () =>
                {
                    result = BlockService.ImportScl(entry, scl_text);
                    if (!result.Success)
                        throw new ToolException(BackupLine(backup, created) + Environment.NewLine +
                                                "Import FAILED. TIA Portal reported:" + Environment.NewLine + result.Message);
                    var lines = new StringBuilder();
                    lines.AppendLine($"Import OK into PLC {entry.Name}.");
                    if (result.Blocks.Count > 0)
                        lines.AppendLine("Generated/updated blocks: " + string.Join(", ", result.Blocks));
                    return lines.ToString();
                });

                var sb = new StringBuilder();
                sb.AppendLine(BackupLine(backup, created));
                sb.AppendLine(report);
                sb.AppendLine("Next: run compile to check the program, then tia_save_project to keep the change.");
                return sb.ToString().TrimEnd();
            }, writes: true);

        [McpServerTool(Name = "compile", ReadOnly = false, Idempotent = true)]
        [Description("Compile the software of a PLC (ICompilable) offline and return errors and warnings with their location.")]
        public Task<CallToolResult> Compile(
            [Description("PLC name. May be omitted when the project has one PLC.")] string? plc = null,
            [Description("Also list informational messages. Default false.")] bool include_info = false)
            => Run("compile", () => CompileService.Compile(ResolvePlc(plc), include_info));

        // ---------------------------------------------------------------- hardware

        [McpServerTool(Name = "list_hardware", ReadOnly = true, Idempotent = true)]
        [Description("Hardware configuration tree: devices, racks, CPU, modules and interfaces with position, order number, firmware, " +
                     "I/O addresses and network nodes (IP, subnet mask, PROFINET name). Each line ends with the item path used by the other hardware tools.")]
        public Task<CallToolResult> ListHardware(
            [Description("Optional device name to show only one device.")] string? device = null)
            => Run("list_hardware", () => HardwareService.ListHardware(TiaSession.Current.RequireProject(), device));

        [McpServerTool(Name = "get_hw_attributes", ReadOnly = true, Idempotent = true)]
        [Description("All Openness attributes (name, access, value) of a device, device item, network node or I/O address range. " +
                     "Use it to find the exact attribute name before set_hw_attribute.")]
        public Task<CallToolResult> GetHwAttributes(
            [Description("Path from list_hardware, e.g. 'PLC_1' (device) or 'PLC_1/PLC_1/PROFINET interface_1'.")] string path,
            [Description("item (default), node (network node of an interface) or address (I/O address range of a module).")] string target = "item",
            [Description("Index of the node or address range (the #n in list_hardware). Default 0.")] int index = 0)
            => Run("get_hw_attributes", () => HardwareService.GetAttributes(TiaSession.Current.RequireProject(), path, target, index));

        [McpServerTool(Name = "search_hw_catalog", ReadOnly = true, Idempotent = true)]
        [Description("Search the TIA Portal V20 hardware catalog (TiaPortal.HardwareCatalog.Find) by order number or text. " +
                     "Returns TypeIdentifier values for create_device and plug_module.")]
        public Task<CallToolResult> SearchHwCatalog(
            [Description("Order number (e.g. '6ES7 131-6BH01') or part of the name.")] string filter,
            [Description("Maximum number of results. Default 30.")] int max_results = 30)
            => Run("search_hw_catalog", () => HardwareService.SearchCatalog(TiaSession.Current.RequirePortal(), filter, Math.Max(1, max_results)));

        [McpServerTool(Name = "build_type_identifier", ReadOnly = true, Idempotent = true)]
        [Description("Build a hardware TypeIdentifier for create_device/plug_module from an order number (MLFB) and firmware: " +
                     "'6ES7512-1DK01-0AB0' + 'V2.9' -> 'OrderNumber:6ES7 512-1DK01-0AB0/V2.9'. Only the format is checked; " +
                     "TIA checks that the MLFB/firmware exists when the device or module is created. To look up MLFB/firmware use search_hw_catalog.")]
        public Task<CallToolResult> BuildTypeIdentifier(
            [Description("Order number (MLFB), with or without spaces, e.g. '6ES7512-1DK01-0AB0'.")] string order_number,
            [Description("Firmware version, e.g. 'V2.9'. Empty for items without firmware.")] string? firmware = null)
        {
            // Pure string work: no TIA connection and no Openness thread needed.
            try { return Task.FromResult(Result(TypeIdentifier.Build(order_number, firmware), isError: false)); }
            catch (ToolException ex) { return Task.FromResult(Result(ex.Message, isError: true)); }
        }

        [McpServerTool(Name = "set_hw_attribute", Destructive = true)]
        [Description("Change one hardware attribute. Examples: IP -> target=node, attribute 'Address'; subnet mask -> 'SubnetMask'; " +
                     "PROFINET name -> 'PnDeviceName' (often needs 'PnDeviceNameAutoGeneration'=false first); I/O start address -> " +
                     "target=address, attribute 'StartAddress'; module parameters -> target=item, names from get_hw_attributes. " +
                     "The value is converted to the attribute's type (bool, number, enum name, text). Backup before the first write; blocked with --read-only.")]
        public Task<CallToolResult> SetHwAttribute(
            [Description("Path from list_hardware.")] string path,
            [Description("Attribute name exactly as get_hw_attributes shows it.")] string attribute,
            [Description("New value as text.")] string value,
            [Description("item (default), node or address.")] string target = "item",
            [Description("Index of the node or address range. Default 0.")] int index = 0)
            => Write("set_hw_attribute", () => HardwareService.SetAttribute(TiaSession.Current.RequireProject(), path, target, index, attribute, value));

        [McpServerTool(Name = "plug_module", Destructive = true)]
        [Description("Plug a new module from the catalog into a rack/station slot (HardwareObject.PlugNew). " +
                     "type_identifier is 'OrderNumber:<MLFB>/<firmware>' (see build_type_identifier); free positions come from list_hardware. Backup before the first write; blocked with --read-only.")]
        public Task<CallToolResult> PlugModule(
            [Description("Path of the parent (usually the rack, e.g. 'IO_Station/Rack_0').")] string parent_path,
            [Description("TypeIdentifier, e.g. 'OrderNumber:6ES7 131-6BH01-0BA0/V2.0'.")] string type_identifier,
            [Description("Name of the new module.")] string name,
            [Description("Slot position number.")] int position)
            => Write("plug_module", () => HardwareService.PlugModule(TiaSession.Current.RequireProject(), parent_path, type_identifier, name, position));

        [McpServerTool(Name = "delete_hw_item", Destructive = true)]
        [Description("Delete a module (device item) or a whole device. Deleting a device also deletes its PLC program. " +
                     "confirm_name must repeat the exact name of the object. Backup before the first write; blocked with --read-only.")]
        public Task<CallToolResult> DeleteHwItem(
            [Description("Path from list_hardware. A path with only the device name deletes the whole device.")] string path,
            [Description("Exact name of the object being deleted (last part of the path), as a safety check.")] string confirm_name)
            => Write("delete_hw_item", () => HardwareService.DeleteItem(TiaSession.Current.RequireProject(), path, confirm_name));

        [McpServerTool(Name = "create_device", Destructive = true)]
        [Description("Create a new device from the catalog (Devices.CreateWithItem), e.g. a CPU or an ET 200SP interface module. " +
                     "Backup before the first write; blocked with --read-only.")]
        public Task<CallToolResult> CreateDevice(
            [Description("TypeIdentifier 'OrderNumber:<MLFB>/<firmware>', e.g. 'OrderNumber:6ES7 512-1DK01-0AB0/V2.9' (see build_type_identifier).")] string type_identifier,
            [Description("Name of the main item (e.g. 'PLC_2' or 'IM155-6').")] string name,
            [Description("Name of the device/station (e.g. 'PLC_2' or 'IO_Station_1').")] string device_name)
            => Write("create_device", () => HardwareService.CreateDevice(TiaSession.Current.RequireProject(), type_identifier, name, device_name));

        /// <summary>A write tool: read-only check and project backup before the change; backup path is reported.</summary>
        private Task<CallToolResult> Write(string tool, Func<string> change, Action? validate = null) => Run(tool, () =>
        {
            var session = TiaSession.Current;
            session.RequireWritable(tool);
            validate?.Invoke(); // cheap checks first: a rejected input must not cost a backup
            var backup = session.EnsureBackup(out var created);
            var text = change();
            return text + Environment.NewLine + BackupLine(backup, created) + Environment.NewLine +
                   "Not saved yet: call tia_save_project to keep the change.";
        }, writes: true);

        // ---------------------------------------------------------------- plumbing

        private static PlcEntry ResolvePlc(string? plc) =>
            PlcLocator.Resolve(TiaSession.Current.RequireProject(), plc);

        private static string BackupLine(string backup, bool created) =>
            created ? $"Backup created before the first write: {backup}" : $"Backup of this session: {backup}";

        private async Task<CallToolResult> Run(string tool, Func<string> body, bool writes = false)
        {
            var started = DateTime.UtcNow;
            Log.Info($"tool {tool}: start");
            if (OpennessResolver.SelectedDirectory == null)
            {
                // Fail before any Siemens type is touched.
                var diagnostics = OpennessResolver.Diagnostics();
                Log.Warn($"tool {tool}: Openness not available");
                return Result("TIA Portal V20 Openness is not available on this computer." + Environment.NewLine + diagnostics, isError: true);
            }
            try
            {
                var text = await _openness.Run(body).ConfigureAwait(false);
                Log.Info($"tool {tool}: ok ({(DateTime.UtcNow - started).TotalSeconds:0.0}s)");
                return Result(text, isError: false);
            }
            catch (Exception ex)
            {
                var message = ErrorFormatter.Format(ex, out var sessionLost);
                if (sessionLost)
                {
                    try { await _openness.Run(() => { TiaSession.Current.Reset(); return true; }).ConfigureAwait(false); }
                    catch { /* best effort */ }
                }
                if (ErrorFormatter.Unwrap(ex) is ToolException)
                    Log.Warn($"tool {tool}: {message}");
                else
                    Log.Error($"tool {tool} failed", ex);
                return Result(message, isError: true);
            }
        }

        private static CallToolResult Result(string text, bool isError) => new CallToolResult
        {
            IsError = isError,
            Content = new List<ContentBlock> { new TextContentBlock { Text = text } },
        };
    }
}
