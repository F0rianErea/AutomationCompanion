using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.WatchAndForceTables;

internal sealed partial class TiaReader
{
    private static IEnumerable<(PlcWatchTable Table, string[] Folders)> WatchTables(
        PlcWatchAndForceTableGroup group, string[] folders)
    {
        foreach (var table in group.WatchTables) yield return (table, folders);
        foreach (var child in group.Groups)
            foreach (var table in WatchTables(child, Append(folders, child.Name)))
                yield return table;
    }

    private string WatchTableId(PlcWatchTable table, string[] folders) =>
        json.Serialize(new { Kind = "watchTable", Folders = folders, Name = table.Name });

    private object UseWatchTables(string project, PlcSoftware plc, Request request)
    {
        var tables = WatchTables(plc.WatchAndForceTableGroup, Array.Empty<string>());
        if (request.operation == "listWatchTables")
            return CatalogPage(project, request, tables.Where(item => Matches(item.Table.Name, request.search)),
                item => new
                {
                    id = WatchTableId(item.Table, item.Folders), name = item.Table.Name, folders = item.Folders,
                    isConsistent = item.Table.IsConsistent, entryCount = item.Table.Entries.Count
                });

        var selected = tables.SingleOrDefault(item => WatchTableId(item.Table, item.Folders) == request.objectId);
        if (selected.Table == null)
            throw new InvalidOperationException("Table de visualisation introuvable. Relance tia_list_watch_tables.");

        if (request.operation == "readWatchTable")
            return CatalogPage(project, request, selected.Table.Entries,
                entry => entry is PlcWatchTableEntry watch ? (object)new
                {
                    kind = "variable", name = watch.Name, address = watch.Address,
                    displayFormat = watch.DisplayFormat.ToString(),
                    monitorTrigger = watch.MonitorTrigger.ToString()
                } : new { kind = "comment" });

        if (request.outputPath != null)
            return ExportWatchFile(selected.Table, request.outputPath);

        return ExportContent(new { name = selected.Table.Name, folders = selected.Folders }, "xml", ".xml",
            request, file => selected.Table.Export(file, ExportOptions.None));
    }

    private static object ExportWatchFile(PlcWatchTable table, string path)
    {
        var destination = new FileInfo(RequireAbsolutePath(path));
        if (!destination.Extension.Equals(".xml", StringComparison.OrdinalIgnoreCase) ||
            !destination.Directory.Exists)
            throw new ArgumentException("Indique un nouveau fichier .xml sous un dossier existant.");
        if (destination.Exists || Directory.Exists(destination.FullName))
            throw new InvalidOperationException("La destination existe déjà.");

        var staging = new FileInfo(Path.Combine(destination.DirectoryName, ".tia-watch-" + Guid.NewGuid().ToString("N") + ".xml"));
        try
        {
            table.Export(staging, ExportOptions.None);
            string sha256 = FileSha256(staging.FullName);
            File.Move(staging.FullName, destination.FullName);
            return new { name = table.Name, file = destination.FullName, sha256 };
        }
        finally
        {
            if (File.Exists(staging.FullName)) File.Delete(staging.FullName);
        }
    }

    private static PlcWatchTableComposition ResolveWatchFolder(PlcSoftware plc, string[] folders)
    {
        var destination = (PlcWatchAndForceTableGroup)plc.WatchAndForceTableGroup;
        foreach (string folder in folders)
        {
            destination = destination.Groups.Find(folder);
            if (destination == null)
                throw new InvalidOperationException("Dossier de visualisation introuvable : " + folder);
        }
        return destination.WatchTables;
    }

    private object CreateWatchTable(Project project, PlcSoftware plc, Request request)
    {
        var folders = request.folders ?? Array.Empty<string>();
        var tables = ResolveWatchFolder(plc, folders);
        string name = request.name;
        using (var access = portal.ExclusiveAccess("AutomationCompanion : créer la table " + name))
        using (var transaction = access.Transaction(project, "Créer la table " + name))
        {
            RequireNewWatchTable(tables, name);
            var table = tables.Create(name);
            if (table.Name != name)
                throw new InvalidOperationException("Le nom de la table créée diffère du nom demandé.");
            var result = DescribeWatchChange(project, table, folders, "create");
            transaction.CommitOnDispose();
            return result;
        }
    }

    private object DescribeWatchChange(Project project, PlcWatchTable table, string[] folders, string action) =>
        new { project = project.Name, action, name = table.Name, id = WatchTableId(table, folders), saved = false };

    private static void RequireNewWatchTable(PlcWatchTableComposition tables, string name)
    {
        if (tables.Find(name) != null)
            throw new InvalidOperationException("Une table de ce nom existe déjà dans le dossier cible.");
    }

    private object ImportWatchTable(Project project, PlcSoftware plc, Request request)
    {
        var source = new FileInfo(RequireAbsolutePath(request.filePath));
        if (!source.Exists || !source.Extension.Equals(".xml", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Indique un fichier XML SimaticML de table de visualisation.");

        var folders = request.folders ?? Array.Empty<string>();
        var tables = ResolveWatchFolder(plc, folders);

        string temp = MakeTempDirectory();
        try
        {
            var input = new FileInfo(Path.Combine(temp, "WatchTable.xml"));
            // Validate and import the same bytes, independently of changes to the caller's file.
            using (var stream = source.OpenRead())
            {
                if (stream.Length > MaxSearchSourceBytes)
                    throw new InvalidOperationException("Le XML de visualisation dépasse 8 Mio.");
                using (var copy = input.Create()) stream.CopyTo(copy);
            }
            var doc = ReadEngineeringXml(input, MaxSearchSourceBytes);
            var roots = doc.Root?.Elements()
                .Where(element => element.Name.LocalName != "Engineering" && element.Name.LocalName != "DocumentInfo")
                .ToArray() ?? Array.Empty<XElement>();
            if (doc.Root?.Name.LocalName != "Document" || roots.Length != 1 ||
                !IsWatchTableElement(roots[0]))
                throw new ArgumentException("Le fichier doit contenir exactement une table de visualisation SimaticML.");

            string name = roots[0].Elements().SingleOrDefault(e => e.Name.LocalName == "AttributeList")?
                .Elements().SingleOrDefault(e => e.Name.LocalName == "Name")?.Value;
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("Le XML ne donne pas de nom de table.");
            if (request.operation == "previewWatchTableImport")
                return new { project = project.Name, action = "preview", name, folders = request.folders,
                    existing = tables.Find(name) != null };

            using (var access = portal.ExclusiveAccess("AutomationCompanion : importer la table " + name))
            using (var transaction = access.Transaction(project, "Importer la table " + name))
            {
                RequireNewWatchTable(tables, name);
                var imported = tables.Import(input, ImportOptions.None);
                if (imported.Count != 1 || imported[0].Name != name)
                    throw new InvalidOperationException("La table créée ne correspond pas au nom attendu.");
                var result = DescribeWatchChange(project, imported[0], folders, "import");
                transaction.CommitOnDispose();
                return result;
            }
        }
        finally { DeleteTempDirectory(temp); }
    }

    private static bool IsWatchTableElement(XElement element)
    {
        string name = element.Name.LocalName;
        return name.StartsWith("SW.", StringComparison.Ordinal) &&
            (name.EndsWith(".WatchTable", StringComparison.Ordinal) ||
             name.EndsWith(".PlcWatchTable", StringComparison.Ordinal));
    }

    private object ExportReview(Project project, PlcSoftware plc, Request request)
    {
        var ids = new HashSet<string>(request.objectIds ?? Array.Empty<string>(), StringComparer.Ordinal);
        if (ids.Count == 0 || ids.Count > 50)
            throw new ArgumentException("Sélectionne de 1 à 50 identifiants de blocs, types ou tables de tags.");

        var targets = new Dictionary<string, ReviewTarget>(StringComparer.Ordinal);
        foreach (var item in Objects(plc, "all", null, null))
        {
            string id = ObjectId(item);
            if (!ids.Contains(id)) continue;
            targets.Add(id, new ReviewTarget(id, item.Kind, item.Name, item.Unit, item.Folders,
                folder => ExportPlcReviewObject(item, folder, request.format)));
        }
        if (targets.Count != ids.Count)
            foreach (var item in TagTables(plc, null, "all"))
            {
                string id = TagTableId(item.Table, item.Unit, item.Folders);
                if (!ids.Contains(id)) continue;
                targets.Add(id, new ReviewTarget(id, "tagTable", item.Table.Name, item.Unit, item.Folders,
                    folder => item.Table.Export(new FileInfo(Path.Combine(folder, "table.xml")), ExportOptions.None)));
            }
        if (targets.Count != ids.Count)
            throw new InvalidOperationException("Un identifiant d’export n’existe plus dans l’automate sélectionné.");

        string destination = RequireAbsolutePath(request.outputPath);
        var parent = Directory.GetParent(destination);
        if (parent == null || !parent.Exists)
            throw new ArgumentException("Le dossier parent de l’export doit déjà exister.");
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new InvalidOperationException("La destination existe déjà. Indique un nouveau dossier.");
        string staging = Path.Combine(parent.FullName, ".tia-review-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var items = new List<object>();
            var failures = new List<object>();
            foreach (var target in targets.Values.OrderBy(item => item.Id, StringComparer.Ordinal))
            {
                var folders = new[] { target.Kind, target.Unit ?? "_main" }.Concat(target.Folders)
                    .Select(ExportSegment);
                var segments = folders.Concat(new[]
                    { ExportSegment(target.Name) + "-" + ComputeHash(target.Id).Substring(0, 12) });
                string relative = Path.Combine(segments.ToArray());
                string folder = Path.Combine(staging, relative);
                try
                {
                    Directory.CreateDirectory(folder);
                    target.Export(folder);
                    var files = Directory.GetFiles(folder).OrderBy(path => path, StringComparer.Ordinal)
                        .Select(path => new
                        {
                            path = Path.Combine(relative, Path.GetFileName(path)), sha256 = FileSha256(path)
                        }).ToArray();
                    if (files.Length == 0) throw new InvalidOperationException("TIA n’a produit aucun fichier.");
                    items.Add(new { id = target.Id, kind = target.Kind, name = target.Name,
                        unit = target.Unit, folders = target.Folders, files });
                }
                catch (Exception error) when (error is EngineeringException || error is IOException ||
                    error is InvalidOperationException || error is UnauthorizedAccessException)
                {
                    if (Directory.Exists(folder)) DeleteTempDirectory(folder);
                    if (Directory.Exists(folder)) throw new IOException("Nettoyage d’un export partiel impossible.", error);
                    failures.Add(new { id = target.Id, name = target.Name, error = error.Message });
                }
            }

            var manifest = new { project = project.Name, plc = plc.Name, items, failures };
            File.WriteAllText(Path.Combine(staging, "manifest.json"), json.Serialize(manifest), new UTF8Encoding(false));
            // Rename on the same volume so an interrupted export never looks complete at its final path.
            Directory.Move(staging, destination);
            return new { directory = destination, manifest };
        }
        finally
        {
            if (Directory.Exists(staging)) DeleteTempDirectory(staging);
        }
    }

    private static void ExportPlcReviewObject(PlcObject item, string folder, string format)
    {
        string language = item.Block?.ProgrammingLanguage.ToString();
        bool supportsSource = item.Type != null || item.Block is DataBlock ||
            language == "SCL" || language == "STL";
        if (format == "source" || (format == "auto" && supportsSource))
        {
            if (!supportsSource)
                throw new InvalidOperationException("Aucune source texte pour ce type de bloc.");
            string extension = item.Type != null ? ".udt" :
                item.Block is DataBlock ? ".db" : language == "STL" ? ".awl" : ".scl";
            GenerateSource(item, new FileInfo(Path.Combine(folder, "object" + extension)));
            return;
        }

        if (format == "simaticSd" || (format == "auto" && (language == "LAD" || language == "FBD")))
        {
            try
            {
                var directory = new DirectoryInfo(folder);
                if (item.Type != null) item.Type.ExportAsDocuments(directory, "object");
                else item.Block.ExportAsDocuments(directory, "object");
                if (!Directory.EnumerateFiles(folder, "*.s7dcl").Any())
                    throw new InvalidOperationException("L’export SIMATIC SD ne contient pas de document .s7dcl.");
                return;
            }
            catch (Exception error) when (format == "auto" &&
                (error is EngineeringException || error is InvalidOperationException))
            {
                foreach (string path in Directory.GetFiles(folder)) File.Delete(path);
            }
        }

        var file = new FileInfo(Path.Combine(folder, "object.xml"));
        if (item.Type != null) item.Type.Export(file, ExportOptions.None);
        else item.Block.Export(file, ExportOptions.None);
    }

    private static string ExportSegment(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string value = new string(name.Select(c => invalid.Contains(c) ? '_' : c).Take(48).ToArray())
            .TrimEnd('.', ' ');
        // Prefixing also makes Windows reserved names (CON, NUL, etc.) ordinary names.
        return "_" + value;
    }

    private sealed class ReviewTarget
    {
        public string Id { get; }
        public string Kind { get; }
        public string Name { get; }
        public string Unit { get; }
        public string[] Folders { get; }
        public Action<string> Export { get; }

        public ReviewTarget(string id, string kind, string name, string unit, string[] folders, Action<string> export)
        {
            Id = id;
            Kind = kind;
            Name = name;
            Unit = unit;
            Folders = folders;
            Export = export;
        }
    }
}

