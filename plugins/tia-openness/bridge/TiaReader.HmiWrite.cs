using System;
using System.Linq;
using System.Security;
using Siemens.Engineering;
using Siemens.Engineering.HmiUnified.HmiTags;
using Siemens.Engineering.HmiUnified.UI.Dynamization;
using Siemens.Engineering.HmiUnified.UI.Dynamization.Script;
using Siemens.Engineering.HmiUnified.UI.Enum;
using Siemens.Engineering.HmiUnified.UI.Screens;
using Siemens.Engineering.HmiUnified.UI.Widgets;
using Unified = Siemens.Engineering.HmiUnified.HmiSoftware;

internal sealed partial class TiaReader
{
    private static void RequireHmiWriteCopy(TiaPortalProcess process, Request request)
    {
        if (!Program.WriteEnabled)
            throw new InvalidOperationException("L’écriture IHM requiert le mode écriture Openness.");
        if (process.Mode != TiaPortalMode.WithoutUserInterface || !string.Equals(
            process.ProjectPath?.FullName, RequireAbsolutePath(request.filePath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Indique le chemin exact de la copie TIA ouverte sans interface.");
    }

    private object WriteHmi(Project project, Unified hmi, Request request)
    {
        using (var access = portal.ExclusiveAccess("AutomationCompanion : écrire la configuration WinCC"))
        using (var transaction = access.Transaction(project, "Écrire la configuration IHM"))
        {
            object result;
            switch (request.operation)
            {
                case "hmiWriteScreen": result = WriteHmiScreen(project, hmi, request); break;
                case "hmiWriteTag": result = WriteHmiTag(hmi, request); break;
                case "hmiWriteScript": result = WriteHmiScript(hmi, request); break;
                default: throw new ArgumentException("Opération d’écriture IHM inconnue.");
            }
            transaction.CommitOnDispose();
            return new { project = project.Name, saved = false, result };
        }
    }

    private static void VerifyHmiFingerprint(string expected, string current)
    {
        if (!string.Equals(expected, current, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("La configuration IHM a changé. Relis la cible et son empreinte.");
    }

    private object WriteHmiScreen(Project project, Unified hmi, Request request)
    {
        HmiScreen screen;
        string[] folders;
        if (request.objectId != null)
        {
            (screen, folders) = FindUnifiedScreen(hmi, request.objectId);
            VerifyHmiFingerprint(request.expectedSha256, UnifiedScreenState(screen, request.objectId).Sha256);
        }
        else
        {
            folders = request.folders ?? Array.Empty<string>();
            var screens = hmi.Screens;
            var groups = hmi.ScreenGroups;
            foreach (string folder in folders)
            {
                var group = groups.Find(folder);
                if (group == null) throw new InvalidOperationException("Dossier d’écrans introuvable : " + folder);
                screens = group.Screens;
                groups = group.Groups;
            }
            if (screens.Find(request.name) != null)
                throw new InvalidOperationException("L’écran existe déjà. Relis son identifiant pour le modifier.");
            screen = screens.Create(request.name);
            if (screen.Name != request.name)
                throw new InvalidOperationException("Le nom de l’écran créé diffère du nom demandé.");
        }
        if (request.width.HasValue) screen.Width = checked((uint)request.width.Value);
        if (request.height.HasValue) screen.Height = checked((uint)request.height.Value);
        foreach (var widget in request.widgets ?? Array.Empty<HmiWidgetChange>())
            WriteHmiWidget(project, hmi, screen, widget);

        // A write response returns a paged view just like the normal read operation.
        return DescribeUnifiedScreen(project.Name, screen, folders, request);
    }

    private static void WriteHmiWidget(Project project, Unified hmi, HmiScreen screen, HmiWidgetChange change)
    {
        var item = screen.ScreenItems.Find(change.name);
        bool create = item == null;
        switch (change.kind)
        {
            case "text":
                if (create) item = screen.ScreenItems.Create<HmiTextBox>(change.name);
                if (!(item is HmiTextBox box)) throw new InvalidOperationException("L’objet existe avec un autre type.");
                if (create) box.ReadOnly = true;
                WriteText(project, box.Text, change);
                break;
            case "button":
                if (create) item = screen.ScreenItems.Create<HmiButton>(change.name);
                if (!(item is HmiButton button)) throw new InvalidOperationException("L’objet existe avec un autre type.");
                WriteText(project, button.Text, change);
                break;
            case "output":
                if (create) item = screen.ScreenItems.Create<HmiIOField>(change.name);
                if (!(item is HmiIOField field)) throw new InvalidOperationException("L’objet existe avec un autre type.");
                if (create) field.IOFieldType = HmiIOFieldType.Output;
                if (change.tag != null)
                {
                    if (field.IOFieldType != HmiIOFieldType.Output)
                        throw new InvalidOperationException("Le champ existant doit être un champ d’affichage.");
                    if (hmi.Tags.Find(change.tag) == null)
                        throw new InvalidOperationException("Tag IHM introuvable : " + change.tag);
                    var current = field.Dynamizations.Find("ProcessValue");
                    if (current != null && !(current is TagDynamization))
                        throw new InvalidOperationException("La valeur possède déjà un autre type de dynamisation.");
                    var binding = (TagDynamization)(current ??
                        field.Dynamizations.Create<TagDynamization>("ProcessValue"));
                    binding.Tag = change.tag;
                    binding.ReadOnly = true;
                    if (binding.Tag != change.tag) throw new InvalidOperationException("Le lien du tag n’a pas été relu.");
                }
                break;
            default: throw new ArgumentException("Type d’objet d’écran non pris en charge.");
        }

        if (item.Name != change.name) throw new InvalidOperationException("Le nom d’objet relu est différent.");
        var widget = (HmiWidgetBase)item;
        if (change.left.HasValue) widget.Left = change.left.Value;
        if (change.top.HasValue) widget.Top = change.top.Value;
        if (change.width.HasValue) widget.Width = checked((uint)change.width.Value);
        if (change.height.HasValue) widget.Height = checked((uint)change.height.Value);
    }

    private static void WriteText(Project project, MultilingualText text, HmiWidgetChange change)
    {
        if (change.text == null) return;
        var language = change.culture == null ? project.LanguageSettings.EditingLanguage :
            project.LanguageSettings.ActiveLanguages.SingleOrDefault(item =>
                string.Equals(item.Culture.Name, change.culture, StringComparison.OrdinalIgnoreCase));
        if (language == null) throw new InvalidOperationException("La langue demandée n’est pas active dans le projet.");
        var translated = text.Items.Find(language);
        if (translated == null) throw new InvalidOperationException("WinCC n’expose pas la langue demandée pour cet objet.");
        string formatted = "<body><p>" + SecurityElement.Escape(NormalizeScript(change.text))
            .Replace("\n", "</p><p>") + "</p></body>";
        translated.Text = formatted;
        if (translated.Text != formatted) throw new InvalidOperationException("Le texte WinCC relu est différent.");
    }

    private object WriteHmiTag(Unified hmi, Request request)
    {
        HmiTag tag;
        string table;
        string[] folders;
        bool create = request.objectId == null;
        if (create)
        {
            folders = request.folders ?? Array.Empty<string>();
            var tables = hmi.TagTables;
            var groups = hmi.TagTableGroups;
            foreach (string folder in folders)
            {
                var group = groups.Find(folder);
                if (group == null) throw new InvalidOperationException("Groupe de tables introuvable : " + folder);
                tables = group.TagTables;
                groups = group.Groups;
            }
            var destination = tables.Find(request.table);
            if (destination == null && request.createTable) destination = tables.Create(request.table);
            if (destination == null) throw new InvalidOperationException("Table de tags introuvable.");
            table = destination.Name;
            if (hmi.Tags.Find(request.name) != null || destination.Tags.Find(request.name) != null)
                throw new InvalidOperationException("Le tag existe déjà. Relis son identifiant pour le modifier.");
            tag = destination.Tags.Create(request.name);
            if (tag.Name != request.name) throw new InvalidOperationException("Le nom du tag créé est différent.");
        }
        else
        {
            var match = UnifiedTables(hmi.TagTables, hmi.TagTableGroups, Array.Empty<string>())
                .SelectMany(item => item.Table.Tags.Select(t => (Tag: t, item.Folders, Table: item.Table.Name)))
                .SingleOrDefault(item => HmiObjectId("hmiTag", item.Folders, item.Tag.Name, item.Table) == request.objectId);
            tag = match.Tag;
            if (tag == null) throw new InvalidOperationException("Tag introuvable. Relance tia_list_hmi_tags.");
            folders = match.Folders;
            table = match.Table;
            VerifyHmiFingerprint(request.expectedSha256,
                HmiFingerprint(request.objectId, ReadAttributes(tag, HmiTagFields)));
        }
        switch (request.mode)
        {
            case "internal":
                if (!create && hmi.Connections.Find(tag.Connection) != null)
                    throw new InvalidOperationException("La conversion d’un tag connecté en tag interne n’est pas prise en charge.");
                break;
            case "symbolic":
            case "absolute":
                if (hmi.Connections.Find(request.connection) == null)
                    throw new InvalidOperationException("Connexion IHM introuvable : " + request.connection);
                tag.Connection = request.connection;
                tag.AccessMode = request.mode == "symbolic" ? HmiAccessMode.SymbolicAccess : HmiAccessMode.AbsoluteAccess;
                if (request.mode == "symbolic") tag.PlcTag = request.plcTag;
                else tag.Address = request.address;
                break;
        }
        if (request.dataType != null)
        {
            tag.DataType = request.dataType;
            if (tag.DataType != request.dataType)
                throw new InvalidOperationException("Le type de tag WinCC relu est différent.");
        }
        return DescribeHmiTag(tag, tag.Name, folders, table);
    }

    private static TEvent HmiEvent<TEvent>(string value) where TEvent : struct, Enum
    {
        if (!Enum.TryParse(value, ignoreCase: true, out TEvent parsed) ||
            !Enum.IsDefined(typeof(TEvent), parsed) || parsed.ToString() == "None" ||
            !string.Equals(parsed.ToString(), value, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Événement WinCC inconnu : " + value);
        return parsed;
    }

    private static IHmiScript HmiEventScript(HmiScreen screen, Request request, bool create)
    {
        if (request.itemName == null)
        {
            var eventType = HmiEvent<HmiScreenEventType>(request.eventName);
            var handler = screen.EventHandlers.Find(eventType);
            return (handler ?? (create ? screen.EventHandlers.Create(eventType) : null))?.Script;
        }

        var button = screen.ScreenItems.Find(request.itemName) as HmiButton;
        if (button == null) throw new InvalidOperationException("Bouton WinCC introuvable : " + request.itemName);
        var buttonEvent = HmiEvent<HmiButtonEventType>(request.eventName);
        var buttonHandler = button.EventHandlers.Find(buttonEvent);
        return (buttonHandler ?? (create ? button.EventHandlers.Create(buttonEvent) : null))?.Script;
    }

    private object ScriptSnapshot(Request request, IHmiScript script, object validation = null)
    {
        if (script == null)
            return new { request.objectId, request.itemName, request.eventName, exists = false };
        return new
        {
            request.objectId, request.itemName, request.eventName, exists = true,
            source = script.ScriptCode, globalCode = script.GlobalDefinitionAreaScriptCode, asyncScript = script.Async,
            sha256 = ScriptFingerprint(request, script), validation
        };
    }

    private string ScriptFingerprint(Request request, IHmiScript script) =>
        HmiFingerprint(request.objectId, new { request.itemName, eventName = request.eventName.ToUpperInvariant(),
            script.ScriptCode, script.GlobalDefinitionAreaScriptCode, script.Async });

    private object ReadHmiScript(Unified hmi, Request request)
    {
        var screen = FindUnifiedScreen(hmi, request.objectId).Screen;
        return ScriptSnapshot(request, HmiEventScript(screen, request, create: false));
    }

    private object WriteHmiScript(Unified hmi, Request request)
    {
        var screen = FindUnifiedScreen(hmi, request.objectId).Screen;
        var prior = HmiEventScript(screen, request, create: false);
        if (prior != null) VerifyHmiFingerprint(request.expectedSha256, ScriptFingerprint(request, prior));
        else if (request.expectedSha256 != null) throw new InvalidOperationException("Le script n’existe plus.");

        var script = prior ?? HmiEventScript(screen, request, create: true);
        if (script == null) throw new InvalidOperationException("WinCC ne fournit pas de script pour cet événement.");
        script.ScriptCode = request.source;
        if (request.globalCode != null) script.GlobalDefinitionAreaScriptCode = request.globalCode;
        if (request.asyncScript.HasValue) script.Async = request.asyncScript.Value;
        var result = script.SyntaxCheck();
        var errors = result.Errors.ToArray();
        if (errors.Length != 0)
            throw new InvalidOperationException("Syntaxe JavaScript WinCC : " + string.Join(" | ", errors.Take(12)));
        if (NormalizeScript(script.ScriptCode) != NormalizeScript(request.source))
            throw new InvalidOperationException("Le code JavaScript a changé à la relecture.");
        return ScriptSnapshot(request, script, new { errors, warnings = result.Warnings.Take(12).ToArray() });
    }

    private static string NormalizeScript(string code) => code?.Replace("\r\n", "\n");
}

