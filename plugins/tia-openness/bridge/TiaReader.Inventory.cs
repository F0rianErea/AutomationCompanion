using System;
using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Blocks.Interface;

internal sealed partial class TiaReader
{
    private static readonly string[] DefaultDbAttributes = { "DataTypeName", "StartValue", "DefaultValue", "Retain" };
    private static readonly HashSet<string> DbAttributes = new HashSet<string>(DefaultDbAttributes.Concat(
        new[] { "ExternalAccessible", "ExternalVisible", "ExternalWritable", "SetPoint", "Snapshot" }));

    private static object ReadDbMembers(PlcObject item, Request request)
    {
        var fields = request.attributes ?? DefaultDbAttributes;
        if (fields.Length == 0 || fields.Any(field => !DbAttributes.Contains(field)))
            throw new ArgumentException("Attribut de membre DB inconnu.");

        fields = fields.Distinct(StringComparer.Ordinal).ToArray();
        var block = (DataBlock)item.Block;
        var members = block.Interface?.Members;
        if (members == null)
            throw new InvalidOperationException("TIA n’expose pas les membres de ce DB.");

        bool explicitPaths = request.memberPaths != null;
        var selected = explicitPaths
            ? request.memberPaths.Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(path => (Path: path, Member: members.Find(path)))
            : members.Select(member => (Path: member.Name, Member: member));

        var page = selected.Where(entry => Matches(entry.Path, request.search))
            .Skip(request.offset).Take(request.limit + 1).ToArray();
        return new
        {
            item = Describe(item),
            format = "members",
            explicitPaths,
            offset = request.offset,
            nextOffset = page.Length > request.limit ? (int?)(request.offset + request.limit) : null,
            members = page.Take(request.limit).Select(entry =>
            {
                var values = ReadAttributes(entry.Member, fields);
                return new
                {
                    path = entry.Path,
                    found = entry.Member != null,
                    attributes = values,
                    unavailableAttributes = entry.Member == null ? Array.Empty<string>() :
                        fields.Where(field => !values.ContainsKey(field)).ToArray()
                };
            }).ToArray()
        };
    }

    private object UseHardware(Project project, string projectKey, Request request)
    {
        var devices = HardwareDevices(project);
        if (request.operation == "readDevice")
        {
            var selected = devices.SingleOrDefault(entry =>
                HardwareDeviceId(entry.Device, entry.Folders, projectKey) == request.objectId);
            if (selected.Device == null)
                throw new InvalidOperationException("Équipement introuvable. Relance tia_list_devices.");

            var station = ReadHardwareStation(selected.Device);
            var page = HardwareItems(selected.Device.DeviceItems).Distinct()
                .Where(item => Matches(item.Name, request.search))
                .Skip(request.offset).Take(request.limit + 1).ToArray();
            return new
            {
                project = project.Name,
                id = request.objectId,
                folders = selected.Folders,
                station = DescribeStation(station),
                offset = request.offset,
                nextOffset = page.Length > request.limit ? (int?)(request.offset + request.limit) : null,
                modules = page.Take(request.limit).Select(item => new
                {
                    name = item.Name,
                    path = HardwarePath(item).Path,
                    typeIdentifier = item.TypeIdentifier,
                    position = item.PositionNumber,
                    addresses = item.Addresses.Select(address => new
                    {
                        direction = address.IoType.ToString(),
                        startByte = address.StartAddress,
                        lengthBits = address.Length
                    }).ToArray()
                }).ToArray()
            };
        }

        var stations = devices.Select(entry => (entry.Device, entry.Folders, Station: ReadHardwareStation(entry.Device)))
            .Where(entry => Matches(entry.Station.Name, request.search) ||
                entry.Station.DeviceItemNames.Any(name => Matches(name, request.search)) ||
                entry.Station.Interfaces.Any(node => node.ProfinetName != null && Matches(node.ProfinetName, request.search)))
            .Skip(request.offset).Take(request.limit + 1).ToArray();
        return new
        {
            project = project.Name,
            offset = request.offset,
            nextOffset = stations.Length > request.limit ? (int?)(request.offset + request.limit) : null,
            devices = stations.Take(request.limit).Select(entry => new
            {
                id = HardwareDeviceId(entry.Device, entry.Folders, projectKey),
                folders = entry.Folders,
                station = DescribeStation(entry.Station)
            }).ToArray()
        };
    }

    private string HardwareDeviceId(Device device, string[] folders, string projectKey) =>
        json.Serialize(new { Kind = "device", ProjectKey = projectKey, Folders = folders, Name = device.Name });

    private static IEnumerable<(Device Device, string[] Folders)> HardwareDevices(Project project)
    {
        var seen = new HashSet<Device>();
        foreach (var group in project.DeviceGroups)
            foreach (var entry in HardwareDevices(group, Array.Empty<string>()))
                if (seen.Add(entry.Device)) yield return entry;

        foreach (var device in project.Devices.Concat(project.UngroupedDevicesGroup.Devices))
            if (seen.Add(device)) yield return (device, Array.Empty<string>());
    }

    private static IEnumerable<(Device Device, string[] Folders)> HardwareDevices(DeviceUserGroup group, string[] parent)
    {
        var folders = Append(parent, group.Name);
        foreach (var device in group.Devices)
            yield return (device, folders);

        foreach (var child in group.Groups)
            foreach (var entry in HardwareDevices(child, folders))
                yield return entry;
    }

    private static IEnumerable<DeviceItem> HardwareItems(IEnumerable<DeviceItem> items)
    {
        foreach (var item in items)
        {
            yield return item;
            foreach (var entry in HardwareItems(item.DeviceItems))
                yield return entry;
        }
    }

    private static (Device Device, string[] Path) HardwarePath(DeviceItem item)
    {
        if (item == null) return (null, null);
        var names = new List<string>();
        IEngineeringObject current = item;
        while (current is DeviceItem component)
        {
            names.Add(component.Name);
            current = component.Container as IEngineeringObject ?? component.Parent;
        }

        var device = current as Device;
        if (device != null) names.Add(device.Name);
        names.Reverse();
        return (device, names.ToArray());
    }

    private static HardwareStation GetHardwareStation(Device device, IDictionary<Device, HardwareStation> stations)
    {
        if (device == null) return null;
        if (!stations.TryGetValue(device, out var station))
        {
            station = ReadHardwareStation(device);
            stations.Add(device, station);
        }
        return station;
    }

    private static HardwareStation ReadHardwareStation(Device device)
    {
        string name = device.Name;
        var heads = device.DeviceItems.ToArray();
        var networkNodes = new List<HardwareNode>();
        foreach (var item in HardwareItems(heads).Distinct())
        {
            var network = item.GetService<NetworkInterface>();
            if (network == null) continue;
            var ioSystems = network.IoConnectors.Select(connector => connector.ConnectedToIoSystem?.Name)
                .Where(system => system != null).Distinct().ToArray();
            foreach (var node in network.Nodes)
            {
                var attributes = ReadAttributes(node, new[] { "PnDeviceName", "Address" });
                attributes.TryGetValue("PnDeviceName", out var profinetName);
                attributes.TryGetValue("Address", out var address);
                networkNodes.Add(new HardwareNode
                {
                    Path = HardwarePath(item).Path,
                    Name = node.Name,
                    Type = node.NodeType.ToString(),
                    ProfinetName = profinetName as string,
                    Address = address as string,
                    Subnet = node.ConnectedSubnet?.Name,
                    IoSystems = ioSystems
                });
            }
        }

        var itemNames = heads.Select(item => item.Name).ToArray();
        var stationNames = networkNodes.Where(node => !string.IsNullOrEmpty(node.ProfinetName))
            .Select(node => itemNames.FirstOrDefault(itemName =>
                string.Equals(itemName, node.ProfinetName, StringComparison.OrdinalIgnoreCase)) ?? node.ProfinetName)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        return new HardwareStation
        {
            Name = name,
            StationName = stationNames.Length == 1 ? stationNames[0] : null,
            DeviceItemNames = itemNames,
            TypeIdentifier = device.TypeIdentifier,
            IsGsd = device.IsGsd,
            Interfaces = networkNodes.ToArray()
        };
    }

    private static object DescribeStation(HardwareStation station) => station == null ? null : new
    {
        name = station.Name,
        stationName = station.StationName,
        deviceItemNames = station.DeviceItemNames,
        typeIdentifier = station.TypeIdentifier,
        isGsd = station.IsGsd,
        interfaces = station.Interfaces.Select(node => new
        {
            path = node.Path,
            name = node.Name,
            type = node.Type,
            profinetName = node.ProfinetName,
            address = node.Address,
            subnet = node.Subnet,
            ioSystems = node.IoSystems
        }).ToArray()
    };

    private static Dictionary<string, object> ReadAttributes(IEngineeringObject item, string[] names)
    {
        var attributes = new Dictionary<string, object>(StringComparer.Ordinal);
        if (item == null) return attributes;

        try
        {
            var values = item.GetAttributes(names);
            for (int index = 0; index < names.Length; index++)
                attributes.Add(names[index], values[index]);
        }
        catch (EngineeringException)
        {
            // Dynamic attributes vary between device families and DB member types.
            foreach (var name in names)
            {
                try { attributes.Add(name, item.GetAttribute(name)); }
                catch (EngineeringException) { }
            }
        }
        return attributes;
    }

    private sealed class HardwareStation
    {
        public string Name { get; set; }
        public string StationName { get; set; }
        public string[] DeviceItemNames { get; set; }
        public string TypeIdentifier { get; set; }
        public bool IsGsd { get; set; }
        public HardwareNode[] Interfaces { get; set; }
    }

    private sealed class HardwareNode
    {
        public string[] Path { get; set; }
        public string Name { get; set; }
        public string Type { get; set; }
        public string ProfinetName { get; set; }
        public string Address { get; set; }
        public string Subnet { get; set; }
        public string[] IoSystems { get; set; }
    }
}
