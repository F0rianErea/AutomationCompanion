using System;
using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Tags;

public sealed class PlcTagCommentChange
{
    public string name { get; set; }
    public string address { get; set; }
    public string dataType { get; set; }
    public string expectedText { get; set; }
    public string text { get; set; }
}

public sealed class ExcelPlcTagComment
{
    public string address { get; set; }
    public string text { get; set; }
    public string location { get; set; }
}

internal sealed partial class TiaReader
{
    private PlcTagTable CommentTagTable(PlcSoftware plc, Request request)
    {
        var table = TagTables(plc, null, null).SingleOrDefault(item =>
            TagTableId(item.Table, item.Unit, item.Folders) == request.tableId).Table;
        return table ?? throw new InvalidOperationException("Table de tags introuvable. Relance tia_list_tag_tables.");
    }

    private static Language CommentLanguage(Project project, Request request)
    {
        var language = request.commentCulture == null ? project.LanguageSettings.EditingLanguage :
            project.LanguageSettings.ActiveLanguages.SingleOrDefault(item =>
                string.Equals(item.Culture.Name, request.commentCulture, StringComparison.OrdinalIgnoreCase));
        return language ?? throw new InvalidOperationException("La langue demandée n’est pas active dans le projet.");
    }

    private static MultilingualTextItem CommentItem(PlcTag tag, Language language) =>
        tag.Comment?.Items.Find(language) ??
        throw new InvalidOperationException("Commentaire indisponible dans cette langue : " + tag.Name);

    private object UpdatePlcTagComments(Project project, PlcSoftware plc, Request request) =>
        ProcessPlcTagComments(project, plc, CommentTagTable(plc, request), CommentLanguage(project, request),
            request.plcTagComments, false);

    private object ImportPlcTagCommentsFromExcel(Project project, PlcSoftware plc, Request request)
    {
        var rows = request.excelPlcTagComments;
        if (rows == null || rows.Length < 1 || rows.Length > 200 ||
            rows.Any(row => row == null || string.IsNullOrWhiteSpace(row.address) ||
                string.IsNullOrWhiteSpace(row.text) || row.text.Length > 1024))
            throw new ArgumentException("Indique 1 à 200 adresses Excel avec leurs descriptions.");

        var table = CommentTagTable(plc, request);
        var language = CommentLanguage(project, request);
        var tagsAtAddress = table.Tags.ToLookup(tag => NormalizeTagAddress(tag.LogicalAddress));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var changes = rows.Select(row =>
        {
            string address = NormalizeTagAddress(row.address);
            if (string.IsNullOrEmpty(address) || !seen.Add(address))
                throw new InvalidOperationException("Adresse Excel vide ou en double : " + row.location);
            var matches = tagsAtAddress[address].ToArray();
            if (matches.Length != 1)
                throw new InvalidOperationException(
                    $"Adresse {row.address} absente ou ambiguë dans {table.Name} pour {row.location}.");

            var tag = matches[0];
            string before = CommentItem(tag, language).Text ?? "";
            if (!request.overwriteTagComments && before.Length > 0 && before != row.text)
                throw new InvalidOperationException(
                    $"Un commentaire différent existe pour {tag.Name} ({row.location}). Utilise overwriteExisting pour le remplacer.");

            return new PlcTagCommentChange
            {
                name = tag.Name, address = tag.LogicalAddress, dataType = tag.DataTypeName,
                expectedText = before, text = row.text
            };
        }).ToArray();

        return ProcessPlcTagComments(project, plc, table, language, changes, request.previewTagComments);
    }

    private static object ProcessPlcTagComments(Project project, PlcSoftware plc, PlcTagTable table, Language language,
        PlcTagCommentChange[] changes, bool preview)
    {
        if (changes == null || changes.Length < 1 || changes.Length > 200 ||
            changes.Any(change => change == null || string.IsNullOrWhiteSpace(change.name) ||
                string.IsNullOrWhiteSpace(change.address) || string.IsNullOrWhiteSpace(change.dataType) ||
                change.expectedText == null || change.text == null || change.text.Length > 1024) ||
            changes.Select(change => change.name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != changes.Length)
            throw new ArgumentException("Indique 1 à 200 tags distincts avec adresse, type et ancien commentaire.");

        var pending = changes.Select(change =>
        {
            var tag = table.Tags.Find(change.name);
            if (tag == null || tag.Name != change.name || tag.DataTypeName != change.dataType ||
                NormalizeTagAddress(tag.LogicalAddress) != NormalizeTagAddress(change.address))
                throw new InvalidOperationException("Identité, type ou adresse du tag modifiés : " + change.name);

            var item = CommentItem(tag, language);
            string before = item.Text ?? "";
            if (before != change.expectedText && before != change.text)
                throw new InvalidOperationException("Le commentaire a changé depuis sa lecture : " + change.name);
            return (Tag: tag, Item: item, Before: before, Text: change.text);
        }).ToArray();

        if (!preview)
            foreach (var entry in pending.Where(entry => entry.Before != entry.Text))
                entry.Item.Text = entry.Text;

        var tags = pending.Select(entry =>
        {
            string text = preview ? entry.Text : CommentItem(entry.Tag, language).Text ?? "";
            if (text != entry.Text)
                throw new InvalidOperationException("Le commentaire relu diffère : " + entry.Tag.Name);
            return new
            {
                name = entry.Tag.Name, address = entry.Tag.LogicalAddress, dataType = entry.Tag.DataTypeName,
                previousText = entry.Before, text, changed = entry.Before != text
            };
        }).ToArray();

        return new
        {
            project = project.Name, plc = plc.Name, table = table.Name,
            culture = language.Culture.Name, changed = tags.Count(tag => tag.changed),
            preview, saved = false, tags
        };
    }
}
