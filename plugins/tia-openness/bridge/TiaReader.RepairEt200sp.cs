using System;
using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.SW;

internal sealed partial class TiaReader
{
    private object RepairDisconnectedEt200sp(Project project, string projectKey, PlcSoftware plc, DeviceItem cpu, Request request)
    {
        var target = HardwareDevices(project).SingleOrDefault(item =>
            HardwareDeviceId(item.Device, item.Folders, projectKey) == request.objectId);
        var device = target.Device;
        if (device == null || device.TypeIdentifier != "System:Device.ET200SP" || target.Folders.Length != 0)
            throw new InvalidOperationException("Indique un ET 200SP natif à la racine du projet.");
        var hardware = HardwareItems(device.DeviceItems).Distinct().ToArray();
        var head = FindEt200spHead(device, hardware);
        var deviceNetwork = SelectEthernetInterface(device.DeviceItems, request.deviceInterface, "appareil");
        var cpuNetwork = SelectEthernetInterface(new[] { cpu }, request.controllerInterface, "CPU");
        var subnet = deviceNetwork.Node.ConnectedSubnet;
        if (subnet == null || subnet.Name != cpuNetwork.Node.ConnectedSubnet?.Name)
            throw new InvalidOperationException("L’appareil et la CPU doivent appartenir au même sous-réseau.");
        string stationName = device.Name;
        string headName = head.Name;
        string headType = head.TypeIdentifier;
        string ip = deviceNetwork.Node.GetAttribute("Address") as string;
        string mask = deviceNetwork.Node.GetAttribute("SubnetMask") as string;
        string pnName = deviceNetwork.Node.GetAttribute("PnDeviceName") as string;
        if (string.IsNullOrEmpty(ip) || string.IsNullOrEmpty(mask) || string.IsNullOrEmpty(pnName))
            throw new InvalidOperationException("Les paramètres PROFINET initiaux sont incomplets.");

        var connectors = deviceNetwork.Interface.IoConnectors.ToArray();
        if (connectors.Length > 1)
            throw new InvalidOperationException($"L’interface {deviceNetwork.Node.Name} expose {connectors.Length} connecteurs IO.");
        bool addressesOnly = request.plcTagTable == null;
        if (addressesOnly && (connectors.Length != 1 || connectors[0].ConnectedToIoSystem == null))
            throw new InvalidOperationException("Le réadressage seul exige un appareil déjà rattaché à un système IO.");

        var terminalsBefore = hardware.Where(IsEt200spServerModule).ToArray();
        if (terminalsBefore.Length != 1)
            throw new InvalidOperationException($"La station {stationName} expose {terminalsBefore.Length} modules serveur.");
        var terminal = terminalsBefore[0];
        string terminalName = terminal.Name;
        string terminalType = terminal.TypeIdentifier;
        var modules = hardware.Where(item => item.TypeIdentifier?.StartsWith("OrderNumber:", StringComparison.Ordinal) == true)
            .Except(new[] { head, terminal })
            .Where(item => !item.TypeIdentifier.StartsWith("OrderNumber:6ES7 193-6AR00-0AA0/", StringComparison.Ordinal))
            .OrderBy(item => item.PositionNumber).ToArray();
        var definitions = ValidateRemap(project, device, modules, request.moduleAddresses);
        bool rebuilt = connectors.Length == 0;
        if (addressesOnly)
            CheckExistingTagsBeforeRemap(plc, modules, definitions);
        if (rebuilt)
        {
            device.Delete();
            device = project.Devices.CreateWithItem(headType, headName, stationName);
            head = FindEt200spHead(device, HardwareItems(device.DeviceItems).Distinct());
            if (device.Name != stationName || head.Name != headName || head.TypeIdentifier != headType)
                throw new InvalidOperationException("L’IM155 reconstitué diffère du matériel initial.");

            foreach (var definition in definitions)
            {
                var inserted = PlugEt200spItem(device, head, definition.typeIdentifier, definition.name, definition.slot);
                var addresses = HardwareItems(new[] { inserted }).SelectMany(item => item.Addresses).Distinct().ToArray();
                SetModuleAddress(addresses, "Input", definition.inputStartByte, definition.name);
                SetModuleAddress(addresses, "Output", definition.outputStartByte, definition.name);
            }
            var terminals = HardwareItems(device.DeviceItems).Distinct().Where(IsEt200spServerModule).ToArray();
            if (terminals.Length == 0)
                terminals = new[] { PlugEt200spItem(device, head, terminalType, terminalName, definitions.Max(item => item.slot) + 1) };
            if (terminals.Length != 1 || terminals[0].TypeIdentifier != terminalType)
                throw new InvalidOperationException("Le module serveur reconstitué diffère du module initial.");
            terminals[0].Name = terminalName;
            if (terminals[0].Name != terminalName)
                throw new InvalidOperationException("Le nom du module serveur n’a pas été repris.");

            var restored = SelectEthernetInterface(device.DeviceItems, request.deviceInterface, "appareil reconstitué");
            restored.Node.ConnectToSubnet(subnet);
            restored.Node.SetAttribute("SubnetMask", mask);
            restored.Node.SetAttribute("Address", ip);
            if (restored.Node.ConnectedSubnet?.Name != subnet.Name || !Equals(restored.Node.GetAttribute("Address"), ip) ||
                !Equals(restored.Node.GetAttribute("SubnetMask"), mask) || !string.Equals(
                    restored.Node.GetAttribute("PnDeviceName") as string, pnName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("La relecture PROFINET de la station reconstituée diffère de la configuration initiale.");
        }
        else
        {
            foreach (var definition in definitions)
            {
                var module = modules.Single(item => item.Name == definition.name);
                var addresses = HardwareItems(new[] { module }).SelectMany(item => item.Addresses).ToArray();
                SetModuleAddress(addresses, "Input", definition.inputStartByte, definition.name);
                SetModuleAddress(addresses, "Output", definition.outputStartByte, definition.name);
            }
        }
        var network = ConnectDevice(project, cpu, request, device);
        var table = addressesOnly ? null : WriteExistingPlcTagTable(project, plc, request.plcTagTable);
        return new { project = project.Name, saved = false, rebuilt, network, table };
    }

    private void CheckExistingTagsBeforeRemap(PlcSoftware plc, DeviceItem[] modules, PlcStationModule[] definitions)
    {
        var tags = TagTables(plc, null, null).SelectMany(entry => entry.Table.Tags)
            .Select(tag => (tag.Name, Span: PlcIoSpan(tag.LogicalAddress))).Where(tag => tag.Span.HasValue).ToArray();
        foreach (var definition in definitions)
        {
            var module = modules.Single(item => item.Name == definition.name);
            var address = HardwareItems(new[] { module }).SelectMany(item => item.Addresses)
                .Single(item => item.StartAddress >= 0 && item.Length > 0);
            int proposed = (definition.inputStartByte ?? definition.outputStartByte).Value;
            if (address.StartAddress == proposed) continue;

            char area = definition.inputStartByte.HasValue ? 'I' : 'Q';
            var newSpan = (area, proposed * 8, address.Length);
            var conflict = tags.FirstOrDefault(tag => Overlap(tag.Span.Value, newSpan));
            if (conflict.Name != null)
                throw new InvalidOperationException($"La nouvelle plage de {definition.name} chevauche le tag {conflict.Name}.");
        }
    }

    private static DeviceItem FindEt200spHead(Device device, IEnumerable<DeviceItem> hardware)
    {
        var heads = hardware.Where(item => item.TypeIdentifier?.StartsWith(
            "OrderNumber:6ES7 155-6AR01-0AN0/", StringComparison.Ordinal) == true).ToArray();
        if (heads.Length != 1)
            throw new InvalidOperationException($"La station {device.Name} expose {heads.Length} modules de tête IM155-6 PN BA.");
        return heads[0];
    }

    private static DeviceItem PlugEt200spItem(Device device, DeviceItem head, string reference, string name, int slot)
    {
        var rack = head.Container as HardwareObject ?? head.Parent as HardwareObject;
        var candidates = new HardwareObject[] { rack, device }
            .Concat(HardwareItems(device.DeviceItems).Where(item => item.TypeIdentifier == "System:Rack.ET200SP"))
            .Where(item => item != null).Distinct()
            .Where(item => item.GetPlugLocations().Any(location => location.PositionNumber == slot) &&
                item.CanPlugNew(reference, name, slot)).ToArray();
        var container = candidates.Contains(rack) ? rack : candidates.Length == 1 ? candidates[0] : null;
        if (container == null)
            throw new InvalidOperationException($"Emplacement {slot} de {name} inexistant ou ambigu sur {device.Name}.");
        var inserted = container.PlugNew(reference, name, slot);
        if (inserted.Name != name || inserted.PositionNumber != slot || inserted.TypeIdentifier != reference)
            throw new InvalidOperationException($"Le module reconstitué {name} diffère de la demande.");
        return inserted;
    }

    private static bool IsEt200spServerModule(DeviceItem item) =>
        item.TypeIdentifier?.StartsWith("OrderNumber:6ES7 193-6PA00-0AA0/", StringComparison.Ordinal) == true;

    private static PlcStationModule[] ValidateRemap(Project project, Device device, DeviceItem[] modules, PlcStationModule[] changes)
    {
        if (changes == null || changes.Length != modules.Length || changes.Any(item => item == null) ||
            changes.Select(item => item.name).Distinct(StringComparer.Ordinal).Count() != modules.Length ||
            modules.Any(module => !changes.Any(change => change.name == module.Name)))
            throw new ArgumentException("Indique une adresse pour chaque module E/S existant de l’ET 200SP.");
        var occupied = HardwareDevices(project).Where(entry => !Equals(entry.Device, device))
            .SelectMany(entry => HardwareItems(entry.Device.DeviceItems)).SelectMany(item => item.Addresses)
            .Where(item => item.StartAddress >= 0 && item.Length > 0 &&
                (item.IoType.ToString() == "Input" || item.IoType.ToString() == "Output"))
            .Select(item => (Direction: item.IoType.ToString(), Start: item.StartAddress * 8, Length: item.Length)).ToList();
        var result = new List<PlcStationModule>();
        foreach (var module in modules)
        {
            if (module.TypeIdentifier == null || !IsSupportedEt200spModule(module.TypeIdentifier))
                throw new InvalidOperationException("Module hors périmètre de reconstruction : " + module.Name);
            var addresses = HardwareItems(new[] { module }).SelectMany(item => item.Addresses)
                .Where(item => item.StartAddress >= 0 && item.Length > 0).ToArray();
            var change = changes.Single(item => item.name == module.Name);
            var input = change.inputStartByte;
            var output = change.outputStartByte;
            if (addresses.Length != 1 || input.HasValue == output.HasValue ||
                addresses[0].IoType.ToString() != (input.HasValue ? "Input" : "Output"))
                throw new InvalidOperationException("Sens ou nombre de plages E/S inattendu pour " + module.Name + ".");
            var address = addresses[0];
            int start = (input ?? output).Value;
            int startBit = start * 8;
            if (start < 0 || start > 65535 || startBit + address.Length > 65536 * 8 ||
                occupied.Any(other => other.Direction == address.IoType.ToString() &&
                    other.Start < startBit + address.Length && startBit < other.Start + other.Length))
                throw new InvalidOperationException("Plage d’E/S invalide ou déjà occupée pour " + module.Name + ".");
            occupied.Add((address.IoType.ToString(), startBit, address.Length));
            result.Add(new PlcStationModule { name = module.Name, typeIdentifier = module.TypeIdentifier,
                slot = module.PositionNumber, inputStartByte = input, outputStartByte = output });
        }
        if (result.Count == 0)
            throw new InvalidOperationException("La station ne contient aucun module E/S à réparer.");
        return result.ToArray();
    }

    private static bool IsSupportedEt200spModule(string reference) =>
        new[] { "131-6BH01-0BA0", "132-6BH01-0BA0", "134-6GF00-0AA1", "134-6GD01-0BA1", "135-6HD00-0BA1" }
            .Any(part => reference.StartsWith("OrderNumber:6ES7 " + part + "/", StringComparison.Ordinal));
}
