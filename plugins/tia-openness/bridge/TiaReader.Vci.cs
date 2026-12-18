using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.VersionControl;

internal sealed partial class TiaReader
{
    private object BackupSclBlock(Project project, DirectoryInfo projectDirectory, PlcSoftware plc, Request request)
    {
        using (portal.ExclusiveAccess("Codex — sauvegarde VCI d’un bloc SCL"))
        {
            var target = FindSclTarget(plc, request.objectId);
            string temp = MakeTempDirectory();
            try
            {
                var source = new FileInfo(Path.Combine(temp, "original.scl"));
                GenerateSource(target, source);
                string sourceSha256 = ComputeHash(File.ReadAllText(source.FullName, Encoding.UTF8));
                return ExportSclBackup(project, projectDirectory, target, request.workspaceName, sourceSha256);
            }
            finally
            {
                DeleteTempDirectory(temp);
            }
        }
    }

    private object ExportSclBackup(Project project, DirectoryInfo projectDirectory, PlcObject target,
        string workspaceName, string sourceSha256)
    {
        var vci = project.GetService<VersionControlInterface>();
        if (vci == null)
            throw new InvalidOperationException("TIA ne fournit pas le service VCI pour ce projet.");

        var workspaces = vci.WorkspaceGroup.Workspaces;
        string backupRoot;
        if (workspaceName != null)
        {
            var selected = workspaces.Find(workspaceName);
            if (selected == null)
                throw new InvalidOperationException("Workspace VCI introuvable. Workspaces disponibles : " +
                    string.Join(", ", workspaces.Select(workspace => workspace.Name)));
            if (selected.RootPath == null || !selected.RootPath.Exists)
                throw new InvalidOperationException("Le dossier racine du workspace VCI est inaccessible.");

            backupRoot = Path.Combine(selected.RootPath.FullName, "CodexBackups");
        }
        else
        {
            if (projectDirectory?.Parent == null)
                throw new InvalidOperationException("Indique un workspace VCI pour choisir la destination de la sauvegarde.");

            backupRoot = Path.Combine(projectDirectory.Parent.FullName, projectDirectory.Name + "_VCI_Backups");
        }

        string token = Guid.NewGuid().ToString("N");
        string safeName = new string(target.Name.Take(48).Select(character =>
            char.IsLetterOrDigit(character) || character == '_' || character == '-' ? character : '_').ToArray());
        var utc = DateTime.UtcNow;
        string folderName = utc.ToString("yyyyMMdd'T'HHmmssfff'Z'", System.Globalization.CultureInfo.InvariantCulture)
            + "_" + safeName + "_" + token;
        string exportRoot = MakeTempDirectory();
        try
        {
            var workspace = workspaces.Create("CodexBackup_" + token, new DirectoryInfo(exportRoot));
            string format;
            try
            {
                var formats = workspace.GetSupportedFileFormats(target.Block).ToArray();
                format = formats.FirstOrDefault(value => string.Equals(value, "SimaticML",
                    StringComparison.OrdinalIgnoreCase));
                if (format == null)
                    throw new InvalidOperationException("TIA ne propose pas l’export XML VCI pour ce bloc. Formats disponibles : " +
                        string.Join(", ", formats));

                var mapped = workspace.ExportObject(target.Block, new DirectoryInfo(@"\"), "block", format);
                if (mapped == null)
                    throw new InvalidOperationException("TIA n’a pas confirmé l’export VCI du bloc.");
            }
            finally
            {
                // Remove only the temporary mapping. The project's existing workspaces are untouched.
                workspace.Delete();
            }

            var xml = new FileInfo(Path.Combine(exportRoot, "block.xml"));
            if (!xml.Exists || xml.Length == 0)
                throw new InvalidOperationException("Le fichier XML de sauvegarde VCI est absent ou vide.");

            string final = Path.Combine(backupRoot, folderName);
            string pending = Path.Combine(backupRoot, ".pending-" + token);
            Directory.CreateDirectory(pending);
            try
            {
                const string exportFile = "block.xml";
                string saved = Path.Combine(pending, exportFile);
                xml.CopyTo(saved, overwrite: false);
                var backup = new
                {
                    project = project.Name,
                    id = ObjectId(target),
                    item = Describe(target),
                    blockNumber = target.Block.Number,
                    sourceSha256,
                    createdUtc = utc.ToString("o"),
                    workspace = workspaceName,
                    directory = final,
                    format,
                    file = Path.Combine(final, exportFile),
                    fileSha256 = FileSha256(saved)
                };
                File.WriteAllText(Path.Combine(pending, "manifest.json"), json.Serialize(backup), new UTF8Encoding(false));

                // Publish the files together. Directory.Move refuses an existing destination.
                Directory.Move(pending, final);
                return backup;
            }
            finally
            {
                if (Directory.Exists(pending)) DeleteTempDirectory(pending);
            }
        }
        finally
        {
            DeleteTempDirectory(exportRoot);
        }
    }

    private static string FileSha256(string path)
    {
        using (var stream = File.OpenRead(path))
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }
}
