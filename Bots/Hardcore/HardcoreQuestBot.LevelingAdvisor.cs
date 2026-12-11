using System.Diagnostics;
using System.IO;
using Styx.Helpers;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private Process? _levelingAdvisor;

    private void StartLevelingAdvisor()
    {
        try
        {
            var script = Path.Combine(Logging.ApplicationPath, "Tools", "HardcoreAdvisor", "Invoke-LevelingAdvisor.ps1");
            if (!File.Exists(script)) { Logging.Write("[Hardcore] Leveling advisor unavailable; using local goals."); return; }
            var directory = Path.Combine(Logging.ApplicationPath, "Hardcore");
            Directory.CreateDirectory(directory);
            var programFiles = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var pwsh = Path.Combine(programFiles, "PowerShell", "7", "pwsh.exe");
            if (!File.Exists(pwsh)) pwsh = "pwsh.exe";
            var start = new ProcessStartInfo(pwsh) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Logging.ApplicationPath };
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-File", script, "-Directory", directory, "-ParentId", Environment.ProcessId.ToString() })
                start.ArgumentList.Add(arg);
            _levelingAdvisor = Process.Start(start);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        { Logging.Write("[Hardcore] Leveling advisor unavailable; using local goals."); }
    }

    private void StopLevelingAdvisor()
    {
        var process = _levelingAdvisor;
        _levelingAdvisor = null;
        if (process == null) return;
        try { if (!process.HasExited) process.Kill(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally { process.Dispose(); }
    }
}
