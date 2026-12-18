using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Xml.Linq;
using Siemens.Engineering;
using Siemens.Engineering.Cax;

internal sealed partial class TiaReader
{
    private const long MaxAmlBytes = 64L * 1024 * 1024;

    private static FileInfo AmlFile(string path)
    {
        var file = new FileInfo(RequireAbsolutePath(path));
        if (!file.Extension.Equals(".aml", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Indique un fichier AutomationML .aml.");
        return file;
    }

    private static (FileInfo File, XDocument Document, string Sha256) ReadAml(string path)
    {
        var file = AmlFile(path);
        using (var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var hash = SHA256.Create())
        {
            var document = ReadEngineeringXml(file, MaxAmlBytes);
            if (document.Root?.Name.LocalName != "CAEXFile")
                throw new InvalidOperationException("La racine XML doit être CAEXFile.");
            return (file, document, BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", ""));
        }
    }

    private static object InspectAml((FileInfo File, XDocument Document, string Sha256) aml)
    {
        var root = aml.Document.Root;
        var hierarchies = root.Elements().Where(element => element.Name.LocalName == "InstanceHierarchy").ToArray();
        return new
        {
            filePath = aml.File.FullName, sha256 = aml.Sha256, size = aml.File.Length,
            schemaVersion = (string)root.Attribute("SchemaVersion"),
            hierarchyCount = hierarchies.Length,
            hierarchies = hierarchies.Take(50).Select(hierarchy => new
            {
                name = (string)hierarchy.Attribute("Name"),
                topLevel = hierarchy.Elements().Where(element => element.Name.LocalName == "InternalElement")
                    .Take(100).Select(element => (string)element.Attribute("Name")).ToArray()
            }).ToArray(),
            internalElements = root.Descendants().Count(element => element.Name.LocalName == "InternalElement")
        };
    }

    private object UseAml(Project project, TiaPortalProcess process, string projectKey, Request request)
    {
        if (request.operation == "importAml") RequireHardwareWriteCopy(process, request);
        var provider = project.GetService<CaxProvider>();
        if (provider == null) throw new InvalidOperationException("TIA ne fournit pas le service CAx sur ce projet.");
        if (request.operation == "importAml")
        {
            if (project.IsModified)
                throw new InvalidOperationException("Ouvre une copie fraîche pour isoler les effets de l’import CAx.");
            var folder = MakeTempDirectory();
            try
            {
                var input = AmlFile(request.amlPath);
                if (input.Length > MaxAmlBytes)
                    throw new InvalidOperationException("Le fichier AML est trop volumineux.");
                var staged = Path.Combine(folder, input.Name);
                File.Copy(input.FullName, staged);
                var aml = ReadAml(staged);
                if (!string.Equals(request.expectedSha256, aml.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Le fichier AML a changé depuis l’aperçu.");
                // Siemens CAx import is not permitted under ExclusiveAccess.
                var result = provider.Import(aml.File, CaxImportOptions.RetainTiaDevice);
                return new { project = project.Name, input = input.FullName, aml.Sha256, saved = false,
                    conflictStrategy = "RetainTiaDevice", modified = project.IsModified, transfer = CaxResult(result) };
            }
            finally { Directory.Delete(folder, recursive: true); }
        }

        var output = AmlFile(request.outputPath);
        if (output.Exists || !output.Directory.Exists)
            throw new InvalidOperationException("Choisis un nouveau fichier AML dans un dossier existant.");
        var temp = MakeTempDirectory();
        try
        {
            var staged = new FileInfo(Path.Combine(temp, output.Name));
            TransferResult result;
            if (request.objectId == null)
                result = provider.Export(project, staged);
            else
            {
                var target = HardwareDevices(project).SingleOrDefault(item =>
                    HardwareDeviceId(item.Device, item.Folders, projectKey) == request.objectId);
                if (target.Device == null)
                    throw new InvalidOperationException("Équipement introuvable. Relance tia_list_devices.");
                result = provider.Export(target.Device, staged);
            }
            if (result.ErrorCount != 0 || result.State == TransferResultState.Error || !staged.Exists)
                return new { project = project.Name, written = false, transfer = CaxResult(result) };
            var summary = ReadAml(staged.FullName);
            File.Copy(staged.FullName, output.FullName, overwrite: false);
            return new { project = project.Name, written = true, outputPath = output.FullName, summary.Sha256,
                transfer = CaxResult(result) };
        }
        finally { Directory.Delete(temp, recursive: true); }
    }

    private static IEnumerable<TransferResultMessage> CaxMessages(IEnumerable<TransferResultMessage> messages)
    {
        foreach (var message in messages)
        {
            yield return message;
            foreach (var child in CaxMessages(message.Messages)) yield return child;
        }
    }

    private static object CaxResult(TransferResult result)
    {
        var messages = CaxMessages(result.Messages).Take(101).ToArray();
        return new
        {
            succeeded = result.ErrorCount == 0 && result.State != TransferResultState.Error,
            state = result.State.ToString(), errorCount = result.ErrorCount, warningCount = result.WarningCount,
            messagesTruncated = messages.Length > 100,
            messages = messages.Take(100).Select(message => new
            {
                state = message.State.ToString(), message = message.Message
            }).ToArray()
        };
    }

    private void RequireHardwareWriteCopy(TiaPortalProcess process, Request request)
    {
        if (!Program.WriteEnabled ||
            process.Id != ownedPid || process.Mode != TiaPortalMode.WithoutUserInterface ||
            !string.Equals(process.ProjectPath?.FullName, RequireAbsolutePath(request.filePath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Indique le chemin exact de la copie ouverte par tia_open_project_headless en mode écriture.");
    }
}
