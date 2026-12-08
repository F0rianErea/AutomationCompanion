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
using Siemens.Engineering.SW.Types;
using Siemens.Engineering.SW.Units;

internal sealed class TiaReader : IDisposable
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
            case "plcs":
            case "objects":
            case "read":
            case "createSclBlock":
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
            if (attachedPid == pid) Dispose();
            throw new InvalidOperationException("Instance TIA Portal V21 introuvable. Relance tia_list_sessions.");
        }

        if (portal == null || attachedPid != pid)
        {
            Dispose();
            portal = process.Attach();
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

        if (request.operation == "createSclBlock")
            return CreateSclBlock(project, plc.software, plc.deviceItem, request);

        if (request.operation == "read")
        {
            var item = Objects(plc.software, "all", null, null)
                .SingleOrDefault(entry => ObjectId(entry) == request.objectId);
            if (item == null)
                throw new InvalidOperationException("Bloc ou type introuvable. Relance tia_list_objects.");
            return Export(item, request);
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

    private object CreateSclBlock(Project project, PlcSoftware plc, DeviceItem cpu, Request request)
    {
        if (Environment.GetEnvironmentVariable("TIA_OPENNESS_WRITE") != "1")
            throw new InvalidOperationException("Active l’écriture dans la configuration du serveur MCP.");

        string temp = MakeTempDirectory();
        try
        {
            string sourceName = "Codex_" + Guid.NewGuid().ToString("N") + ".scl";
            string sourceFile = Path.Combine(temp, sourceName);
            File.WriteAllText(sourceFile, request.source, new UTF8Encoding(true));

            using (var access = portal.ExclusiveAccess("Codex — création d’un bloc SCL"))
            {
                var online = cpu.GetService<OnlineProvider>();
                if (online == null || online.State != OnlineState.Offline)
                    throw new InvalidOperationException("La création exige un CPU hors ligne dans TIA Portal.");

                var unit = request.unit == null ? null :
                    Units(plc).SingleOrDefault(candidate => candidate.Name == request.unit);
                if (request.unit != null && unit == null)
                    throw new InvalidOperationException("Software Unit introuvable sur cet automate.");

                PlcBlockGroup root = unit == null ? plc.BlockGroup : unit.BlockGroup;
                PlcExternalSourceSystemGroup sources = unit == null ? plc.ExternalSourceGroup : unit.ExternalSourceGroup;
                if (Blocks(root, sources, request.unit, Array.Empty<string>()).Any(item =>
                    string.Equals(item.Name, request.name, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("Ce nom de bloc existe déjà dans le périmètre choisi.");

                PlcBlockUserGroup folder = null;
                PlcBlockGroup current = root;
                foreach (var segment in request.folders ?? Array.Empty<string>())
                {
                    folder = current.Groups.Find(segment);
                    if (folder == null)
                        throw new InvalidOperationException("Sous-dossier de blocs introuvable : " + segment);
                    current = folder;
                }

                using (var transaction = access.Transaction(project, "Codex — créer " + request.name))
                {
                    var source = sources.ExternalSources.CreateFromFile(sourceName, sourceFile);
                    var generated = folder == null
                        ? source.GenerateBlocksFromSource(GenerateBlockOption.None)
                        : source.GenerateBlocksFromSource(folder, GenerateBlockOption.None);
                    if (generated.Count != 1 || !(generated[0] is PlcBlock block) ||
                        (block.GetType().Name != "FB" && block.GetType().Name != "FC") ||
                        block.Name != request.name || block.ProgrammingLanguage.ToString() != "SCL" ||
                        current.Blocks.Find(request.name) == null)
                        throw new InvalidOperationException("TIA n’a pas créé le FB ou FC SCL attendu dans le dossier choisi.");

                    source.Delete();
                    var item = new PlcObject(block, sources, request.unit, request.folders ?? Array.Empty<string>());
                    var result = new { project = project.Name, id = ObjectId(item), item = Describe(item) };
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
            foreach (var item in Blocks(blocks, sources, unit, root)) yield return item;
        if (kind != "block")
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
        language = item.Block?.ProgrammingLanguage.ToString(),
        unit = item.Unit,
        folders = item.Folders
    };

    private static object Export(PlcObject item, Request request)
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

        string temp = MakeTempDirectory();
        try
        {
            var file = new FileInfo(Path.Combine(temp, "export" + extension));
            if (useSource)
            {
                IGenerateSource element = item.Type != null ? (IGenerateSource)item.Type : (IGenerateSource)item.Block;
                item.Sources.GenerateSource(new[] { element }, file, GenerateOptions.None);
            }
            else if (item.Type != null)
            {
                item.Type.Export(file, ExportOptions.None);
            }
            else
            {
                item.Block.Export(file, ExportOptions.None);
            }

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
                    item = Describe(item),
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
        var previous = portal;
        portal = null;
        attachedPid = 0;
        previous?.Dispose();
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
