using System.Diagnostics;
using System.ServiceProcess;
using Microsoft.Extensions.Logging;

namespace NextGPU.Service;

/// <summary>
/// Ensures Valve's "Steam Client Service" is installed, up to date, set to Automatic,
/// and running under LocalSystem so that Steam launched as non-admin nextGPU-steam
/// never triggers a UAC prompt for Steam Client Service.
/// </summary>
public static class SteamClientServiceEnsurer
{
    private const string ServiceName = "Steam Client Service";
    internal const string SteamBinServiceExe = @"C:\Program Files (x86)\Steam\bin\steamservice.exe";
    internal const string CommonSteamServiceExe = @"C:\Program Files (x86)\Common Files\Steam\SteamService.exe";

    public static void EnsureReady(ILogger log)
    {
        try
        {
            bool hasBin = File.Exists(SteamBinServiceExe);
            bool hasCommon = File.Exists(CommonSteamServiceExe);
            if (!hasBin && !hasCommon)
            {
                log.LogDebug("Steam Client Service binaries not found; skipping ensure.");
                return;
            }

            bool serviceExists = ServiceExists();
            bool running = IsServiceRunning();
            bool binaryOutOfDate = hasBin && (!hasCommon || FilesDiffer(SteamBinServiceExe, CommonSteamServiceExe));

            // Cheap path: already Running and the client copy matches the service image.
            if (serviceExists && running && !binaryOutOfDate)
            {
                log.LogInformation(
                    "{Service} already current and Running; skip repair.",
                    ServiceName);
                return;
            }

            if (!serviceExists || binaryOutOfDate)
            {
                if (hasBin)
                {
                    log.LogInformation(
                        "Repairing Steam Client Service (exists={Exists}, outOfDate={OutOfDate}) via {Exe} /install",
                        serviceExists, binaryOutOfDate, SteamBinServiceExe);
                    using (SteamServiceIfeo.TrySuspendBinDebugger(log))
                    {
                        RunHidden(SteamBinServiceExe, "/install", 30_000, log);
                    }
                }
            }

            // Ensure startup type is Automatic so Windows starts it on boot.
            RunHidden("sc.exe", $"config \"{ServiceName}\" start= auto", 10_000, log);

            using var sc = new ServiceController(ServiceName);
            sc.Refresh();
            if (sc.Status != ServiceControllerStatus.Running &&
                sc.Status != ServiceControllerStatus.StartPending)
            {
                log.LogInformation("Starting {Service} (current status: {Status})...", ServiceName, sc.Status);
                sc.Start();
            }

            if (sc.Status != ServiceControllerStatus.Running)
            {
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
            }

            sc.Refresh();
            log.LogInformation("{Service} status: {Status}", ServiceName, sc.Status);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Steam Client Service ensure failed (fail-open)");
        }
    }

    private static bool ServiceExists()
    {
        try
        {
            using var sc = new ServiceController(ServiceName);
            _ = sc.Status;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsServiceRunning()
    {
        try
        {
            using var sc = new ServiceController(ServiceName);
            return sc.Status == ServiceControllerStatus.Running;
        }
        catch
        {
            return false;
        }
    }

    private static bool FilesDiffer(string a, string b)
    {
        try
        {
            var ia = new FileInfo(a);
            var ib = new FileInfo(b);
            return ia.Length != ib.Length || ia.LastWriteTimeUtc != ib.LastWriteTimeUtc;
        }
        catch
        {
            return true;
        }
    }

    private static void RunHidden(string fileName, string arguments, int timeoutMs, ILogger log)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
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
            log.LogWarning("{File} {Args} timed out after {Ms}ms", fileName, arguments, timeoutMs);
            return;
        }

        if (proc.ExitCode != 0)
        {
            string err = proc.StandardError.ReadToEnd().Trim();
            log.LogWarning("{File} {Args} exited with {Code}: {Err}", fileName, arguments, proc.ExitCode, err);
        }
    }
}
