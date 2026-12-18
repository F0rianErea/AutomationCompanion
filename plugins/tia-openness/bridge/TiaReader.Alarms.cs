using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Alarm;

internal sealed partial class TiaReader
{
    private static readonly Regex AlarmCodePrefix = new Regex(@"^\[([A-Za-z0-9][A-Za-z0-9._/-]{0,47})\]\s",
        RegexOptions.CultureInvariant);
    private static readonly Regex AlarmFieldRef = new Regex(@"<field\s+ref=""(\d+)""\s*/>|@(10|[1-9])%[^@\r\n]{1,60}@",
        RegexOptions.CultureInvariant);
    private static readonly Regex CultureInHeader = new Regex(@"\[([A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8}){1,2})\]",
        RegexOptions.CultureInvariant);
    private static readonly XNamespace Xlsx = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    private object AlarmBindings(string project, PlcSoftware plc, Request request)
    {
        var ids = new HashSet<string>(request.bindingIds ?? Array.Empty<string>(), StringComparer.Ordinal);
        if (ids.Count > 10) throw new ArgumentException("Indique au plus dix tags d’alarme.");

        var bindings = new List<object>();
        if (ids.Count > 0)
            foreach (var item in TagTables(plc, null, "all"))
                foreach (var tag in item.Table.Tags)
                {
                    string id = TagId(tag.Name, item.Unit, item.Folders, item.Table.Name);
                    if (ids.Remove(id))
                        bindings.Add(new { id, name = tag.Name, address = tag.LogicalAddress,
                            dataType = tag.DataTypeName, unit = item.Unit, table = item.Table.Name });
                }
        return new { project, tags = bindings, missingIds = ids.ToArray() };
    }

    private object AlarmTexts(Project project, PlcSoftware plc, TiaPortalProcess process, Request request)
    {
        var provider = plc.GetService<PlcAlarmTextProvider>();
        if (provider == null)
            throw new InvalidOperationException("Cet automate n’expose pas les textes d’instances d’alarme via Openness.");
        var languages = project.LanguageSettings.ActiveLanguages.ToArray();
        if (languages.Length == 0) throw new InvalidOperationException("Aucune langue de projet active.");

        string temp = MakeTempDirectory();
        try
        {
            if (request.operation == "alarmList")
            {
                var workbook = ExportAlarmWorkbook(provider, languages, temp, "inventory");
                var items = workbook.Rows.Where(row => Matches(row.Location, request.search) ||
                    Matches(row.Name, request.search) ||
                    row.Texts.Values.Any(value => Matches(value, request.search)));
                if (request.objectId != null)
                    items = items.Where(row => row.Id == request.objectId);
                if (request.code != null)
                    items = items.Where(row => row.Codes.Contains(request.code, StringComparer.OrdinalIgnoreCase));
                return CatalogPage(project.Name, request, items, row => new
                {
                    id = row.Id, location = row.Location, name = row.Name, codes = row.Codes,
                    fieldInfo = row.FieldInfo, texts = row.Texts, inherited = row.Texts.Values.Any(IsInheritedAlarmText),
                    sha256 = AlarmFingerprint(row)
                });
            }

            return ApplyAlarmTexts(project, process, provider, languages, request, temp);
        }
        finally { DeleteTempDirectory(temp); }
    }

    private object ApplyAlarmTexts(Project project, TiaPortalProcess process, PlcAlarmTextProvider provider,
        Language[] languages, Request request, string temp)
    {
        if (!Program.WriteEnabled)
            throw new InvalidOperationException("L’application du texte d’alarme requiert le mode écriture Openness.");
        if (process.Mode != TiaPortalMode.WithoutUserInterface || !string.Equals(
            process.ProjectPath?.FullName, RequireAbsolutePath(request.filePath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Indique le chemin exact de la copie TIA ouverte sans interface.");

        bool saveForPlan = request.planToken != null;
        if (saveForPlan || alarmPlanPid == request.pid) CheckAlarmPlanToken(request);

        string backupPath = RequireAbsolutePath(request.outputPath);
        if (!Path.GetExtension(backupPath).Equals(".xlsx", StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(Path.GetDirectoryName(backupPath)))
            throw new ArgumentException("Indique un nouveau fichier de sauvegarde .xlsx sous un dossier existant.");

        using (var access = portal.ExclusiveAccess("AutomationCompanion : textes de l’alarme " + request.code))
        {
            var workbook = ExportAlarmWorkbook(provider, languages, temp, "before");
            var row = FindAlarmRow(workbook, request.objectId);
            if (!string.Equals(AlarmFingerprint(row), request.expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Le texte ou les champs d’alarme ont changé. Relance l’aperçu.");

            if (row.Codes.Any(code => !code.Equals(request.code, StringComparison.OrdinalIgnoreCase)) ||
                workbook.Rows.Any(other => other != row &&
                    other.Codes.Contains(request.code, StringComparer.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Le code est déjà affecté ou la cible porte un autre code.");

            var texts = (request.alarmTexts ?? Array.Empty<AlarmTextChange>())
                .ToDictionary(change => change.culture, change => change.text, StringComparer.OrdinalIgnoreCase);
            if (texts.Count == 0 || texts.Count > 12)
                throw new ArgumentException("Indique de 1 à 12 textes d’alarme.");
            if (row.Texts.Values.Any(IsInheritedAlarmText) && row.Texts.Keys.Any(culture => !texts.ContainsKey(culture)))
                throw new InvalidOperationException("Indique un texte pour chaque langue active afin de remplacer un texte hérité.");
            foreach (var change in texts)
            {
                if (!row.Texts.TryGetValue(change.Key, out string current))
                    throw new InvalidOperationException("Langue d’alarme absente du classeur : " + change.Key);
                if (string.IsNullOrEmpty(change.Value) || change.Value.Length > 512 ||
                    !AlarmCodePrefix.Match(change.Value).Groups[1].Value.Equals(request.code, StringComparison.Ordinal))
                    throw new ArgumentException("Texte d’alarme invalide ou préfixe incohérent.");
                if (!Refs(current).SequenceEqual(Refs(change.Value)))
                    throw new InvalidOperationException("L’ordre et les références des champs Siemens doivent rester identiques.");
            }
            if (texts.All(change => row.Texts[change.Key] == change.Value))
                return new { project = project.Name, id = row.Id, action = "unchanged", saved = false };

            File.Copy(workbook.Path, backupPath, overwrite: false);
            string updated = Path.Combine(temp, "updated.xlsx");
            File.Copy(workbook.Path, updated, overwrite: false);
            UpdateAlarmWorkbook(updated, workbook, row, texts);

            AlarmRow actual;
            string diagnostics;
            PlcAlarmTextXlsxResultState importState;
            using (var transaction = access.Transaction(project, "Modifier les textes de " + request.code))
            {
                var imported = provider.ImportInstanceTextsFromXlsx(new FileInfo(updated), languages);
                importState = imported.State;
                diagnostics = ReadAlarmImportLog(imported.LogFilePath);
                if (imported.State == PlcAlarmTextXlsxResultState.Error)
                    throw new InvalidOperationException("L’import des textes Siemens a retourné " + imported.State + ". " + diagnostics);

                actual = FindAlarmRow(ExportAlarmWorkbook(provider, languages, temp, "after"), row.Id);
                if (texts.Any(change => !actual.Texts.TryGetValue(change.Key, out string value) || value != change.Value))
                    throw new InvalidOperationException("Le texte relu diffère du texte demandé. État de l’import : " + imported.State + ". " + diagnostics);
                transaction.CommitOnDispose();
            }
            if (saveForPlan) project.Save();
            return new { project = project.Name, id = row.Id, code = request.code, texts = actual.Texts,
                sha256 = AlarmFingerprint(actual), backupPath, action = "update", saved = saveForPlan,
                importState = importState.ToString(), diagnostics };
        }
    }

    private static bool IsInheritedAlarmText(string value) => value.StartsWith("###", StringComparison.Ordinal);

    private static string ReadAlarmImportLog(FileInfo file)
    {
        if (file == null || !file.Exists) return null;
        return string.Join(" | ", ReadEngineeringXml(file, 8 * 1024 * 1024)
            .Descendants("Message").Take(8).Select(entry => entry.Value));
    }

    private static string[] Refs(string value) => AlarmFieldRef.Matches(value)
        .Cast<Match>().Select(match => match.Groups[1].Success ? "field:" + match.Groups[1].Value : match.Value).ToArray();

    private string AlarmFingerprint(AlarmRow row) => ComputeHash(json.Serialize(new
    {
        row.Id, row.FieldInfo, texts = row.Texts.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase).ToArray()
    }));

    private static AlarmRow FindAlarmRow(AlarmWorkbook workbook, string id)
    {
        var matches = workbook.Rows.Where(row => row.Id == id).Take(2).ToArray();
        if (matches.Length != 1) throw new InvalidOperationException("La cible doit désigner une instance d’alarme unique.");
        return matches[0];
    }

    private AlarmWorkbook ExportAlarmWorkbook(PlcAlarmTextProvider provider, Language[] languages,
        string temp, string name)
    {
        string path = Path.Combine(temp, name + ".xlsx");
        var result = provider.ExportInstanceTextsToXlsx(new FileInfo(path), languages, PlcAlarmTextXlsxExportOption.None);
        if (result.State != PlcAlarmTextXlsxResultState.OK || !File.Exists(path))
            throw new InvalidOperationException("L’export des textes Siemens a retourné " + result.State + ".");
        return ReadAlarmWorkbook(path);
    }

    private AlarmWorkbook ReadAlarmWorkbook(string path)
    {
        using (var zip = ZipFile.OpenRead(path))
        {
            var shared = ReadSharedStrings(zip);
            foreach (var sheet in zip.Entries.Where(entry => Regex.IsMatch(entry.FullName, @"^xl/worksheets/sheet\d+\.xml$")))
            {
                var document = ReadWorkbookPart(sheet);
                var rows = document.Root?.Element(Xlsx + "sheetData")?.Elements(Xlsx + "row").ToArray();
                if (rows == null || rows.Length == 0) continue;
                foreach (var header in rows.Take(12))
                {
                    var headings = header.Elements(Xlsx + "c").ToDictionary(Column, cell => CellText(cell, shared));
                    string location = headings.FirstOrDefault(c => c.Value.Trim().Equals("Location", StringComparison.OrdinalIgnoreCase)).Key;
                    string name = headings.FirstOrDefault(c => c.Value.Trim().Equals("Alarm name", StringComparison.OrdinalIgnoreCase)).Key;
                    if (location == null || name == null) continue;
                    string fields = headings.FirstOrDefault(c => c.Value.Trim().StartsWith("FieldInfo", StringComparison.OrdinalIgnoreCase)).Key;
                    var columns = headings.Where(cell => cell.Value.IndexOf("Alarm text", StringComparison.OrdinalIgnoreCase) >= 0)
                        .Select(cell => new { Column = cell.Key, Culture = CultureInHeader.Match(cell.Value) })
                        .Where(entry => entry.Culture.Success).ToDictionary(
                            entry => entry.Culture.Groups[1].Value, entry => entry.Column, StringComparer.OrdinalIgnoreCase);
                    if (columns.Count == 0)
                        throw new InvalidOperationException("Aucune colonne « Alarm text » avec identifiant de langue.");
                    var alarmRows = rows.SkipWhile(row => row != header).Skip(1).Select(row =>
                    {
                        var cells = row.Elements(Xlsx + "c").ToDictionary(Column, cell => CellText(cell, shared));
                        string place = cells.TryGetValue(location, out string a) ? a : "";
                        string alarm = cells.TryGetValue(name, out string b) ? b : "";
                        return new AlarmRow
                        {
                            Id = json.Serialize(new { location = place, name = alarm }),
                            Location = place, Name = alarm, Index = (string)row.Attribute("r"),
                            FieldInfo = fields != null && cells.TryGetValue(fields, out string detail) ? detail : "",
                            Texts = columns.ToDictionary(entry => entry.Key,
                                entry => cells.TryGetValue(entry.Value, out string value) ? value : "",
                                StringComparer.OrdinalIgnoreCase)
                        };
                    }).Where(row => row.Location.Length > 0 && row.Name.Length > 0).ToArray();
                    return new AlarmWorkbook { Path = path, Sheet = sheet.FullName,
                        HeaderIndex = (string)header.Attribute("r"), Columns = columns, Rows = alarmRows };
                }
            }
        }
        throw new InvalidOperationException("En-têtes Location et Alarm name introuvables dans le classeur Siemens.");
    }

    private static XDocument ReadWorkbookPart(ZipArchiveEntry part)
    {
        const int maxBytes = 32 * 1024 * 1024;
        if (part.Length > maxBytes) throw new InvalidOperationException("Feuille d’alarmes supérieure à 32 Mio.");
        using (var stream = part.Open())
        using (var reader = System.Xml.XmlReader.Create(stream, new System.Xml.XmlReaderSettings
        {
            DtdProcessing = System.Xml.DtdProcessing.Prohibit,
            XmlResolver = null, MaxCharactersInDocument = maxBytes
        }))
            return XDocument.Load(reader);
    }

    private static string[] ReadSharedStrings(ZipArchive zip)
    {
        var part = zip.GetEntry("xl/sharedStrings.xml");
        return part == null ? Array.Empty<string>() :
            ReadWorkbookPart(part).Root.Elements(Xlsx + "si").Select(StringValue).ToArray();
    }

    private static string StringValue(XElement node) => string.Concat(node.Elements()
        .Where(e => e.Name == Xlsx + "t" || e.Name == Xlsx + "r")
        .Select(e => e.Name == Xlsx + "t" ? e.Value : e.Element(Xlsx + "t")?.Value));

    private static string Column(XElement cell) => new string(((string)cell.Attribute("r") ?? "")
        .TakeWhile(char.IsLetter).ToArray());

    private static string CellText(XElement cell, string[] shared)
    {
        string value = cell.Element(Xlsx + "v")?.Value ?? "";
        switch ((string)cell.Attribute("t"))
        {
            case "s": return shared[int.Parse(value, System.Globalization.CultureInfo.InvariantCulture)];
            case "inlineStr": return StringValue(cell.Element(Xlsx + "is"));
            default: return value;
        }
    }

    private static void UpdateAlarmWorkbook(string file, AlarmWorkbook workbook, AlarmRow alarm,
        IDictionary<string, string> texts)
    {
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Update))
        {
            var part = zip.GetEntry(workbook.Sheet);
            var document = ReadWorkbookPart(part);
            var rows = document.Root.Element(Xlsx + "sheetData").Elements(Xlsx + "row").ToArray();
            var row = rows.Single(item => (string)item.Attribute("r") == alarm.Index);
            foreach (var other in rows.Where(item => item != row &&
                (string)item.Attribute("r") != workbook.HeaderIndex)) other.Remove();
            row.SetAttributeValue("r", "2");
            foreach (var cell in row.Elements(Xlsx + "c")) cell.SetAttributeValue("r", Column(cell) + "2");
            var sharedPart = zip.GetEntry("xl/sharedStrings.xml");
            var shared = sharedPart == null ? null : ReadWorkbookPart(sharedPart);
            int sharedCount = shared?.Root.Elements(Xlsx + "si").Count() ?? 0;
            foreach (var item in texts)
            {
                string column = workbook.Columns[item.Key];
                var cell = row.Elements(Xlsx + "c").SingleOrDefault(entry => Column(entry) == column);
                if (cell == null)
                {
                    cell = new XElement(Xlsx + "c", new XAttribute("r", column + "2"));
                    var next = row.Elements(Xlsx + "c").FirstOrDefault(entry =>
                        Column(entry).Length > column.Length || (Column(entry).Length == column.Length &&
                        string.CompareOrdinal(Column(entry), column) > 0));
                    if (next == null) row.Add(cell);
                    else next.AddBeforeSelf(cell);
                }
                var text = new XElement(Xlsx + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), item.Value);
                cell.RemoveNodes();
                if (shared == null)
                {
                    cell.SetAttributeValue("t", "inlineStr");
                    cell.Add(new XElement(Xlsx + "is", text));
                }
                else
                {
                    cell.SetAttributeValue("t", "s");
                    cell.Add(new XElement(Xlsx + "v", sharedCount++));
                    shared.Root.Add(new XElement(Xlsx + "si", text));
                }
            }

            if (shared != null)
            {
                shared.Root.SetAttributeValue("count", null);
                shared.Root.SetAttributeValue("uniqueCount", sharedCount);
                string sharedName = sharedPart.FullName;
                sharedPart.Delete();
                using (var stream = zip.CreateEntry(sharedName, CompressionLevel.Optimal).Open()) shared.Save(stream);
            }
            part.Delete();
            using (var stream = zip.CreateEntry(workbook.Sheet, CompressionLevel.Optimal).Open())
                document.Save(stream);
        }
    }

    private sealed class AlarmWorkbook
    {
        public string Path { get; set; }
        public string Sheet { get; set; }
        public string HeaderIndex { get; set; }
        public Dictionary<string, string> Columns { get; set; }
        public AlarmRow[] Rows { get; set; }
    }

    private sealed class AlarmRow
    {
        public string Id { get; set; }
        public string Location { get; set; }
        public string Name { get; set; }
        public string Index { get; set; }
        public string FieldInfo { get; set; }
        public Dictionary<string, string> Texts { get; set; }
        public string[] Codes => Texts.Values.Select(text => AlarmCodePrefix.Match(text))
            .Where(match => match.Success).Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

