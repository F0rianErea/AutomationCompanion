using System;
using System.IO;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Alarm;

internal sealed partial class TiaReader
{
    private FileStream alarmPlanLock;
    private string alarmPlanToken;
    private int alarmPlanPid;

    private object LockAlarmPlan(Project project, TiaPortalProcess process, Request request)
    {
        if (process.Id != ownedPid || process.Mode != TiaPortalMode.WithoutUserInterface ||
            !string.Equals(process.ProjectPath?.FullName, RequireAbsolutePath(request.filePath),
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Ouvre la copie exacte avec tia_open_project_headless sur ce bridge.");
        if (alarmPlanLock != null)
            throw new InvalidOperationException("Une intervention est déjà en cours dans ce bridge.");
        string copy = process.ProjectPath.FullName;
        string folder = process.ProjectPath.Directory.Parent?.FullName ?? process.ProjectPath.DirectoryName;
        string lockName = ".automationcompanion-plan-" + ComputeHash(copy.ToUpperInvariant()).Substring(0, 20) + ".lock";
        try
        {
            // The kernel releases this lock if either the client or bridge stops.
            alarmPlanLock = new FileStream(Path.Combine(folder, lockName), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error)
        {
            throw new InvalidOperationException("Impossible de verrouiller la copie pour ce plan.", error);
        }

        alarmPlanToken = Guid.NewGuid().ToString("N");
        alarmPlanPid = process.Id;
        return new
        {
            token = alarmPlanToken,
            project = project.Name,
            copy,
            pid = process.Id,
            session = ownedSessionId,
            isModified = project.IsModified
        };
    }

    private void CheckAlarmPlanToken(Request request)
    {
        if (alarmPlanLock == null || request.pid != alarmPlanPid ||
            !string.Equals(request.planToken, alarmPlanToken, StringComparison.Ordinal))
            throw new InvalidOperationException("Le verrou d’intervention a été perdu. Rouvre la copie et reprends le plan.");
    }

    private void ReleaseAlarmPlan()
    {
        alarmPlanLock?.Dispose();
        alarmPlanLock = null;
        alarmPlanToken = null;
        alarmPlanPid = 0;
    }

    private object SaveRecoveredAlarm(Project project, PlcSoftware plc, Request request)
    {
        CheckAlarmPlanToken(request);
        var provider = plc.GetService<PlcAlarmTextProvider>();
        if (provider == null) throw new InvalidOperationException("Export d’alarmes indisponible.");
        string temp = MakeTempDirectory();
        try
        {
            using (var access = portal.ExclusiveAccess("AutomationCompanion : vérifier et enregistrer le plan"))
            {
                var workbook = ExportAlarmWorkbook(provider, project.LanguageSettings.ActiveLanguages.ToArray(),
                    temp, "recovery");
                var actual = FindAlarmRow(workbook, request.objectId);
                if (AlarmFingerprint(actual) != request.expectedSha256)
                    throw new InvalidOperationException("L’alarme a changé depuis la relecture. Le projet reste à enregistrer.");
                project.Save();
                return new { saved = true, sha256 = AlarmFingerprint(actual), texts = actual.Texts };
            }
        }
        finally { DeleteTempDirectory(temp); }
    }
}

