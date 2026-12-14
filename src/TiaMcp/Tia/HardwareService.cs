using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using TiaMcp.Infrastructure;

namespace TiaMcp.Tia
{
    /// <summary>
    /// Hardware configuration: devices, device items (racks, CPU, modules, interfaces), network nodes, I/O addresses.
    /// Items are addressed by path: "DeviceName/ItemName/SubItemName" (names as in the device view).
    /// </summary>
    public static class HardwareService
    {
        // ---------------------------------------------------------------- read

        public static string ListHardware(Project project, string? device)
        {
            var devices = AllDevices(project);
            if (!string.IsNullOrWhiteSpace(device))
                devices = devices.Where(d => string.Equals(d.Device.Name, device!.Trim(), StringComparison.OrdinalIgnoreCase)
                                             || string.Equals(d.GroupPath, device.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (devices.Count == 0)
                throw new ToolException(string.IsNullOrWhiteSpace(device)
                    ? $"Project '{project.Name}' contains no devices."
                    : $"Device '{device}' not found. Devices: {string.Join(", ", AllDevices(project).Select(d => d.Device.Name))}");

            var sb = new StringBuilder();
            sb.AppendLine("Format: name | pos | order number | FW | path (use the path in the other hardware tools)");
            foreach (var (dev, groupPath) in devices)
            {
                sb.AppendLine();
                sb.AppendLine($"Device {dev.Name}{(groupPath != dev.Name ? $" (folder path {groupPath})" : "")}  type: {Attr.Text(dev, "TypeIdentifier")}");
                foreach (var item in dev.DeviceItems)
                    WriteItem(item, dev.Name + "/" + item.Name, 1, sb);
            }
            return sb.ToString().TrimEnd();
        }

        private static void WriteItem(DeviceItem item, string path, int depth, StringBuilder sb)
        {
            var indent = new string(' ', depth * 2);
            var parts = new List<string> { item.Name };
            var pos = Attr.Text(item, "PositionNumber");
            if (pos.Length > 0) parts.Add("pos " + pos);
            var order = Attr.Text(item, "OrderNumber");
            if (order.Length > 0) parts.Add(order);
            var fw = Attr.Text(item, "FirmwareVersion");
            if (fw.Length > 0) parts.Add("FW " + fw);
            parts.Add(path);
            sb.AppendLine(indent + string.Join(" | ", parts));

            var addresses = Addresses(item);
            if (addresses.Count > 0)
                sb.AppendLine(indent + "  I/O: " + string.Join("; ", addresses));
            foreach (var node in Nodes(item))
                sb.AppendLine(indent + "  network: " + node);

            foreach (var child in item.DeviceItems)
                WriteItem(child, path + "/" + child.Name, depth + 1, sb);
        }

        private static List<string> Addresses(DeviceItem item)
        {
            var result = new List<string>();
            try
            {
                var i = 0;
                foreach (var address in item.Addresses)
                {
                    result.Add($"#{i++} {Attr.Text(address, "IoType")} start {Attr.Text(address, "StartAddress")} length {Attr.Text(address, "Length")}");
                }
            }
            catch
            {
                // not every item has addresses
            }
            return result;
        }

        private static List<string> Nodes(DeviceItem item)
        {
            var result = new List<string>();
            try
            {
                var ni = item.GetService<NetworkInterface>();
                if (ni == null)
                    return result;
                var i = 0;
                foreach (var node in ni.Nodes)
                {
                    var bits = new List<string> { $"#{i++} {node.Name}" };
                    var ip = Attr.Text(node, "Address");
                    if (ip.Length > 0) bits.Add($"IP {ip}/{Attr.Text(node, "SubnetMask")}");
                    var pn = Attr.Text(node, "PnDeviceName");
                    if (pn.Length > 0) bits.Add($"PN name '{pn}'");
                    var type = Attr.Text(node, "NodeType");
                    if (type.Length > 0) bits.Add(type);
                    result.Add(string.Join(", ", bits));
                }
            }
            catch
            {
                // not every item is a network interface
            }
            return result;
        }

        public static string GetAttributes(Project project, string path, string target, int index)
        {
            var obj = ResolveTarget(project, path, target, index, out var label);
            var sb = new StringBuilder();
            sb.AppendLine($"Attributes of {label} (name | access | value):");
            foreach (var (name, access, value) in Attr.All(obj))
                sb.AppendLine($"  {name} | {access} | {value}");
            return sb.ToString().TrimEnd();
        }

        // ---------------------------------------------------------------- catalog (V20 API)

        public static string SearchCatalog(TiaPortal portal, string filter, int max)
        {
            if (string.IsNullOrWhiteSpace(filter))
                throw new ToolException("filter is empty. Use an order number (e.g. '6ES7 131-6BH01') or a part of the name.");
            var entries = portal.HardwareCatalog.Find(filter.Trim());
            var sb = new StringBuilder();
            sb.AppendLine($"Hardware catalog: {entries.Count} match(es) for '{filter}'" + (entries.Count > max ? $", first {max} shown" : ""));
            sb.AppendLine("Format: TypeIdentifier | article number | version | description | catalog path");
            foreach (var e in entries.Take(max))
                sb.AppendLine($"  {e.TypeIdentifier} | {e.ArticleNumber} | {e.Version} | " +
                              $"{(e.Description ?? "").Replace("\n", " ").Replace("\r", "")} | {e.CatalogPath}");
            return sb.ToString().TrimEnd();
        }

        // ---------------------------------------------------------------- type identifier

        /// <summary>Turns a TIA rejection of a TypeIdentifier into a readable error with the expected format.</summary>
        private static ToolException TypeIdentifierError(string action, string typeIdentifier, Exception ex)
        {
            var inner = ErrorFormatter.Unwrap(ex);
            var details = ErrorFormatter.DetailMessages(inner);
            return new ToolException(
                $"TIA Portal rejected {action} with TypeIdentifier '{typeIdentifier}': {inner.Message}" +
                (details.Count > 0 ? " (" + string.Join("; ", details) + ")" : "") + Environment.NewLine + TypeIdentifier.Help);
        }

        private static bool IsSessionLoss(Exception ex)
        {
            var name = ErrorFormatter.Unwrap(ex).GetType().Name;
            return name == "EngineeringObjectDisposedException" || name == "NonRecoverableException";
        }

        // ---------------------------------------------------------------- write

        public static string SetAttribute(Project project, string path, string target, int index, string attribute, string value)
        {
            if (string.IsNullOrWhiteSpace(attribute))
                throw new ToolException("attribute is empty.");
            var obj = ResolveTarget(project, path, target, index, out var label);
            var change = Attr.Set(obj, attribute.Trim(), value ?? "");
            Log.Info($"set_hw_attribute {label}: {change}");
            return $"{label}: {change}";
        }

        public static string PlugModule(Project project, string parentPath, string typeIdentifier, string name, int position)
        {
            if (string.IsNullOrWhiteSpace(typeIdentifier))
                throw new ToolException("type_identifier is empty. " + TypeIdentifier.Help);
            if (string.IsNullOrWhiteSpace(name))
                throw new ToolException("name is empty.");
            var (device, item) = Resolve(project, parentPath);
            HardwareObject parent = (HardwareObject?)item ?? device;
            var parentLabel = item != null ? parentPath : device.Name;

            bool canPlug;
            try { canPlug = parent.CanPlugNew(typeIdentifier.Trim(), name.Trim(), position); }
            catch (Exception ex) when (!(ex is ToolException) && !IsSessionLoss(ex)) { throw TypeIdentifierError("plugging", typeIdentifier, ex); }
            if (!canPlug)
                throw new ToolException($"TIA Portal says '{typeIdentifier}' cannot be plugged into {parentLabel} at position {position}. " +
                                        "Check the slot (list_hardware shows the positions in use), the type identifier and its version, " +
                                        "and that the parent is the rack/station (not a module). " + TypeIdentifier.Help);
            DeviceItem plugged;
            try { plugged = parent.PlugNew(typeIdentifier.Trim(), name.Trim(), position); }
            catch (Exception ex) when (!(ex is ToolException) && !IsSessionLoss(ex)) { throw TypeIdentifierError("plugging", typeIdentifier, ex); }
            Log.Info($"plug_module: {typeIdentifier} as {plugged.Name} into {parentLabel} @ {position}");
            var sb = new StringBuilder();
            sb.AppendLine($"Plugged {plugged.Name} ({Attr.Text(plugged, "OrderNumber")}) into {parentLabel} at position {position}.");
            var addresses = Addresses(plugged);
            if (addresses.Count > 0)
                sb.AppendLine("I/O: " + string.Join("; ", addresses));
            sb.Append("Path: " + PathOf(parentLabel, plugged));
            return sb.ToString();
        }

        public static string DeleteItem(Project project, string path, string confirmName)
        {
            var (device, item) = Resolve(project, path);
            var name = item?.Name ?? device.Name;
            if (!string.Equals(name, (confirmName ?? "").Trim(), StringComparison.Ordinal))
                throw new ToolException($"Refused: confirm_name must be exactly '{name}' (the name of the object to delete).");
            if (item == null)
            {
                device.Delete();
                return $"Device '{name}' deleted (with everything in it, including its PLC program).";
            }
            item.Delete();
            return $"Item '{path}' deleted.";
        }

        public static string CreateDevice(Project project, string typeIdentifier, string itemName, string deviceName)
        {
            if (string.IsNullOrWhiteSpace(typeIdentifier))
                throw new ToolException("type_identifier is empty. " + TypeIdentifier.Help);
            if (string.IsNullOrWhiteSpace(itemName) || string.IsNullOrWhiteSpace(deviceName))
                throw new ToolException("name and device_name are required.");
            if (AllDevices(project).Any(d => string.Equals(d.Device.Name, deviceName.Trim(), StringComparison.OrdinalIgnoreCase)))
                throw new ToolException($"A device named '{deviceName}' already exists.");
            Device device;
            try { device = project.Devices.CreateWithItem(typeIdentifier.Trim(), itemName.Trim(), deviceName.Trim()); }
            catch (Exception ex) when (!IsSessionLoss(ex)) { throw TypeIdentifierError("creating the device", typeIdentifier, ex); }
            Log.Info($"create_device: {typeIdentifier} as {device.Name}");
            return $"Device '{device.Name}' created ({typeIdentifier}).{Environment.NewLine}{ListHardware(project, device.Name)}";
        }

        // ---------------------------------------------------------------- lookup

        private static string PathOf(string parentLabel, DeviceItem item) => parentLabel + "/" + item.Name;

        public static List<(Device Device, string GroupPath)> AllDevices(Project project)
        {
            var result = new List<(Device, string)>();
            foreach (var device in project.Devices)
                result.Add((device, device.Name));
            foreach (var group in project.DeviceGroups)
                CollectGroup(group, group.Name, result);
            return result;
        }

        private static void CollectGroup(DeviceUserGroup group, string path, List<(Device, string)> result)
        {
            foreach (var device in group.Devices)
                result.Add((device, path + "/" + device.Name));
            foreach (var sub in group.Groups)
                CollectGroup(sub, path + "/" + sub.Name, result);
        }

        /// <summary>"Device" -> (device, null). "Device/Item/Sub" -> (device, item).</summary>
        public static (Device Device, DeviceItem? Item) Resolve(Project project, string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ToolException("path is empty. Use list_hardware to see the paths.");
            var segments = path.Trim().Trim('/').Split('/').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            var devices = AllDevices(project);
            var device = devices.FirstOrDefault(d => string.Equals(d.Device.Name, segments[0], StringComparison.OrdinalIgnoreCase)).Device
                         ?? throw new ToolException($"Device '{segments[0]}' not found. Devices: {string.Join(", ", devices.Select(d => d.Device.Name))}");
            if (segments.Count == 1)
                return (device, null);

            IEnumerable<DeviceItem> level = device.DeviceItems;
            DeviceItem? current = null;
            foreach (var segment in segments.Skip(1))
            {
                var list = level.ToList();
                var next = list.FirstOrDefault(i => string.Equals(i.Name, segment, StringComparison.OrdinalIgnoreCase));
                if (next == null)
                {
                    // tolerate skipped levels (e.g. the rack): search below this level for a unique name
                    var deeper = list.SelectMany(Descendants).Where(i => string.Equals(i.Name, segment, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (deeper.Count == 1)
                        next = deeper[0];
                    else if (deeper.Count > 1)
                        throw new ToolException($"'{segment}' is ambiguous in '{path}'. Give the full path from list_hardware.");
                }
                current = next ?? throw new ToolException($"'{segment}' not found in '{path}'. Use list_hardware to see the paths.");
                level = current.DeviceItems;
            }
            return (device, current);
        }

        private static IEnumerable<DeviceItem> Descendants(DeviceItem item)
        {
            foreach (var child in item.DeviceItems)
            {
                yield return child;
                foreach (var d in Descendants(child))
                    yield return d;
            }
        }

        private static object ResolveTarget(Project project, string path, string target, int index, out string label)
        {
            var (device, item) = Resolve(project, path);
            var kind = (target ?? "item").Trim().ToLowerInvariant();
            switch (kind)
            {
                case "":
                case "item":
                case "device":
                    label = item != null ? $"item {path}" : $"device {device.Name}";
                    return (object?)item ?? device;
                case "node":
                {
                    if (item == null)
                        throw new ToolException("target=node needs the path of a network interface item, e.g. 'PLC_1/PLC_1/PROFINET interface_1'.");
                    var ni = item.GetService<NetworkInterface>()
                             ?? throw new ToolException($"'{path}' is not a network interface. Pick an item with 'network:' in list_hardware.");
                    var nodes = ni.Nodes.ToList();
                    if (index < 0 || index >= nodes.Count)
                        throw new ToolException($"'{path}' has {nodes.Count} node(s); index {index} is out of range.");
                    label = $"node #{index} ({nodes[index].Name}) of {path}";
                    return nodes[index];
                }
                case "address":
                {
                    if (item == null)
                        throw new ToolException("target=address needs the path of a module.");
                    var addresses = item.Addresses.ToList();
                    if (index < 0 || index >= addresses.Count)
                        throw new ToolException($"'{path}' has {addresses.Count} address range(s); index {index} is out of range.");
                    label = $"address #{index} of {path}";
                    return addresses[index];
                }
                default:
                    throw new ToolException("target must be item, node or address.");
            }
        }
    }
}
