using System;
using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.HW.HardwareCatalog;
using Siemens.Engineering.Online;
using Siemens.Engineering.SW;

public sealed class PlcStationPlan
{
    public string stationName { get; set; }
    public string cpuName { get; set; }
    public string cpuTypeIdentifier { get; set; }
    public PlcStationModule[] modules { get; set; }
    public PlcStationNetwork network { get; set; }
    public PlcStationTagTable[] tagTables { get; set; }
}

public sealed class PlcStationModule
{
    public string name { get; set; }
    public string typeIdentifier { get; set; }
    public string containerName { get; set; }
    public int slot { get; set; }
    public int? inputStartByte { get; set; }
    public int? outputStartByte { get; set; }
}

public sealed class PlcStationNetwork
{
    public string interfaceName { get; set; }
    public string subnet { get; set; }
    public string address { get; set; }
    public string mask { get; set; }
    public string ioSystem { get; set; }
}

public sealed class PlcStationTagTable
{
    public string name { get; set; }
    public PlcStationTag[] tags { get; set; }
}

public sealed class PlcStationTag
{
    public string name { get; set; }
    public string dataType { get; set; }
    public string address { get; set; }
}

internal sealed partial class TiaReader
{
    private object UsePlcStation(Project project, TiaPortalProcess process, string projectKey, Request request)
    {
        if (request.operation == "compilePlcStation")
            return CompilePlcStation(project, process, projectKey, request);
        var catalog = portal.HardwareCatalog;
        if (request.operation == "hardwareCatalog")
        {
            var matches = request.source == null
                ? catalog.Find(request.search)
                : catalog.Find(request.search, request.source);
            return CatalogPage(project.Name, request, matches, entry => new
            {
                entry.TypeName, entry.TypeIdentifier, entry.Version, entry.ArticleNumber, entry.CatalogPath
            });
        }

        var plan = request.configuration ?? throw new ArgumentException("Indique la configuration de la station.");
        var digest = ComputeHash(json.Serialize(new { projectKey, configuration = plan }));
        if (request.operation == "previewPlcStation")
        {
            var issues = InspectPlcStation(project, catalog, plan);
            return new { project = project.Name, configuration = plan, sha256 = digest, ready = issues.Length == 0,
                issues, checksOnCreate = new[] { "Type de CPU", "Compatibilité des emplacements", "Adresses réelles des modules", "Interface Ethernet", "Création des tags" } };
        }

        RequireHardwareWriteCopy(process, request);
        if (!string.Equals(request.expectedSha256, digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("La configuration ou le projet a changé depuis l’aperçu.");
        using (var access = portal.ExclusiveAccess("AutomationCompanion : créer la station PLC"))
        using (var transaction = access.Transaction(project, "Créer la station PLC"))
        {
            var issues = InspectPlcStation(project, catalog, plan);
            if (issues.Length > 0) throw new InvalidOperationException(string.Join(" | ", issues));
            var station = project.Devices.CreateWithItem(plan.cpuTypeIdentifier, plan.cpuName, plan.stationName);
            var processors = FindPlcs(station.DeviceItems, new[] { station.Name }).ToArray();
            if (station.Name != plan.stationName || processors.Length != 1)
                throw new InvalidOperationException("La configuration ne correspond pas à une nouvelle station avec un CPU PLC unique.");
            var processor = processors[0];
            if (processor.DeviceItem.Name != plan.cpuName)
                throw new InvalidOperationException("Le nom du CPU relu diffère du nom demandé.");
            var modules = PlugStationModules(station, processor.DeviceItem, plan.modules ?? Array.Empty<PlcStationModule>());
            var network = plan.network == null ? null : ConfigureStationNetwork(project, processor.DeviceItem, plan.network);
            var tags = CreateStationTags(processor.Software, plan.tagTables ?? Array.Empty<PlcStationTagTable>());
            var deviceId = HardwareDeviceId(station, Array.Empty<string>(), projectKey);
            var plcId = json.Serialize(new { project = project.Name, key = projectKey, path = processor.Path });
            transaction.CommitOnDispose();
            return new { project = project.Name, saved = false, deviceId, plcId, station = station.Name,
                cpu = processor.DeviceItem.Name, modules, network, tags };
        }
    }

    private object CompilePlcStation(Project project, TiaPortalProcess process, string projectKey, Request request)
    {
        RequireHardwareWriteCopy(process, request);
        using (portal.ExclusiveAccess("AutomationCompanion : compiler la station PLC"))
        {
            var station = HardwareDevices(project).SingleOrDefault(item =>
                HardwareDeviceId(item.Device, item.Folders, projectKey) == request.objectId).Device;
            if (station == null) throw new InvalidOperationException("Station introuvable. Relance tia_list_devices.");
            var processors = FindPlcs(station.DeviceItems, new[] { station.Name }).ToArray();
            if (processors.Length != 1)
                throw new InvalidOperationException("Sélectionne une station contenant un seul CPU PLC.");
            var processor = processors[0];
            if (processor.DeviceItem.GetService<OnlineProvider>()?.State != OnlineState.Offline)
                throw new InvalidOperationException("La compilation exige un CPU hors ligne.");
            var hardware = station.GetService<ICompilable>() ??
                throw new InvalidOperationException("Service de compilation matérielle indisponible.");
            var software = processor.Software.GetService<ICompilable>() ??
                throw new InvalidOperationException("Service de compilation du programme indisponible.");
            var hardwareResult = hardware.Compile();
            var softwareResult = hardwareResult.State != CompilerResultState.Error && hardwareResult.ErrorCount == 0
                ? software.Compile() : null;
            return new { project = project.Name, station = station.Name, saved = false,
                hardware = DescribeStationCompilation(hardwareResult), software = DescribeStationCompilation(softwareResult) };
        }
    }

    private static object DescribeStationCompilation(CompilerResult result)
    {
        if (result == null) return null;
        var messages = CompilerMessages(result.Messages).Take(101).ToArray();
        return new
        {
            succeeded = result.State != CompilerResultState.Error && result.ErrorCount == 0,
            state = result.State.ToString(), errorCount = result.ErrorCount, warningCount = result.WarningCount,
            messagesTruncated = messages.Length > 100,
            messages = messages.Take(100).Select(message => new
            {
                path = message.Path, state = message.State.ToString(), description = message.Description
            }).ToArray()
        };
    }

    private static string[] InspectPlcStation(Project project, HardwareCatalog catalog, PlcStationPlan plan)
    {
        var issues = new List<string>();
        if (HardwareDevices(project).Any(item => string.Equals(item.Device.Name, plan.stationName, StringComparison.OrdinalIgnoreCase)))
            issues.Add("Le nom de station est déjà utilisé : " + plan.stationName);
        foreach (var id in new[] { plan.cpuTypeIdentifier }.Concat(
            (plan.modules ?? Array.Empty<PlcStationModule>()).Select(module => module.typeIdentifier))
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string query = id.Substring(id.IndexOf(':') + 1).Split('/')[0];
            if (!catalog.Find(query).Any(entry => string.Equals(entry.TypeIdentifier, id, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(entry.TypeIdentifierNormalized, id, StringComparison.OrdinalIgnoreCase)))
                issues.Add("Référence ou version absente du catalogue Openness : " + id);
        }
        if (plan.network != null)
        {
            var subnet = project.Subnets.Find(plan.network.subnet);
            if (subnet != null && subnet.NetType != NetType.Ethernet)
                issues.Add("Le sous-réseau existe avec un autre type : " + subnet.Name);
            if (subnet != null && subnet.Nodes.Any(node => Equals(node.GetAttribute("Address"), plan.network.address)))
                issues.Add("Une interface utilise déjà cette adresse IP sur le sous-réseau : " + plan.network.address);
        }
        return issues.ToArray();
    }

    private static object[] PlugStationModules(Device station, DeviceItem cpu, PlcStationModule[] modules)
    {
        if (modules.Length == 0) return Array.Empty<object>();
        var containers = new HardwareObject[] { station, cpu.Parent as HardwareObject }
            .Concat(station.DeviceItems).Where(item => item != null).Distinct().ToArray();
        return modules.OrderBy(module => module.slot).Select(module =>
        {
            var candidates = containers.Where(item => module.containerName == null || item.Name == module.containerName)
                .Where(item => item.GetPlugLocations().Any(location => location.PositionNumber == module.slot))
                .Where(item => item.CanPlugNew(module.typeIdentifier, module.name, module.slot)).ToArray();
            if (candidates.Length != 1)
                throw new InvalidOperationException(candidates.Length == 0
                    ? $"Aucun conteneur compatible pour {module.name} à l’emplacement {module.slot}."
                    : $"Précise le conteneur de {module.name} parmi : {string.Join(", ", candidates.Select(item => item.Name))}.");
            var rack = candidates[0];
            var item = rack.PlugNew(module.typeIdentifier, module.name, module.slot);
            if (item.Name != module.name || item.PositionNumber != module.slot)
                throw new InvalidOperationException("Le nom ou l’emplacement du module relu diffère : " + module.name);
            var addresses = HardwareItems(new[] { item }).SelectMany(part => part.Addresses).Distinct().ToArray();
            SetModuleAddress(addresses, "Input", module.inputStartByte, module.name);
            SetModuleAddress(addresses, "Output", module.outputStartByte, module.name);
            return new { item.Name, item.TypeIdentifier, item.PositionNumber, containerName = rack.Name, addresses = addresses.Select(address => new
            {
                direction = address.IoType.ToString(), address.StartAddress, lengthBits = address.Length
            }).ToArray() };
        }).ToArray();
    }

    private static void SetModuleAddress(Address[] addresses, string direction, int? start, string name)
    {
        if (!start.HasValue) return;
        var candidates = addresses.Where(address => address.IoType.ToString() == direction).ToArray();
        if (candidates.Length != 1)
            throw new InvalidOperationException($"Le module {name} doit exposer une seule plage {direction} pour fixer son adresse.");
        candidates[0].StartAddress = start.Value;
        if (candidates[0].StartAddress != start.Value)
            throw new InvalidOperationException("L’adresse relue diffère de l’adresse demandée : " + name);
    }

    private static object ConfigureStationNetwork(Project project, DeviceItem cpu, PlcStationNetwork plan)
    {
        var candidates = HardwareItems(new[] { cpu })
            .Select(item => (Item: item, Interface: item.GetService<NetworkInterface>()))
            .Where(item => item.Interface != null)
            .SelectMany(item => item.Interface.Nodes.Where(node => node.NodeType == NetType.Ethernet)
                .Select(node => (item.Item, item.Interface, Node: node))).ToArray();
        var selected = candidates.Where(candidate => plan.interfaceName == null ||
            candidate.Item.Name == plan.interfaceName || candidate.Node.Name == plan.interfaceName).ToArray();
        if (selected.Length != 1)
            throw new InvalidOperationException("Sélectionne une interface Ethernet unique parmi : " +
                string.Join(", ", candidates.Select(item => item.Item.Name + " / " + item.Node.Name)));
        var target = selected[0];
        var subnet = project.Subnets.Find(plan.subnet) ?? project.Subnets.Create("System:Subnet.Ethernet", plan.subnet);
        target.Node.ConnectToSubnet(subnet);
        target.Node.SetAttribute("SubnetMask", plan.mask);
        target.Node.SetAttribute("Address", plan.address);
        if (target.Node.ConnectedSubnet?.Name != plan.subnet || !Equals(target.Node.GetAttribute("Address"), plan.address) ||
            !Equals(target.Node.GetAttribute("SubnetMask"), plan.mask))
            throw new InvalidOperationException("La configuration Ethernet relue diffère.");
        if (plan.ioSystem != null)
        {
            var controllers = target.Interface.IoControllers.ToArray();
            if (controllers.Length != 1)
                throw new InvalidOperationException("L’interface ne fournit pas un contrôleur PROFINET IO unique.");
            var system = controllers[0].CreateIoSystem(plan.ioSystem);
            if (system.Name != plan.ioSystem)
                throw new InvalidOperationException("Le nom du système PROFINET IO relu diffère.");
        }
        return new { interfaceName = target.Item.Name, plan.subnet, plan.address, plan.mask, plan.ioSystem };
    }

    private static object[] CreateStationTags(PlcSoftware plc, PlcStationTagTable[] tables)
    {
        return tables.Select(definition =>
        {
            var table = plc.TagTableGroup.TagTables.Create(definition.name);
            if (table.Name != definition.name)
                throw new InvalidOperationException("Le nom de table relu diffère : " + definition.name);
            return new { table.Name, tags = definition.tags.Select(definitionTag =>
            {
                var tag = table.Tags.Create(definitionTag.name, definitionTag.dataType, definitionTag.address);
                if (tag.Name != definitionTag.name || tag.LogicalAddress != definitionTag.address)
                    throw new InvalidOperationException("Le nom ou l’adresse du tag relu diffère : " + definitionTag.name);
                return new { tag.Name, tag.DataTypeName, tag.LogicalAddress };
            }).ToArray() };
        }).ToArray();
    }
}
