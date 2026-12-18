using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.HmiUnified.HmiTags;
using Siemens.Engineering.HmiUnified.UI.Dynamization;
using Siemens.Engineering.HmiUnified.UI.Screens;
using Siemens.Engineering.HmiUnified.UI.ScreenGroup;
using Siemens.Engineering.HmiUnified.UI.Widgets;
using Unified = Siemens.Engineering.HmiUnified.HmiSoftware;
using Classic = Siemens.Engineering.Hmi.HmiTarget;
using ClassicScreens = Siemens.Engineering.Hmi.Screen;
using ClassicTags = Siemens.Engineering.Hmi.Tag;

internal sealed partial class TiaReader
{
    private static readonly string[] HmiConnectionFields =
    {
        "Name", "CommunicationDriver", "Partner", "Station", "Node", "InitialAddress",
        "LocalId", "RemoteId", "Interface", "DisabledAtStartup", "Comment"
    };
    private static readonly string[] HmiTagFields =
    {
        "Name", "DataType", "HmiDataType", "Connection", "Address", "PlcTag", "PlcName", "AccessMode",
        "AcquisitionMode", "AcquisitionCycle", "TagType", "TagTableName", "Persistent"
    };
    private static readonly string[] HmiGeometry = { "Left", "Top", "Width", "Height", "Visible", "Enabled" };

    private object UseHmi(Project project, TiaPortalProcess process, string projectKey, Request request)
    {
        var devices = HardwareDevices(project).SelectMany(entry =>
            FindHmiItems(entry.Device.DeviceItems, Append(entry.Folders, entry.Device.Name))).ToArray();
        if (request.operation == "hmiDevices")
            return CatalogPage(project.Name, request, devices.Where(item => Matches(item.Software.Name, request.search)),
                item => new
                {
                    id = HmiId(projectKey, item.Path),
                    name = item.Software.Name,
                    family = item.Software is Unified ? "unified" : "classic",
                    path = item.Path,
                    typeIdentifier = item.Item.TypeIdentifier
                });

        var match = devices.SingleOrDefault(item => HmiId(projectKey, item.Path) == request.hmi);
        if (match.Software == null)
            throw new InvalidOperationException("IHM introuvable. Relance tia_list_hmi_devices.");

        switch (request.operation)
        {
            case "hmiConnections":
                var connections = match.Software is Unified unified
                    ? unified.Connections.Select(connection => (Name: connection.Name, Item: (IEngineeringObject)connection))
                    : ((Classic)match.Software).Connections.Select(connection =>
                        (Name: connection.Name, Item: (IEngineeringObject)connection));
                return CatalogPage(project.Name, request, connections.Where(item => Matches(item.Name, request.search)),
                    item => new { name = item.Name, fields = ReadAttributes(item.Item, HmiConnectionFields) });
            case "hmiTables":
            case "hmiTags":
                return ReadHmiTags(project.Name, match.Software, request);
            case "hmiScreens":
            case "hmiReadScreen":
                return ReadHmiScreens(project.Name, match.Software, request);
        }

        if (!(match.Software is Unified target))
            throw new InvalidOperationException("Cette opération d’écriture et de script requiert WinCC Unified.");
        if (request.operation == "hmiReadScript") return ReadHmiScript(target, request);
        RequireHmiWriteCopy(process, request);
        return WriteHmi(project, target, request);
    }

    private string HmiId(string projectKey, string[] path) =>
        json.Serialize(new { Kind = "hmiDevice", ProjectKey = projectKey, Path = path });

    private static IEnumerable<(Software Software, DeviceItem Item, string[] Path)> FindHmiItems(
        IEnumerable<DeviceItem> items, string[] path)
    {
        foreach (var item in items)
        {
            var current = Append(path, item.Name);
            var software = item.GetService<SoftwareContainer>()?.Software;
            if (software is Unified || software is Classic) yield return (software, item, current);
            foreach (var child in FindHmiItems(item.DeviceItems, current)) yield return child;
        }
    }

    private string HmiObjectId(string kind, string[] folders, string name, string table = null) =>
        json.Serialize(new { Kind = kind, Folders = folders, Name = name, Table = table });

    private object ReadHmiTags(string project, Software software, Request request)
    {
        var tables = software is Unified unified
            ? UnifiedTables(unified.TagTables, unified.TagTableGroups, Array.Empty<string>())
                .Select(item => (Name: item.Table.Name, item.Folders,
                    Tags: item.Table.Tags.Select(tag => (tag.Name, Item: (IEngineeringObject)tag)), Count: item.Table.Tags.Count))
            : ClassicTables(((Classic)software).TagFolder, Array.Empty<string>())
                .Select(item => (Name: item.Table.Name, item.Folders,
                    Tags: item.Table.Tags.Select(tag => (tag.Name, Item: (IEngineeringObject)tag)), Count: item.Table.Tags.Count));

        if (request.operation == "hmiTables")
            return CatalogPage(project, request, tables.Where(item => Matches(item.Name, request.search)), item => new
            {
                id = HmiObjectId("hmiTagTable", item.Folders, item.Name),
                name = item.Name, folders = item.Folders, tagCount = item.Count
            });
        if (request.tableId != null)
            tables = tables.Where(item => HmiObjectId("hmiTagTable", item.Folders, item.Name) == request.tableId);

        var tags = tables.SelectMany(item => item.Tags.Select(tag =>
            (tag.Name, tag.Item, item.Folders, Table: item.Name)));
        if (request.objectId != null)
            tags = tags.Where(item => HmiObjectId("hmiTag", item.Folders, item.Name, item.Table) == request.objectId);
        return CatalogPage(project, request, tags.Where(item => Matches(item.Name, request.search)), item =>
            DescribeHmiTag(item.Item, item.Name, item.Folders, item.Table));
    }

    private object DescribeHmiTag(IEngineeringObject tag, string name, string[] folders, string table)
    {
        var fields = ReadAttributes(tag, HmiTagFields);
        string id = HmiObjectId("hmiTag", folders, name, table);
        return new { id, name, folders, table, fields, sha256 = HmiFingerprint(id, fields) };
    }

    private static IEnumerable<(HmiTagTable Table, string[] Folders)> UnifiedTables(HmiTagTableComposition tables,
        HmiTagTableGroupComposition groups, string[] folders)
    {
        foreach (var table in tables) yield return (table, folders);
        foreach (var group in groups)
            foreach (var entry in UnifiedTables(group.TagTables, group.Groups, Append(folders, group.Name)))
                yield return entry;
    }

    private static IEnumerable<(ClassicTags.TagTable Table, string[] Folders)> ClassicTables(
        ClassicTags.TagFolder group, string[] folders)
    {
        foreach (var table in group.TagTables) yield return (table, folders);
        foreach (var child in group.Folders)
            foreach (var entry in ClassicTables(child, Append(folders, child.Name)))
                yield return entry;
    }

    private static IEnumerable<(HmiScreen Screen, string[] Folders)> UnifiedScreens(
        HmiScreenComposition screens, HmiScreenGroupComposition groups, string[] folders)
    {
        foreach (var screen in screens) yield return (screen, folders);
        foreach (var group in groups)
            foreach (var entry in UnifiedScreens(group.Screens, group.Groups, Append(folders, group.Name)))
                yield return entry;
    }

    private static IEnumerable<(ClassicScreens.Screen Screen, string[] Folders)> ReadClassicScreens(
        ClassicScreens.ScreenFolder group, string[] folders)
    {
        foreach (var screen in group.Screens) yield return (screen, folders);
        foreach (var child in group.Folders)
            foreach (var entry in ReadClassicScreens(child, Append(folders, child.Name)))
                yield return entry;
    }

    private object ReadHmiScreens(string project, Software software, Request request)
    {
        if (software is Unified unified)
        {
            var screens = UnifiedScreens(unified.Screens, unified.ScreenGroups, Array.Empty<string>());
            if (request.operation == "hmiScreens")
                return CatalogPage(project, request, screens.Where(item => Matches(item.Screen.Name, request.search)),
                    item => new
                    {
                        id = HmiObjectId("hmiScreen", item.Folders, item.Screen.Name),
                        name = item.Screen.Name, folders = item.Folders, width = item.Screen.Width,
                        height = item.Screen.Height, number = item.Screen.ScreenNumber
                    });
            var selected = FindUnifiedScreen(unified, request.objectId);
            return DescribeUnifiedScreen(project, selected.Screen, selected.Folders, request);
        }

        var classic = ReadClassicScreens(((Classic)software).ScreenFolder, Array.Empty<string>());
        if (request.operation == "hmiScreens")
            return CatalogPage(project, request, classic.Where(item => Matches(item.Screen.Name, request.search)),
                item => new { id = HmiObjectId("hmiScreen", item.Folders, item.Screen.Name),
                    name = item.Screen.Name, folders = item.Folders });
        var screen = classic.SingleOrDefault(item => HmiObjectId("hmiScreen", item.Folders, item.Screen.Name) == request.objectId);
        if (screen.Screen == null) throw new InvalidOperationException("Écran IHM introuvable.");
        return ExportContent(new { name = screen.Screen.Name, folders = screen.Folders }, "xml", ".xml",
            request, output => screen.Screen.Export(output, ExportOptions.None));
    }

    private (HmiScreen Screen, string[] Folders) FindUnifiedScreen(Unified unified, string id)
    {
        var result = UnifiedScreens(unified.Screens, unified.ScreenGroups, Array.Empty<string>())
            .SingleOrDefault(item => HmiObjectId("hmiScreen", item.Folders, item.Screen.Name) == id);
        if (result.Screen == null) throw new InvalidOperationException("Écran introuvable. Relance tia_list_hmi_screens.");
        return result;
    }

    private (object[] Widgets, string[] Events, string Sha256) UnifiedScreenState(HmiScreen screen, string id)
    {
        var widgets = screen.ScreenItems.Select(item =>
        {
            var text = item is HmiTextBox box ? box.Text : (item as HmiButton)?.Text;
            var button = item as HmiButton;
            var field = item as HmiIOField;
            return new
            {
                name = item.Name, kind = item.GetType().Name, geometry = ReadAttributes(item, HmiGeometry),
                texts = Comments(text),
                events = button?.EventHandlers.Select(handler => handler.EventType.ToString()).ToArray(),
                fieldType = field?.IOFieldType.ToString(),
                tag = (field?.Dynamizations.Find("ProcessValue") as TagDynamization)?.Tag
            };
        }).ToArray();
        var events = screen.EventHandlers.Select(item => item.EventType.ToString()).ToArray();
        var summary = new { screen.Width, screen.Height, screen.ScreenNumber, events, widgets };
        return (widgets, events, HmiFingerprint(id, summary));
    }

    private object DescribeUnifiedScreen(string project, HmiScreen screen, string[] folders, Request request)
    {
        string id = HmiObjectId("hmiScreen", folders, screen.Name);
        var state = UnifiedScreenState(screen, id);
        return new
        {
            project, id, name = screen.Name, folders,
            width = screen.Width, height = screen.Height, number = screen.ScreenNumber,
            sha256 = state.Sha256, events = state.Events,
            widgets = CatalogPage(project, request, state.Widgets, item => item)
        };
    }

    private string HmiFingerprint(string id, object state) => ComputeHash(json.Serialize(new { id, state }));
}

