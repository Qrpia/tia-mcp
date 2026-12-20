using System;
using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;

namespace TiaMcp.Tia
{
    public sealed class PlcEntry
    {
        public PlcEntry(string devicePath, string deviceItemName, PlcSoftware software, DeviceItem? cpu = null)
        {
            Cpu = cpu;
            DevicePath = devicePath;
            DeviceItemName = deviceItemName;
            Software = software;
        }

        /// <summary>Device name, prefixed with its device group folders ("Line1/PLC_1").</summary>
        public string DevicePath { get; }
        public string DeviceItemName { get; }
        public PlcSoftware Software { get; }
        public string Name => Software.Name;

        /// <summary>The device item that holds the PLC software (the CPU); owner of the DownloadProvider service.</summary>
        public DeviceItem? Cpu { get; }
    }

    /// <summary>Finds PLC software in the project: Device -> DeviceItem (recursive) -> SoftwareContainer -> PlcSoftware.</summary>
    public static class PlcLocator
    {
        public static List<PlcEntry> FindAll(Project project)
        {
            var result = new List<PlcEntry>();
            foreach (var device in project.Devices)
                Collect(device, device.Name, result);
            foreach (var group in project.DeviceGroups)
                CollectGroup(group, group.Name, result);
            return result;
        }

        /// <summary>
        /// Resolves the plc argument: PLC software name or device name, case-insensitive.
        /// Empty is allowed when the project has exactly one PLC.
        /// </summary>
        public static PlcEntry Resolve(Project project, string? plc)
        {
            var all = FindAll(project);
            if (all.Count == 0)
                throw new ToolException($"Project '{project.Name}' contains no PLC.");

            if (string.IsNullOrWhiteSpace(plc))
            {
                if (all.Count == 1)
                    return all[0];
                throw new ToolException("The project has more than one PLC; pass plc. Available: " + Names(all));
            }

            var key = plc!.Trim();
            var matches = all.Where(p => string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0)
                matches = all.Where(p => string.Equals(LastSegment(p.DevicePath), key, StringComparison.OrdinalIgnoreCase)
                                         || string.Equals(p.DevicePath, key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 1)
                return matches[0];
            if (matches.Count > 1)
                throw new ToolException($"'{key}' matches more than one PLC: {Names(matches)}. Use the device path.");
            throw new ToolException($"PLC '{key}' not found. Available: {Names(all)}");
        }

        private static string Names(IEnumerable<PlcEntry> plcs) =>
            string.Join(", ", plcs.Select(p => $"{p.Name} (device {p.DevicePath})"));

        private static string LastSegment(string path)
        {
            var i = path.LastIndexOf('/');
            return i < 0 ? path : path.Substring(i + 1);
        }

        private static void CollectGroup(DeviceUserGroup group, string path, List<PlcEntry> result)
        {
            foreach (var device in group.Devices)
                Collect(device, path + "/" + device.Name, result);
            foreach (var sub in group.Groups)
                CollectGroup(sub, path + "/" + sub.Name, result);
        }

        private static void Collect(Device device, string devicePath, List<PlcEntry> result)
        {
            foreach (var item in device.DeviceItems)
                CollectItem(item, devicePath, result);
        }

        private static void CollectItem(DeviceItem item, string devicePath, List<PlcEntry> result)
        {
            var container = item.GetService<SoftwareContainer>();
            if (container?.Software is PlcSoftware plc && result.All(r => !ReferenceEquals(r.Software, plc)))
                result.Add(new PlcEntry(devicePath, item.Name, plc, item));
            foreach (var child in item.DeviceItems)
                CollectItem(child, devicePath, result);
        }
    }
}
