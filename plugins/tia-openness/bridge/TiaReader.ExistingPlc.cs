using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.Online;
using Siemens.Engineering.SW;

internal sealed partial class TiaReader
{
    private object UseExistingPlcWrite(Project project, TiaPortalProcess process, string projectKey,
        PlcSoftware plc, DeviceItem cpu, Request request)
    {
        RequireHardwareWriteCopy(process, request);
        string operation;
        switch (request.operation)
        {
            case "connectProfinetDevice": operation = "Rattacher un appareil PROFINET"; break;
            case "repairDisconnectedEt200sp": operation = "Réparer et raccorder la station ET 200SP"; break;
            case "updatePlcTagComments": operation = "Modifier les commentaires des tags PLC"; break;
            case "importPlcTagCommentsFromExcel": operation = "Importer les commentaires PLC depuis Excel"; break;
            default: operation = "Créer une table de tags E/S"; break;
        }
        using (var access = portal.ExclusiveAccess("AutomationCompanion : " + operation))
        using (var transaction = access.Transaction(project, operation))
        {
            if (cpu.GetService<OnlineProvider>()?.State != OnlineState.Offline)
                throw new InvalidOperationException("L’écriture exige une CPU hors ligne.");
            object result;
            switch (request.operation)
            {
                case "connectProfinetDevice": result = ConnectExistingDevice(project, projectKey, cpu, request); break;
                case "repairDisconnectedEt200sp": result = RepairDisconnectedEt200sp(project, projectKey, plc, cpu, request); break;
                case "updatePlcTagComments": result = UpdatePlcTagComments(project, plc, request); break;
                case "importPlcTagCommentsFromExcel": result = ImportPlcTagCommentsFromExcel(project, plc, request); break;
                default: result = WriteExistingPlcTagTable(project, plc, request.plcTagTable); break;
            }
            transaction.CommitOnDispose();
            return result;
        }
    }

    private static (NetworkInterface Interface, Node Node) SelectEthernetInterface(
        IEnumerable<DeviceItem> items, string name, string label)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Indique le nom exact de l’interface " + label + ".");
        var matches = HardwareItems(items).Select(item => (Item: item, Network: item.GetService<NetworkInterface>()))
            .Where(item => item.Network != null)
            .SelectMany(item => item.Network.Nodes.Where(node => node.NodeType == NetType.Ethernet &&
                (node.Name == name || item.Item.Name == name)).Select(node => (item.Network, Node: node)))
            .ToArray();
        if (matches.Length != 1)
            throw new InvalidOperationException("Interface Ethernet " + label + " absente ou ambiguë : " + name);
        return matches[0];
    }

    private object ConnectExistingDevice(Project project, string projectKey, DeviceItem cpu, Request request)
    {
        var device = HardwareDevices(project).SingleOrDefault(item =>
            HardwareDeviceId(item.Device, item.Folders, projectKey) == request.objectId).Device;
        if (device == null)
            throw new InvalidOperationException("Appareil introuvable. Relance tia_list_devices.");
        return ConnectDevice(project, cpu, request, device);
    }

    private object ConnectDevice(Project project, DeviceItem cpu, Request request, Device device)
    {
        var controller = SelectEthernetInterface(new[] { cpu }, request.controllerInterface, "CPU");
        var target = SelectEthernetInterface(device.DeviceItems, request.deviceInterface, "appareil");
        var systems = controller.Interface.IoControllers.Select(item => item.IoSystem)
            .Where(item => item != null && item.Name == request.ioSystem).ToArray();
        if (systems.Length != 1)
            throw new InvalidOperationException("Système IO absent ou ambigu sur l’interface de la CPU.");
        var system = systems[0];
        var connectors = target.Interface.IoConnectors.ToArray();
        if (connectors.Length != 1)
            throw new InvalidOperationException($"L’interface {target.Node.Name} expose {connectors.Length} connecteur(s) IO, un seul est requis.");
        var connector = connectors[0];
        var subnet = controller.Node.ConnectedSubnet;
        if (subnet == null || target.Node.ConnectedSubnet?.Name != subnet.Name || system.Subnet?.Name != subnet.Name)
            throw new InvalidOperationException("Le contrôleur, le système IO et l’appareil doivent déjà partager le même sous-réseau.");
        var existing = connector.ConnectedToIoSystem;
        if (existing != null && (existing.Name != system.Name || existing.Number != system.Number))
            throw new InvalidOperationException("L’appareil est déjà raccordé à un autre système IO.");
        var addresses = HardwareItems(device.DeviceItems).SelectMany(item => item.Addresses)
            .Where(a => a.StartAddress >= 0 && a.Length > 0).ToArray();
        var starts = addresses.Select(a => a.StartAddress).ToArray();
        if (existing == null)
            connector.ConnectToIoSystem(system);
        var connected = connector.ConnectedToIoSystem;
        if (connected?.Name != system.Name || connected.Number != system.Number)
            throw new InvalidOperationException("Le système IO relu diffère de la cible.");
        if (!starts.SequenceEqual(addresses.Select(a => a.StartAddress)))
            throw new InvalidOperationException("Le raccordement a changé une plage d’E/S de l’appareil.");
        return new { project = project.Name, saved = false, device = device.Name, cpu = cpu.Name,
            controllerInterface = controller.Node.Name, deviceInterface = target.Node.Name,
            subnet = subnet.Name, ioSystem = connected.Name, ioSystemNumber = connected.Number,
            changed = existing == null };
    }

    private static readonly Regex PlcIoPattern = new Regex(@"^([IQ])(?:(\d{1,5})\.([0-7])|([BWD])(\d{1,5}))$",
        RegexOptions.CultureInvariant);
    private static readonly Dictionary<string, int> PlcIoTagWidths = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        { "Bool", 1 }, { "Byte", 8 }, { "Word", 16 }, { "Int", 16 }, { "UInt", 16 },
        { "DWord", 32 }, { "DInt", 32 }, { "UDInt", 32 }, { "Real", 32 }
    };

    private static (char Area, int Start, int Length)? PlcIoSpan(string address)
    {
        var match = PlcIoPattern.Match(NormalizeTagAddress(address) ?? "");
        if (!match.Success) return null;
        char area = match.Groups[1].Value[0];
        if (match.Groups[2].Success)
            return (area, int.Parse(match.Groups[2].Value) * 8 + int.Parse(match.Groups[3].Value), 1);
        int width = match.Groups[4].Value == "B" ? 8 : match.Groups[4].Value == "W" ? 16 : 32;
        return (area, int.Parse(match.Groups[5].Value) * 8, width);
    }

    private static bool Overlap((char Area, int Start, int Length) left, (char Area, int Start, int Length) right) =>
        left.Area == right.Area && left.Start < right.Start + right.Length && right.Start < left.Start + left.Length;

    private object WriteExistingPlcTagTable(Project project, PlcSoftware plc, PlcStationTagTable definition)
    {
        if (string.IsNullOrWhiteSpace(definition?.name) || definition.tags == null ||
            definition.tags.Length < 1 || definition.tags.Length > 200)
            throw new ArgumentException("Indique une table et 1 à 200 tags.");

        var table = plc.TagTableGroup.TagTables.Find(definition.name);
        if (table != null && table.Name != definition.name)
            throw new InvalidOperationException("La casse du nom de la table diffère de la table existante.");
        var existing = TagTables(plc, null, null).SelectMany(entry => entry.Table.Tags.Select(tag =>
            (entry.Table, Tag: tag, Span: PlcIoSpan(tag.LogicalAddress)))).ToArray();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var addresses = new List<(char Area, int Start, int Length)>();
        var pending = new List<PlcStationTag>();
        foreach (var tag in definition.tags)
        {
            if (string.IsNullOrWhiteSpace(tag?.name) || !names.Add(tag.name))
                throw new ArgumentException("Un nom de tag est vide ou en double.");
            var span = PlcIoSpan(tag.address);
            if (!span.HasValue || tag.dataType == null || !PlcIoTagWidths.TryGetValue(tag.dataType, out int width) ||
                width != span.Value.Length || span.Value.Start + width > 65536 * 8)
                throw new ArgumentException("Adresse E/S incompatible avec le type du tag " + tag.name + ".");
            if (addresses.Any(occupied => Overlap(occupied, span.Value)))
                throw new InvalidOperationException("Chevauchement d’adresses dans la demande pour " + tag.name + ".");
            addresses.Add(span.Value);
            var matches = existing.Where(item => string.Equals(item.Tag.Name, tag.name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length > 0)
            {
                if (matches.Length != 1 || !Equals(matches[0].Table, table) || matches[0].Tag.Name != tag.name ||
                    matches[0].Tag.DataTypeName != tag.dataType || matches[0].Span != span)
                    throw new InvalidOperationException("Nom de tag déjà utilisé avec une autre définition : " + tag.name + ".");
                continue;
            }
            if (existing.Any(item => item.Span.HasValue && Overlap(item.Span.Value, span.Value)))
                throw new InvalidOperationException("Adresse E/S déjà utilisée pour " + tag.name + " : " + tag.address + ".");
            pending.Add(tag);
        }
        bool created = table == null;
        if (created)
            table = plc.TagTableGroup.TagTables.Create(definition.name);
        if (table.Name != definition.name)
            throw new InvalidOperationException("Le nom de la table relue diffère.");
        foreach (var tag in pending)
            table.Tags.Create(tag.name, tag.dataType, tag.address);

        var tags = definition.tags.Select(item =>
        {
            var tag = table.Tags.Find(item.name);
            if (tag == null || tag.Name != item.name || tag.DataTypeName != item.dataType ||
                PlcIoSpan(tag.LogicalAddress) != PlcIoSpan(item.address))
                throw new InvalidOperationException("Le tag relu diffère de la demande : " + item.name);
            return new { tag.Name, tag.DataTypeName, tag.LogicalAddress };
        }).ToArray();
        return new { project = project.Name, saved = false, plc = plc.Name, table = table.Name,
            created, added = pending.Count, tags };
    }
}
