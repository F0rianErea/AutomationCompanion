using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Siemens.Engineering;
using Siemens.Engineering.SW;

internal sealed partial class TiaReader
{
    private TiaPortal ownedPortal;
    private int ownedPid;
    private string ownedSessionId;

    private object Doctor()
    {
        string sessionsError = null;
        object[] sessions = Array.Empty<object>();
        try
        {
            sessions = TiaPortal.GetProcesses().Select(process => (object)new
            {
                pid = process.Id, projectFile = process.ProjectPath?.Name,
                mode = process.Mode.ToString(), owned = process.Id == ownedPid
            }).ToArray();
        }
        catch (EngineeringException error) { sessionsError = error.Message; }

        return new
        {
            bridgeVersion = Assembly.GetExecutingAssembly().GetName().Version.ToString(),
            apiVersion = typeof(TiaPortal).Assembly.GetName().Version.ToString(),
            step7ApiVersion = typeof(PlcSoftware).Assembly.GetName().Version.ToString(),
            processIs64Bit = Environment.Is64BitProcess,
            writeEnabled = Program.WriteEnabled,
            attachedPid = attachedPid == 0 ? (int?)null : attachedPid,
            ownedPid = ownedPid == 0 ? (int?)null : ownedPid,
            sessions,
            sessionsError
        };
    }

    private object OpenHeadlessProject(Request request)
    {
        var file = new FileInfo(RequireAbsolutePath(request.filePath));
        if (!file.Exists || !file.Extension.Equals(".ap21", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Indique le chemin absolu d’un projet TIA V21 .ap21 existant.");

        if (ownedPortal != null)
        {
            var current = ownedPortal.Projects.SingleOrDefault();
            if (string.Equals(current?.Path.FullName, file.FullName, StringComparison.OrdinalIgnoreCase))
                return DescribeOwnedProject(current, true);
            throw new InvalidOperationException("Ferme d’abord la session sans interface ouverte par ce bridge.");
        }

        if (TiaPortal.GetProcesses().Any(process =>
            string.Equals(process.ProjectPath?.FullName, file.FullName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Le projet est déjà ouvert. Utilise son PID ou sélectionne une autre copie.");

        return StartOwnedProject(instance => instance.Projects.Open(file));
    }

    private object CreateHeadlessProject(Request request)
    {
        if (!Program.WriteEnabled)
            throw new InvalidOperationException("La création de projet requiert le mode écriture Openness.");
        if (ownedPortal != null)
            throw new InvalidOperationException("Ferme d’abord la session sans interface ouverte par ce bridge.");
        var parent = new DirectoryInfo(RequireAbsolutePath(request.outputPath));
        string name = request.name;
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.EndsWith(".", StringComparison.Ordinal) ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Indique un nom de projet valide.");
        var target = Path.Combine(parent.FullName, name);
        if (!parent.Exists || Directory.Exists(target) || File.Exists(target))
            throw new InvalidOperationException("Indique un nom de projet libre dans un dossier existant.");
        return StartOwnedProject(instance => instance.Projects.Create(parent, name));
    }

    private object StartOwnedProject(Func<TiaPortal, Project> open)
    {
        var instance = new TiaPortal(TiaPortalMode.WithoutUserInterface);
        try
        {
            var project = open(instance);
            ownedPid = instance.GetCurrentProcess().Id;
            ownedSessionId = Guid.NewGuid().ToString("N");
            ownedPortal = instance;
            return DescribeOwnedProject(project, false);
        }
        catch
        {
            instance.Dispose();
            throw;
        }
    }

    private object DescribeOwnedProject(Project project, bool reused) => new
    {
        pid = ownedPid,
        project = project.Name,
        projectFile = project.Path.FullName,
        mode = TiaPortalMode.WithoutUserInterface.ToString(),
        reused
    };

    private object CloseHeadlessProject(Request request)
    {
        if (request.save && !Program.WriteEnabled)
            throw new InvalidOperationException("L'enregistrement du projet requiert le mode écriture Openness.");
        if (alarmPlanPid == request.pid)
            throw new InvalidOperationException("Une intervention est en cours sur cette copie.");
        if (ownedPortal == null || request.pid != ownedPid)
            throw new InvalidOperationException("Ce PID ne désigne pas une session créée par ce bridge.");
        var project = ownedPortal.Projects.SingleOrDefault();
        if (request.discardChanges && request.save)
            throw new ArgumentException("Choisis soit l’enregistrement, soit l’abandon des modifications.");

        bool saved = false;
        if (project?.IsModified == true && !request.discardChanges)
        {
            if (!request.save)
                throw new InvalidOperationException("La copie a des modifications. Indique save ou discardChanges explicitement.");
            project.Save();
            saved = true;
        }

        if (attachedPid == ownedPid) Detach();
        var instance = ownedPortal;
        ownedPortal = null;
        ownedPid = 0;
        ownedSessionId = null;
        instance.Dispose();
        return new { pid = request.pid, closed = true, saved };
    }

    private static string RequireAbsolutePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Indique un chemin absolu.");
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root) || root.Length < 3 || root.EndsWith(":", StringComparison.Ordinal) ||
            path.StartsWith(@"\\.\", StringComparison.Ordinal))
            throw new ArgumentException("Indique un chemin absolu.");
        return Path.GetFullPath(path);
    }

    private void Detach()
    {
        var previous = portal;
        portal = null;
        attachedPid = 0;
        if (previous != ownedPortal) previous?.Dispose();
    }
}

