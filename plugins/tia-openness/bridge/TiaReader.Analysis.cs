using System;
using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.CrossReference;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.Online;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Tags;

internal sealed partial class TiaReader
{
    private object CompileSclBlock(Project project, PlcSoftware plc, DeviceItem cpu, Request request)
    {
        if (!Program.WriteEnabled)
            throw new InvalidOperationException("Active les opérations hors ligne dans la configuration du serveur MCP.");

        using (portal.ExclusiveAccess("Codex — compilation d’un bloc SCL"))
        {
            var online = cpu.GetService<OnlineProvider>();
            if (online == null || online.State != OnlineState.Offline)
                throw new InvalidOperationException("La compilation exige un CPU hors ligne dans TIA Portal.");

            var item = Objects(plc, "all", null, "block")
                .SingleOrDefault(entry => ObjectId(entry) == request.objectId);
            if (item == null)
                throw new InvalidOperationException("Bloc introuvable. Relance tia_list_objects.");
            if (!IsSclFunction(item.Block))
                throw new InvalidOperationException("La compilation ciblée prend en charge les FB et FC SCL.");

            var compiler = item.Block.GetService<ICompilable>();
            if (compiler == null)
                throw new InvalidOperationException("TIA ne fournit pas de service de compilation pour ce bloc.");

            // Openness does not allow Compile inside a project transaction.
            var result = compiler.Compile();
            const int messageLimit = 100;
            var messages = CompilerMessages(result.Messages).Take(messageLimit + 1).ToArray();
            return new
            {
                project = project.Name,
                id = ObjectId(item),
                item = Describe(item),
                number = item.Block.Number,
                succeeded = result.State != CompilerResultState.Error && result.ErrorCount == 0,
                state = result.State.ToString(),
                errorCount = result.ErrorCount,
                warningCount = result.WarningCount,
                isConsistent = item.Block.IsConsistent,
                messagesTruncated = messages.Length > messageLimit,
                messages = messages.Take(messageLimit).Select(message => new
                {
                    path = message.Path,
                    state = message.State.ToString(),
                    description = message.Description
                }).ToArray()
            };
        }
    }

    private static IEnumerable<CompilerResultMessage> CompilerMessages(IEnumerable<CompilerResultMessage> messages)
    {
        foreach (var message in messages)
        {
            yield return message;
            foreach (var child in CompilerMessages(message.Messages))
                yield return child;
        }
    }

    private object CrossReferences(string project, PlcSoftware plc, Request request)
    {
        bool byId = !string.IsNullOrEmpty(request.objectId);
        if (byId == !string.IsNullOrEmpty(request.name))
            throw new ArgumentException("Indique soit objectId, soit name.");

        var targets = CrossReferenceTargets(plc, request, byId)
            .Where(item => byId ? item.Id == request.objectId :
                string.Equals(item.Name, request.name, StringComparison.OrdinalIgnoreCase))
            .Take(21).ToArray();
        if (targets.Length == 0)
            throw new InvalidOperationException("Cible introuvable dans cet automate. Vérifie le nom, le type et la Software Unit.");

        if (targets.Length > 1)
            return new
            {
                project,
                status = "ambiguous",
                candidates = targets.Take(20).Select(item => new { id = item.Id, item = item.Item }).ToArray(),
                candidatesTruncated = targets.Length > 20
            };

        var target = targets[0];
        var service = target.Provider?.GetService<CrossReferenceService>();
        if (service == null)
            throw new InvalidOperationException("TIA ne fournit pas de références croisées pour cet objet.");

        var result = service.GetCrossReferences(CrossReferenceFilter.ObjectsWithReferences);
        var page = ReferenceLocations(result.Sources, request.direction, request.depth)
            .Skip(request.offset).Take(request.limit + 1).ToArray();
        return new
        {
            project,
            status = "ok",
            target = new { id = target.Id, item = target.Item },
            direction = request.direction,
            depth = request.depth,
            offset = request.offset,
            nextOffset = page.Length > request.limit ? (int?)(request.offset + request.limit) : null,
            references = page.Take(request.limit).ToArray()
        };
    }

    private IEnumerable<(string Id, string Name, object Item, IEngineeringServiceProvider Provider)>
        CrossReferenceTargets(PlcSoftware plc, Request request, bool byId)
    {
        // Tag identifiers are generated by this tool when a name is ambiguous.
        string kind = request.kind;
        if (byId)
        {
            var identity = json.Deserialize<Dictionary<string, object>>(request.objectId);
            if (identity == null || !identity.TryGetValue("Kind", out var value) ||
                !(value is string identifierKind) ||
                (identifierKind != "block" && identifierKind != "type" && identifierKind != "tag"))
                throw new ArgumentException("Identifiant invalide. Utilise celui du bloc, du type ou du tag.");

            kind = identifierKind;
        }

        string scope = request.unit == null ? "all" : "unit";
        if (kind != "tag")
        {
            foreach (var item in Objects(plc, scope, request.unit, kind))
            {
                if (!byId && !string.Equals(item.Name, request.name, StringComparison.OrdinalIgnoreCase)) continue;
                yield return (ObjectId(item), item.Name, Describe(item),
                    item.Block != null ? (IEngineeringServiceProvider)item.Block : item.Type);
            }
        }

        if (kind == "block" || kind == "type") yield break;

        if (request.unit == null)
            foreach (var item in TagTargets(plc.TagTableGroup, null, Array.Empty<string>(), request, byId))
                yield return item;

        var units = Units(plc).Where(unit => request.unit == null || unit.Name == request.unit).ToArray();
        if (request.unit != null && units.Length == 0)
            throw new InvalidOperationException("Software Unit introuvable sur cet automate.");
        foreach (var unit in units)
            foreach (var item in TagTargets(unit.TagTableGroup, unit.Name, Array.Empty<string>(), request, byId))
                yield return item;
    }

    private IEnumerable<(string Id, string Name, object Item, IEngineeringServiceProvider Provider)> TagTargets(
        PlcTagTableGroup group, string unit, string[] folders, Request request, bool byId)
    {
        foreach (var table in TagTablesIn(group, folders))
        {
            foreach (var tag in table.Table.Tags)
            {
                string name = tag.Name;
                if (!byId && !string.Equals(name, request.name, StringComparison.OrdinalIgnoreCase)) continue;

                string id = TagId(name, unit, table.Folders, table.Table.Name);
                yield return (id, name, new { kind = "tag", name, unit, folders = table.Folders, table = table.Table.Name }, tag);
            }
        }
    }

    private static IEnumerable<object> ReferenceLocations(IEnumerable<SourceObject> sources, string direction, int depth)
    {
        foreach (var source in sources)
        {
            foreach (var reference in source.References)
            {
                if (direction == "all" && reference.Locations.Count == 0)
                    yield return ReferenceEntry(source, reference, null);

                foreach (var location in reference.Locations)
                {
                    if (direction == "all" ||
                        (direction == "uses" && location.ReferenceType == ReferenceType.Uses) ||
                        (direction == "usedBy" && location.ReferenceType == ReferenceType.UsedBy))
                        yield return ReferenceEntry(source, reference, location);
                }
            }

            if (depth > 1)
                foreach (var entry in ReferenceLocations(source.Children, direction, depth - 1))
                    yield return entry;
        }
    }

    private static object ReferenceEntry(SourceObject source, ReferenceObject reference, Location location) => new
    {
        source = new { name = source.Name, path = source.Path, type = source.TypeName },
        target = new
        {
            name = reference.Name,
            path = reference.Path,
            type = reference.TypeName,
            device = reference.Device,
            address = reference.Address
        },
        relation = location?.ReferenceType.ToString(),
        access = location?.Access.ToString(),
        location = location?.ReferenceLocation,
        referencedAs = location?.ReferencedAsName
    };
}
