using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Tags;

internal sealed partial class TiaReader
{
    private IEnumerable<(PlcTagTable Table, string Unit, string[] Folders)> TagTables(
        PlcSoftware plc, string unitName, string scope)
    {
        if (unitName == null && scope != "unit")
            foreach (var table in TagTablesIn(plc.TagTableGroup, Array.Empty<string>()))
                yield return (table.Table, null, table.Folders);

        if (scope == "main") yield break;
        var units = Units(plc).Where(unit => unitName == null || unit.Name == unitName).ToArray();
        if (unitName != null && units.Length == 0)
            throw new InvalidOperationException("Software Unit introuvable sur cet automate.");
        foreach (var unit in units)
            foreach (var table in TagTablesIn(unit.TagTableGroup, Array.Empty<string>()))
                yield return (table.Table, unit.Name, table.Folders);
    }

    private static IEnumerable<(PlcTagTable Table, string[] Folders)> TagTablesIn(
        PlcTagTableGroup group, string[] folders)
    {
        foreach (var table in group.TagTables) yield return (table, folders);
        foreach (var child in group.Groups)
            foreach (var table in TagTablesIn(child, Append(folders, child.Name)))
                yield return table;
    }

    private string TagTableId(PlcTagTable table, string unit, string[] folders) =>
        json.Serialize(new { Kind = "tagTable", Unit = unit, Folders = folders, Name = table.Name });

    private string TagId(string name, string unit, string[] folders, string table) =>
        json.Serialize(new { Kind = "tag", Unit = unit, Folders = folders, Table = table, Name = name });

    private static object[] Comments(MultilingualText comment) => comment?.Items
        .Where(item => !string.IsNullOrEmpty(item.Text))
        .Select(item => (object)new { culture = item.Language.Culture.Name, text = item.Text })
        .ToArray() ?? Array.Empty<object>();

    private static string NormalizeTagAddress(string value) =>
        value == null ? null : new string(value.Where(c => !char.IsWhiteSpace(c)).ToArray())
            .TrimStart('%').ToUpperInvariant();

    private object UseTags(string project, PlcSoftware plc, Request request)
    {
        var tables = TagTables(plc, request.unit, request.scope)
            .Where(item => request.tableId == null ||
                TagTableId(item.Table, item.Unit, item.Folders) == request.tableId).ToArray();
        if (request.tableId != null && tables.Length == 0)
            throw new InvalidOperationException("Table de tags introuvable. Relance tia_list_tag_tables.");

        if (request.operation == "listTagTables")
            return CatalogPage(project, request, tables.Where(item => Matches(item.Table.Name, request.search)),
                item => new
                {
                    id = TagTableId(item.Table, item.Unit, item.Folders),
                    name = item.Table.Name, unit = item.Unit, folders = item.Folders, isDefault = item.Table.IsDefault,
                    tagCount = item.Table.Tags.Count, userConstantCount = item.Table.UserConstants.Count,
                    systemConstantCount = item.Table.SystemConstants.Count
                });

        if (request.operation == "listTags")
        {
            string address = NormalizeTagAddress(request.address);
            var tags = tables.SelectMany(item => item.Table.Tags.Select(tag =>
                (Tag: tag, item.Unit, item.Folders, Table: item.Table.Name)))
                .Where(item => Matches(item.Tag.Name, request.search) &&
                    (request.name == null || string.Equals(item.Tag.Name, request.name, StringComparison.OrdinalIgnoreCase)) &&
                    (address == null || NormalizeTagAddress(item.Tag.LogicalAddress) == address));
            return CatalogPage(project, request, tags, item => new
            {
                id = TagId(item.Tag.Name, item.Unit, item.Folders, item.Table),
                name = item.Tag.Name, unit = item.Unit, folders = item.Folders, table = item.Table,
                address = item.Tag.LogicalAddress, dataType = item.Tag.DataTypeName,
                isSafety = item.Tag.IsSafety, comments = Comments(item.Tag.Comment)
            });
        }

        return CatalogPage(project, request, PlcConstants(tables, request.kind, request.search), item => item());
    }

    private static IEnumerable<Func<object>> PlcConstants(
        IEnumerable<(PlcTagTable Table, string Unit, string[] Folders)> tables, string kind, string search)
    {
        foreach (var item in tables)
        {
            if (kind != "system")
                foreach (var constant in item.Table.UserConstants.Where(entry => Matches(entry.Name, search)))
                    yield return () => new
                    {
                        kind = "user", name = constant.Name, dataType = constant.DataTypeName, value = constant.Value,
                        unit = item.Unit, folders = item.Folders, table = item.Table.Name, comments = Comments(constant.Comment)
                    };
            if (kind != "user")
                foreach (var constant in item.Table.SystemConstants.Where(entry => Matches(entry.Name, search)))
                    yield return () => new
                    {
                        kind = "system", name = constant.Name, dataType = constant.DataTypeName, value = constant.Value,
                        unit = item.Unit, folders = item.Folders, table = item.Table.Name
                    };
        }
    }

    private static object CatalogPage<T>(string project, Request request, IEnumerable<T> entries,
        Func<T, object> describe)
    {
        var page = entries.Skip(request.offset).Take(request.limit + 1).ToArray();
        return new
        {
            project,
            offset = request.offset,
            nextOffset = page.Length > request.limit ? (int?)(request.offset + request.limit) : null,
            items = page.Take(request.limit).Select(describe).ToArray()
        };
    }

    private object ReadBlockInterface(string project, PlcSoftware plc, Request request)
    {
        var block = Objects(plc, "all", null, "block").SingleOrDefault(item => ObjectId(item) == request.objectId);
        if (block == null) throw new InvalidOperationException("Bloc introuvable. Relance tia_list_objects.");
        string temp = MakeTempDirectory();
        try
        {
            var file = new FileInfo(Path.Combine(temp, "interface.xml"));
            block.Block.Export(file, ExportOptions.WithDefaults);
            var document = ReadEngineeringXml(file, 32 * 1024 * 1024);
            var sections = document.Descendants().FirstOrDefault(element => element.Name.LocalName == "Interface")?
                .Elements().FirstOrDefault(element => element.Name.LocalName == "Sections");
            if (sections == null)
                throw new InvalidOperationException("L’export Openness ne contient pas d’interface structurée.");

            var members = sections.Elements().Where(section => section.Name.LocalName == "Section")
                .SelectMany(section => section.Elements().Where(element => element.Name.LocalName == "Member")
                    .Select(member => new { Section = (string)section.Attribute("Name"), Member = member }));
            return new
            {
                project,
                id = request.objectId,
                item = Describe(block),
                interfaceSource = "SimaticML",
                declaration = CatalogPage(project, request, members, entry => new
                {
                    section = entry.Section,
                    name = (string)entry.Member.Attribute("Name"),
                    dataType = (string)entry.Member.Attribute("Datatype"),
                    version = (string)entry.Member.Attribute("Version"),
                    remanence = (string)entry.Member.Attribute("Remanence"),
                    startValue = entry.Member.Elements()
                        .FirstOrDefault(element => element.Name.LocalName == "StartValue")?.Value,
                    hasSubmembers = entry.Member.Descendants().Any(element => element.Name.LocalName == "Member")
                })
            };
        }
        finally { DeleteTempDirectory(temp); }
    }

    private static XDocument ReadEngineeringXml(FileInfo file, long maxSize)
    {
        if (file.Length > maxSize)
            throw new InvalidOperationException("Le document XML dépasse la taille maximale autorisée.");
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = maxSize
        };
        using (var stream = file.OpenRead())
        using (var reader = XmlReader.Create(stream, settings))
            return XDocument.Load(reader);
    }
}

