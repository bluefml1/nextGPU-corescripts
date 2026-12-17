using System.Diagnostics;
using System.ServiceProcess;
using Microsoft.Extensions.Logging;

namespace NextGPU.Service;

/// <summary>
/// Installs and starts BattlEye Service as LocalSystem before Steam Play.
/// Discovery is folder/file based under the game install dir — no AppID or title list.
/// nextGPU-steam cannot create BEService; the vendor Install_BattlEye helper can.
/// </summary>
internal static class BattlEyeServiceEnsurer
{
    private const string ServiceName = "BEService";
    private const string DriverServiceName = "BEDaisy";
    private const int InstallTimeoutMs = 60_000;
    private const int StartWaitSeconds = 15;

    public static void EnsureForInstallDir(string installDir, GamePrereqStatusWriter status, ILogger log)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
                return;

            string root = Path.GetFullPath(installDir);
            List<string> installers = FindInstallers(root);
            if (installers.Count == 0)
            {
                log.LogDebug("No BattlEye installer under {Dir}; skip BEService ensure.", root);
                return;
            }

            status.Write(new GamePrereqStatusDto
            {
                Phase = "running",
                InstallDir = root,
                Current = "BattlEye Service",
                Message = "ensuring BEService"
            });

            bool exists = ServiceExists(ServiceName);
            bool running = exists && IsServiceRunning(ServiceName);
            if (exists && running)
            {
                status.Log("INFO", "BEService already Running; skip BattlEye install.");
                TryStartDriver(status);
                return;
            }

            if (!exists)
            {
                status.Log("INFO", $"BEService missing; running {installers.Count} BattlEye installer(s) as LocalSystem.");
                foreach (string installer in installers)
                {
                    if (ServiceExists(ServiceName))
                        break;
                    RunInstaller(installer, status, log);
                }
            }

            if (!ServiceExists(ServiceName))
            {
                status.Log("WARN", "BEService still missing after BattlEye installer (fail-open).");
                return;
            }

            StartServiceIfNeeded(ServiceName, status);
            TryStartDriver(status);
            status.Log("INFO", $"BEService status: {ReadStatus(ServiceName)}");
        }
        catch (Exception ex)
        {
            status.Log("WARN", $"BattlEye Service ensure failed (fail-open): {ex.Message}");
            log.LogWarning(ex, "BattlEye Service ensure failed (fail-open)");
        }
    }

    private static List<string> FindInstallers(string installDir)
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (string file in Directory.EnumerateFiles(installDir, "Install_BattlEye*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(file);
                if (!ext.Equals(".bat", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
                    ext.Length != 0)
                {
                    continue;
                }

                string full;
                try { full = Path.GetFullPath(file); }
                catch { continue; }

                if (!IsUnderRoot(full, installDir))
                    continue;
                if (seen.Add(full))
                    found.Add(full);
            }
        }
        catch (Exception)
        {
            // Missing BattlEye files: caller treats empty as skip.
        }

        found.Sort(StringComparer.OrdinalIgnoreCase);
        return found;
    }

    private static bool IsUnderRoot(string path, string root)
    {
        string prefix = root.TrimEnd('\\') + "\\";
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
               || path.Equals(root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    private static void RunInstaller(string installer, GamePrereqStatusWriter status, ILogger log)
    {
        string cwd = Path.GetDirectoryName(installer) ?? "";
        string ext = Path.GetExtension(installer);
        string fileName;
        string arguments;
        if (ext.Equals(".bat", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            fileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            arguments = $"/c \"\"{installer}\"\"";
        }
        else
        {
            fileName = installer;
            arguments = "";
        }

        status.Log("INFO", $"Run BattlEye installer: {installer}");
        RunHidden(fileName, arguments, cwd, InstallTimeoutMs, status, log);
    }

    private static void StartServiceIfNeeded(string serviceName, GamePrereqStatusWriter status)
    {
        using var sc = new ServiceController(serviceName);
        sc.Refresh();
        if (sc.Status == ServiceControllerStatus.Running)
            return;

        if (sc.Status != ServiceControllerStatus.StartPending)
        {
            status.Log("INFO", $"Starting {serviceName} (current status: {sc.Status})...");
            sc.Start();
        }

        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(StartWaitSeconds));
        sc.Refresh();
        status.Log("INFO", $"{serviceName} status: {sc.Status}");
    }

    private static void TryStartDriver(GamePrereqStatusWriter status)
    {
        if (!ServiceExists(DriverServiceName) || IsServiceRunning(DriverServiceName))
            return;

        try
        {
            StartServiceIfNeeded(DriverServiceName, status);
        }
        catch (Exception ex)
        {
            status.Log("WARN", $"BEDaisy start failed (fail-open): {ex.Message}");
        }
    }

    private static bool ServiceExists(string serviceName)
    {
        try
        {
            using var sc = new ServiceController(serviceName);
            _ = sc.Status;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsServiceRunning(string serviceName)
    {
        try
        {
            using var sc = new ServiceController(serviceName);
            return sc.Status == ServiceControllerStatus.Running;
        }
        catch
        {
            return false;
        }
    }

    private static string ReadStatus(string serviceName)
    {
        try
        {
            using var sc = new ServiceController(serviceName);
            return sc.Status.ToString();
        }
        catch
        {
            return "missing";
        }
    }

    private static void RunHidden(
        string fileName,
        string arguments,
        string cwd,
        int timeoutMs,
        GamePrereqStatusWriter status,
        ILogger log)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = Directory.Exists(cwd) ? cwd : "",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };
        proc.Start();
        if (!proc.WaitForExit(timeoutMs))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            status.Log("WARN", $"{fileName} {arguments} timed out after {timeoutMs}ms");
            return;
        }

        string stdout = proc.StandardOutput.ReadToEnd().Trim();
        string stderr = proc.StandardError.ReadToEnd().Trim();
        if (proc.ExitCode != 0)
        {
            status.Log("WARN", $"{Path.GetFileName(fileName)} exited with {proc.ExitCode}: {stderr}");
            log.LogWarning("BattlEye installer exited {Code}: {Err}", proc.ExitCode, stderr);
            return;
        }

        if (!string.IsNullOrWhiteSpace(stdout))
            status.Log("INFO", $"BattlEye installer: {stdout}");
    }
}
