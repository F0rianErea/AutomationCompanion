using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.Online;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;
using Siemens.Engineering.SW.TechnologicalObjects;
using Siemens.Engineering.SW.TechnologicalObjects.Motion;
using Siemens.Engineering.SW.Types;
using Siemens.Engineering.SW.Units;

internal sealed partial class TiaReader : IDisposable
{
    private readonly JavaScriptSerializer json = new JavaScriptSerializer();
    private TiaPortal portal;
    private int attachedPid;

    public object Run(Request request)
    {
        switch (request.operation)
        {
            case "sessions":
                return new
                {
                    sessions = TiaPortal.GetProcesses().Select(p => new
                    {
                        pid = p.Id,
                        projectFile = p.ProjectPath?.Name,
                        mode = p.Mode.ToString()
                    }).ToArray()
                };
            case "doctor":
                return Doctor();
            case "inspectAml":
                return InspectAml(ReadAml(request.amlPath));
            case "openHeadlessProject":
                return OpenHeadlessProject(request);
            case "createHeadlessProject":
                return CreateHeadlessProject(request);
            case "closeHeadlessProject":
                return CloseHeadlessProject(request);
            case "alarmPlanUnlock":
                CheckAlarmPlanToken(request);
                ReleaseAlarmPlan();
                return new { released = true };
            case "alarmPlanLock":
            case "alarmPlanCheckpoint":
            case "alarmList":
            case "alarmApply":
            case "alarmBindings":
            case "hmiDevices":
            case "hmiConnections":
            case "hmiTables":
            case "hmiTags":
            case "hmiScreens":
            case "hmiReadScreen":
            case "hmiReadScript":
            case "hmiWriteScreen":
            case "hmiWriteTag":
            case "hmiWriteScript":
            case "listTagTables":
            case "listTags":
            case "listConstants":
            case "readBlockInterface":
            case "listWatchTables":
            case "readWatchTable":
            case "exportWatchTable":
            case "previewWatchTableImport":
            case "importWatchTable":
            case "createWatchTable":
            case "exportReview":
            case "plcs":
            case "objects":
            case "read":
            case "readDataBlock":
            case "technologyObjects":
            case "readTechnologyObject":
            case "compileSclBlock":
            case "crossReferences":
            case "listDevices":
            case "readDevice":
            case "exportAml":
            case "importAml":
            case "hardwareCatalog":
            case "previewPlcStation":
            case "createPlcStation":
            case "compilePlcStation":
            case "connectProfinetDevice":
            case "createPlcTagTable":
            case "updatePlcTagComments":
            case "importPlcTagCommentsFromExcel":
            case "repairDisconnectedEt200sp":
            case "findInCode":
            case "previewSclImport":
            case "backupSclBlockVci":
            case "createSclBlock":
            case "updateSclBlock":
                return UseProject(request);
            case "libraryObjects":
                Attach(request.pid);
                return LibraryInventory.List(portal, request);
            default:
                throw new ArgumentException("Opération inconnue.");
        }
    }

    private TiaPortalProcess Attach(int pid)
    {
        if (pid <= 0)
            throw new ArgumentException("Sélectionne un PID avec tia_list_sessions.");

        var process = TiaPortal.GetProcesses().SingleOrDefault(p => p.Id == pid);
        if (process == null)
        {
            if (attachedPid == pid) Detach();
            throw new InvalidOperationException("Instance TIA Portal V21 introuvable. Relance tia_list_sessions.");
        }

        if (portal == null || attachedPid != pid)
        {
            Detach();
            portal = pid == ownedPid ? ownedPortal : process.Attach();
            attachedPid = pid;
        }
        return process;
    }

    private object UseProject(Request request)
    {
        var process = Attach(request.pid);
        var projects = portal.Projects.ToArray();
        var selected = projects.Where(p => request.project == null || p.Name == request.project).ToArray();
        if (selected.Length != 1)
        {
            string names = string.Join(", ", projects.Select(p => p.Name));
            throw new InvalidOperationException(projects.Length == 0
                ? "Ouvre un projet dans TIA Portal."
                : "Indique un nom de projet unique. Projets ouverts : " + names);
        }

        var project = selected[0];
        string projectKey = ComputeHash(process.ProjectPath?.FullName ?? project.Name);
        if (request.operation.StartsWith("hmi", StringComparison.Ordinal))
            return UseHmi(project, process, projectKey, request);
        if (request.operation == "listDevices" || request.operation == "readDevice")
            return UseHardware(project, projectKey, request);
        if (request.operation == "exportAml" || request.operation == "importAml")
            return UseAml(project, process, projectKey, request);
        if (request.operation == "hardwareCatalog" || request.operation == "previewPlcStation" ||
            request.operation == "createPlcStation" || request.operation == "compilePlcStation")
            return UsePlcStation(project, process, projectKey, request);

        var plcEntries = FindPlcs(project).Select(entry => new
        {
            id = json.Serialize(new { project = project.Name, key = projectKey, path = entry.Path }),
            path = entry.Path,
            software = entry.Software,
            deviceItem = entry.DeviceItem
        });

        if (request.operation == "plcs")
        {
            return new
            {
                project = project.Name,
                plcs = plcEntries.Select(entry => new
                {
                    entry.id,
                    name = entry.software.Name,
                    path = entry.path,
                    units = Units(entry.software).Select(unit => unit.Name).ToArray()
                }).ToArray()
            };
        }

        var plc = plcEntries.SingleOrDefault(entry => entry.id == request.plc);
        if (plc == null)
            throw new InvalidOperationException("Automate introuvable dans ce projet. Relance tia_list_plcs.");

        if (request.operation == "connectProfinetDevice" || request.operation == "createPlcTagTable" ||
            request.operation == "repairDisconnectedEt200sp" || request.operation == "updatePlcTagComments" ||
            request.operation == "importPlcTagCommentsFromExcel")
            return UseExistingPlcWrite(project, process, projectKey, plc.software, plc.deviceItem, request);

        if (request.operation == "alarmPlanLock")
            return LockAlarmPlan(project, process, request);

        if (request.operation == "alarmPlanCheckpoint")
            return SaveRecoveredAlarm(project, plc.software, request);

        if (request.operation == "alarmList" || request.operation == "alarmApply")
            return AlarmTexts(project, plc.software, process, request);

        if (request.operation == "alarmBindings")
            return AlarmBindings(project.Name, plc.software, request);

        if (request.operation == "listTagTables" || request.operation == "listTags" || request.operation == "listConstants")
            return UseTags(project.Name, plc.software, request);

        if (request.operation == "readBlockInterface")
            return ReadBlockInterface(project.Name, plc.software, request);

        if (request.operation == "listWatchTables" || request.operation == "readWatchTable" ||
            request.operation == "exportWatchTable")
            return UseWatchTables(project.Name, plc.software, request);

        if (request.operation == "createWatchTable")
            return CreateWatchTable(project, plc.software, request);

        if (request.operation == "importWatchTable" || request.operation == "previewWatchTableImport")
            return ImportWatchTable(project, plc.software, request);

        if (request.operation == "exportReview")
            return ExportReview(project, plc.software, request);

        if (request.operation == "createSclBlock" || request.operation == "updateSclBlock")
            return WriteSclBlock(project, process.ProjectPath?.Directory, plc.software, plc.deviceItem, request);

        if (request.operation == "backupSclBlockVci")
            return BackupSclBlock(project, process.ProjectPath?.Directory, plc.software, request);

        if (request.operation == "compileSclBlock")
            return CompileSclBlock(project, plc.software, plc.deviceItem, request);

        if (request.operation == "crossReferences")
            return CrossReferences(project.Name, plc.software, request);

        if (request.operation == "findInCode")
            return FindInCode(project.Name, plc.software, request);

        if (request.operation == "previewSclImport")
            return PreviewSclImport(project.Name, plc.software, request);

        if (request.operation == "technologyObjects" || request.operation == "readTechnologyObject")
            return UseTechnologyObjects(project.Name, plc.software, request);

        if (request.operation == "read" || request.operation == "readDataBlock")
        {
            bool onlyDataBlocks = request.operation == "readDataBlock";
            var item = Objects(plc.software, "all", null, onlyDataBlocks ? "dataBlock" : null)
                .SingleOrDefault(entry => ObjectId(entry) == request.objectId);
            if (item == null)
                throw new InvalidOperationException(onlyDataBlocks
                    ? "DB conventionnel introuvable. Utilise tia_list_objects avec kind = dataBlock."
                    : "Bloc ou type introuvable. Relance tia_list_objects.");
            if (onlyDataBlocks && request.format == "members")
                return ReadDbMembers(item, request);
            return Export(item, request, onlyDataBlocks ? ExportOptions.WithDefaults : ExportOptions.None);
        }

        if (request.scope == "unit" && string.IsNullOrEmpty(request.unit))
            throw new ArgumentException("Indique le nom exact de la Software Unit dans unit.");
        if (request.scope != "unit" && request.unit != null)
            throw new ArgumentException("Utilise scope = unit avec le paramètre unit.");

        var page = Objects(plc.software, request.scope, request.unit, request.kind)
            .Where(item => request.search == null ||
                item.Name.IndexOf(request.search, StringComparison.OrdinalIgnoreCase) >= 0)
            .Skip(request.offset).Take(request.limit + 1).ToArray();

        return new
        {
            project = project.Name,
            offset = request.offset,
            nextOffset = page.Length > request.limit ? (int?)(request.offset + request.limit) : null,
            objects = page.Take(request.limit).Select(item => new { id = ObjectId(item), item = Describe(item) }).ToArray()
        };
    }

    private object UseTechnologyObjects(string project, PlcSoftware plc, Request request)
    {
        var objects = TechnologyObjects(plc.TechnologicalObjectGroup, Array.Empty<string>());
        if (request.operation == "technologyObjects")
        {
            var page = objects.Where(entry => Matches(entry.Object.Name, request.search))
                .Skip(request.offset).Take(request.limit + 1).ToArray();
            return new
            {
                project,
                offset = request.offset,
                nextOffset = page.Length > request.limit ? (int?)(request.offset + request.limit) : null,
                objects = page.Take(request.limit).Select(entry => new
                {
                    id = TechnologyObjectId(entry.Object, entry.Folders),
                    item = DescribeTechnologyObject(entry.Object, entry.Folders)
                }).ToArray()
            };
        }

        var selected = objects.SingleOrDefault(entry =>
            TechnologyObjectId(entry.Object, entry.Folders) == request.objectId);
        if (selected.Object == null)
            throw new InvalidOperationException("Objet technologique introuvable. Relance tia_list_technology_objects.");

        var technologyObject = selected.Object;
        var item = DescribeTechnologyObject(technologyObject, selected.Folders);
        if (request.format == "xml")
            return ExportContent(item, "xml", ".xml", request,
                file => technologyObject.Export(file, ExportOptions.WithDefaults));

        if (request.format == "connections")
        {
            var provider = technologyObject.GetService<AxisHardwareConnectionProvider>();
            if (provider == null)
                throw new InvalidOperationException("Cet objet ne fournit pas le service Openness de raccordement des axes.");
            var stations = new Dictionary<Device, HardwareStation>();
            return new
            {
                project,
                item,
                drive = DescribeConnection(provider.ActorInterface, stations),
                encoders = provider.SensorInterface.Select(connection => DescribeConnection(connection, stations)).ToArray()
            };
        }

        var parameters = technologyObject.Parameters
            .Select(parameter => (Parameter: parameter, Name: parameter.Name))
            .Where(entry => Matches(entry.Name, request.search))
            .Skip(request.offset).Take(request.limit + 1).ToArray();
        return new
        {
            project,
            item,
            offset = request.offset,
            nextOffset = parameters.Length > request.limit ? (int?)(request.offset + request.limit) : null,
            parameters = parameters.Take(request.limit)
                .Select(entry => ReadTechnologyParameter(entry.Parameter, entry.Name)).ToArray()
        };
    }

    private static bool Matches(string name, string search) =>
        search == null || name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;

    private string TechnologyObjectId(TechnologicalInstanceDB item, string[] folders) =>
        json.Serialize(new { Kind = "technologyObject", Folders = folders, Name = item.Name });

    private static object DescribeTechnologyObject(TechnologicalInstanceDB item, string[] folders) => new
    {
        name = item.Name,
        kind = "technologyObject",
        folders,
        type = item.OfSystemLibElement,
        version = item.OfSystemLibVersion?.ToString()
    };

    private static IEnumerable<(TechnologicalInstanceDB Object, string[] Folders)> TechnologyObjects(
        TechnologicalInstanceDBGroup group, string[] folders)
    {
        if (group == null) yield break;

        foreach (var item in group.TechnologicalObjects) yield return (item, folders);
        foreach (var child in group.Groups)
            foreach (var item in TechnologyObjects(child, Append(folders, child.Name))) yield return item;
    }

    private static object ReadTechnologyParameter(TechnologicalParameter parameter, string name)
    {
        try
        {
            var value = parameter.Value;
            // Keep the Siemens type visible and preserve numeric precision in JSON clients.
            return new
            {
                name,
                value = FormatTechnologyValue(value),
                valueType = value?.GetType().Name
            };
        }
        catch (EngineeringException error)
        {
            return new { name, error = error.Message };
        }
    }

    private static object FormatTechnologyValue(object value)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        if (value == null || value is bool) return value;
        if (value is double real) return real.ToString("R", culture);
        if (value is float single) return single.ToString("R", culture);
        return Convert.ToString(value, culture);
    }

    private static object DescribeConnection(AxisEncoderHardwareConnectionInterface connection,
        IDictionary<Device, HardwareStation> stations)
    {
        if (connection == null || !connection.IsConnected) return new { connected = false };

        var inputModule = connection.InputModule;
        var outputModule = connection.OutputModule;
        var inputOutputModule = connection.InputOutputModule;
        var hardware = HardwarePath(inputOutputModule ?? inputModule ?? outputModule);
        var inputAddress = connection.InputAddress;
        var outputAddress = connection.OutputAddress;
        return new
        {
            connected = true,
            inputModule = DeviceItemPath(inputModule),
            outputModule = DeviceItemPath(outputModule),
            inputOutputModule = DeviceItemPath(inputOutputModule),
            modulePath = hardware.Path,
            station = DescribeStation(GetHardwareStation(hardware.Device, stations)),
            inputAddress,
            outputAddress,
            inputLocation = BitAddressLocation(inputAddress),
            outputLocation = BitAddressLocation(outputAddress),
            sensorIndexInActorTelegram = connection.SensorIndexInActorTelegram
        };
    }

    private static object BitAddressLocation(int? address) => address >= 0
        ? new { byteAddress = address.Value / 8, bitOffset = address.Value % 8 }
        : null;

    private static string[] DeviceItemPath(DeviceItem item)
    {
        if (item == null) return null;
        var names = new List<string>();
        IEngineeringObject current = item;
        while (current is DeviceItem component)
        {
            names.Add(component.Name);
            current = component.Parent;
        }
        if (current is Device device) names.Add(device.Name);
        names.Reverse();
        return names.ToArray();
    }

    private static IEnumerable<(string[] Path, PlcSoftware Software, DeviceItem DeviceItem)> FindPlcs(Project project)
    {
        foreach (var device in project.Devices)
            foreach (var entry in FindPlcs(device.DeviceItems, new[] { device.Name }))
                yield return entry;

        foreach (var group in project.DeviceGroups)
            foreach (var entry in FindPlcs(group, Array.Empty<string>()))
                yield return entry;
    }

    private static IEnumerable<(string[] Path, PlcSoftware Software, DeviceItem DeviceItem)> FindPlcs(DeviceUserGroup group, string[] parent)
    {
        var path = Append(parent, group.Name);
        foreach (var device in group.Devices)
            foreach (var entry in FindPlcs(device.DeviceItems, Append(path, device.Name)))
                yield return entry;

        foreach (var child in group.Groups)
            foreach (var entry in FindPlcs(child, path))
                yield return entry;
    }

    private static IEnumerable<(string[] Path, PlcSoftware Software, DeviceItem DeviceItem)> FindPlcs(IEnumerable<DeviceItem> items, string[] parent)
    {
        foreach (var item in items)
        {
            var path = Append(parent, item.Name);
            if (item.GetService<SoftwareContainer>()?.Software is PlcSoftware software)
                yield return (path, software, item);

            foreach (var entry in FindPlcs(item.DeviceItems, path))
                yield return entry;
        }
    }

    private static IEnumerable<PlcUnit> Units(PlcSoftware plc)
    {
        var provider = plc.GetService<PlcUnitProvider>();
        if (provider == null) yield break;
        foreach (var unit in provider.UnitGroup.Units) yield return unit;
    }

    private object WriteSclBlock(Project project, DirectoryInfo projectDirectory, PlcSoftware plc, DeviceItem cpu, Request request)
    {
        if (!Program.WriteEnabled)
            throw new InvalidOperationException("Active l’écriture dans la configuration du serveur MCP.");

        bool update = request.operation == "updateSclBlock";
        string temp = MakeTempDirectory();
        try
        {
            string sourceName = "Codex_" + Guid.NewGuid().ToString("N") + ".scl";
            string sourceFile = Path.Combine(temp, sourceName);
            File.WriteAllText(sourceFile, request.source, new UTF8Encoding(true));

            using (var access = portal.ExclusiveAccess("Codex — import d’une source SCL"))
            {
                var online = cpu.GetService<OnlineProvider>();
                if (online == null || online.State != OnlineState.Offline)
                    throw new InvalidOperationException("L’écriture SCL exige un CPU hors ligne dans TIA Portal.");

                var target = update ? FindSclTarget(plc, request.objectId) : null;
                string unitName = update ? target.Unit : request.unit;
                string[] folders = (update ? target.Folders : request.folders) ?? Array.Empty<string>();
                string name = update ? target.Name : request.name;
                var destination = ResolveSclDestination(plc, unitName, folders);
                var sources = destination.Sources;
                if (!update && ExistingSclName(destination.Root, sources, unitName, name) != null)
                    throw new InvalidOperationException("Ce nom de bloc existe déjà dans le périmètre choisi.");

                int? previousNumber = null;
                string previousType = null;
                object backup = null;
                if (update)
                {
                    var previousSource = new FileInfo(Path.Combine(temp, "previous.scl"));
                    GenerateSource(target, previousSource);
                    var currentSha256 = ComputeHash(File.ReadAllText(previousSource.FullName, Encoding.UTF8));
                    if (!string.Equals(currentSha256, request.expectedSha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("La source du bloc a changé. Relis-la avec tia_read_object (format = source).");
                    previousNumber = target.Block.Number;
                    previousType = target.Block.GetType().Name;
                    backup = ExportSclBackup(project, projectDirectory, target, request.workspaceName, currentSha256);
                }

                string action = update ? "mettre à jour " : "créer ";
                using (var transaction = access.Transaction(project, "Codex — " + action + name))
                {
                    var source = sources.ExternalSources.CreateFromFile(sourceName, sourceFile);
                    var generated = destination.Folder == null
                        ? source.GenerateBlocksFromSource(GenerateBlockOption.None)
                        : source.GenerateBlocksFromSource(destination.Folder, GenerateBlockOption.None);
                    if (generated.Count != 1 || !(generated[0] is PlcBlock block) ||
                        !IsSclFunction(block) || block.Name != name ||
                        !block.Equals(destination.Current.Blocks.Find(name)) ||
                        (update && (block.Number != previousNumber || block.GetType().Name != previousType)))
                        throw new InvalidOperationException("Le bloc généré ne correspond pas au FB ou FC SCL attendu dans le dossier choisi.");

                    source.Delete();
                    var item = new PlcObject(block, sources, unitName, folders);
                    var result = new { project = project.Name, id = ObjectId(item), item = Describe(item),
                        number = block.Number, isConsistent = block.IsConsistent, backup };
                    transaction.CommitOnDispose();
                    return result;
                }
            }
        }
        finally
        {
            DeleteTempDirectory(temp);
        }
    }

    private static bool IsSclFunction(PlcBlock block) =>
        (block.GetType().Name == "FB" || block.GetType().Name == "FC") &&
        block.ProgrammingLanguage.ToString() == "SCL";

    private static IEnumerable<PlcObject> Objects(PlcSoftware plc, string scope, string unitName, string kind)
    {
        if (scope != "unit")
        {
            foreach (var item in Objects(plc.BlockGroup, plc.TypeGroup, plc.ExternalSourceGroup, null, kind))
                yield return item;
        }
        if (scope == "main") yield break;

        var units = Units(plc).Where(unit => unitName == null || unit.Name == unitName).ToArray();
        if (unitName != null && units.Length == 0)
            throw new InvalidOperationException("Software Unit introuvable sur cet automate.");

        foreach (var unit in units)
            foreach (var item in Objects(unit.BlockGroup, unit.TypeGroup, unit.ExternalSourceGroup, unit.Name, kind))
                yield return item;
    }

    private static IEnumerable<PlcObject> Objects(PlcBlockGroup blocks, PlcTypeGroup types,
        PlcExternalSourceSystemGroup sources, string unit, string kind)
    {
        var root = Array.Empty<string>();
        if (kind != "type")
            foreach (var item in Blocks(blocks, sources, unit, root))
                if (kind != "dataBlock" || item.Block is DataBlock) yield return item;
        if (kind == null || kind == "type")
            foreach (var item in Types(types, sources, unit, root)) yield return item;
    }

    private static IEnumerable<PlcObject> Blocks(PlcBlockGroup group, PlcExternalSourceSystemGroup sources,
        string unit, string[] folders)
    {
        foreach (var block in group.Blocks) yield return new PlcObject(block, sources, unit, folders);
        foreach (var child in group.Groups)
            foreach (var item in Blocks(child, sources, unit, Append(folders, child.Name))) yield return item;
    }

    private static IEnumerable<PlcObject> Types(PlcTypeGroup group, PlcExternalSourceSystemGroup sources,
        string unit, string[] folders)
    {
        foreach (var type in group.Types) yield return new PlcObject(type, sources, unit, folders);
        foreach (var child in group.Groups)
            foreach (var item in Types(child, sources, unit, Append(folders, child.Name))) yield return item;
    }

    private static string[] Append(string[] parent, string name) => parent.Concat(new[] { name }).ToArray();

    private string ObjectId(PlcObject item) => json.Serialize(new { item.Kind, item.Unit, item.Folders, item.Name });

    private static object Describe(PlcObject item) => new
    {
        name = item.Name,
        kind = item.Kind,
        blockType = item.Block?.GetType().Name,
        number = (item.Block as DataBlock)?.Number,
        language = item.Block?.ProgrammingLanguage.ToString(),
        unit = item.Unit,
        folders = item.Folders
    };

    private static object Export(PlcObject item, Request request, ExportOptions options)
    {
        string language = item.Block?.ProgrammingLanguage.ToString();
        bool supportsSource = item.Type != null || item.Block is DataBlock ||
            language == "SCL" || language == "STL";
        if (request.format == "source" && !supportsSource)
            throw new InvalidOperationException("Ce langage ne dispose pas de source texte. Utilise format = xml.");

        bool useSource = request.format == "source" || (request.format == "auto" && supportsSource);
        string format = useSource ? "source" : "xml";
        string extension = useSource
            ? (item.Type != null ? ".udt" : item.Block is DataBlock ? ".db" : language == "STL" ? ".awl" : ".scl")
            : ".xml";

        return ExportContent(Describe(item), format, extension, request, file =>
        {
            if (useSource)
            {
                GenerateSource(item, file);
            }
            else if (item.Type != null)
            {
                item.Type.Export(file, options);
            }
            else
            {
                item.Block.Export(file, options);
            }
        });
    }

    private static void GenerateSource(PlcObject item, FileInfo file)
    {
        IGenerateSource element = item.Type != null ? (IGenerateSource)item.Type : (IGenerateSource)item.Block;
        item.Sources.GenerateSource(new[] { element }, file, GenerateOptions.None);
    }

    private static object ExportContent(object item, string format, string extension, Request request,
        Action<FileInfo> export)
    {
        string temp = MakeTempDirectory();
        try
        {
            var file = new FileInfo(Path.Combine(temp, "export" + extension));
            export(file);
            file.Refresh();
            if (file.Length > 8 * 1024 * 1024)
                throw new InvalidOperationException("Export supérieur à 8 Mio. Sélectionne un objet plus petit.");

            string source = File.ReadAllText(file.FullName, Encoding.UTF8);
            int offset = request.offset;
            if (offset > source.Length || (offset < source.Length && char.IsLowSurrogate(source[offset])))
                throw new ArgumentException("Offset invalide. Reprends au nextOffset de l’appel précédent.");

            int end = offset + Math.Min(request.length, source.Length - offset);
            if (end < source.Length && char.IsLowSurrogate(source[end])) end--;

            return new
            {
                meta = new
                {
                    item,
                    format,
                    extension,
                    offset,
                    nextOffset = end < source.Length ? (int?)end : null,
                    totalLength = source.Length,
                    sha256 = ComputeHash(source)
                },
                content = source.Substring(offset, end - offset)
            };
        }
        finally
        {
            DeleteTempDirectory(temp);
        }
    }

    private static string MakeTempDirectory() =>
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "tia-openness-" + Guid.NewGuid().ToString("N"))).FullName;

    private static void DeleteTempDirectory(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (IOException error) { Console.Error.WriteLine(error.Message); }
        catch (UnauthorizedAccessException error) { Console.Error.WriteLine(error.Message); }
    }

    private static string ComputeHash(string value)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "");
    }

    public void Dispose()
    {
        try
        {
            ReleaseAlarmPlan();
            Detach();
        }
        finally
        {
            var instance = ownedPortal;
            ownedPortal = null;
            ownedPid = 0;
            ownedSessionId = null;
            instance?.Dispose();
        }
    }

    private sealed class PlcObject
    {
        public PlcBlock Block { get; }
        public PlcType Type { get; }
        public PlcExternalSourceSystemGroup Sources { get; }
        public string Unit { get; }
        public string[] Folders { get; }
        public string Name => Block?.Name ?? Type.Name;
        public string Kind => Block == null ? "type" : "block";

        public PlcObject(PlcBlock block, PlcExternalSourceSystemGroup sources, string unit, string[] folders)
            : this(sources, unit, folders) { Block = block; }

        public PlcObject(PlcType type, PlcExternalSourceSystemGroup sources, string unit, string[] folders)
            : this(sources, unit, folders) { Type = type; }

        private PlcObject(PlcExternalSourceSystemGroup sources, string unit, string[] folders)
        {
            Sources = sources;
            Unit = unit;
            Folders = folders;
        }
    }
}
