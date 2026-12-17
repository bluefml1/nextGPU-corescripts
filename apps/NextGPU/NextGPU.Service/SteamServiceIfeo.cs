using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace NextGPU.Service;

/// <summary>
/// Path-filtered IFEO for Steam\bin\SteamService.exe only.
/// The running service image is also named steamservice.exe under Common Files\Steam;
/// an unfiltered Debugger on that image name can break service start.
/// </summary>
internal static class SteamServiceIfeo
{
    internal const string ImageName = "SteamService.exe";
    internal const string FilterSubKeyName = "NextGPUSteamBin";
    internal const string BinFullPath = @"C:\Program Files (x86)\Steam\bin\SteamService.exe";
    internal const string DebuggerFlag = "--ensure-steam-client-service";

    private const string IfeoRootPath =
        @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";

    public static void Unregister(ILogger log)
    {
        try
        {
            using RegistryKey? ifeoRoot = Registry.LocalMachine.OpenSubKey(IfeoRootPath, writable: true);
            if (ifeoRoot == null)
                return;

            using RegistryKey? imageKey = ifeoRoot.OpenSubKey(ImageName, writable: true);
            if (imageKey == null)
                return;

            using RegistryKey? filterKey = imageKey.OpenSubKey(FilterSubKeyName, writable: true);
            if (filterKey == null)
                return;

            filterKey.DeleteValue("Debugger", throwOnMissingValue: false);
            log.LogInformation("SteamService IFEO Debugger removed for {Path}", BinFullPath);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Failed to remove SteamService IFEO");
        }
    }

    public static void EnsureRegistered(ILogger log)
    {
        try
        {
            string? launcher = ResolveLauncherPath();
            if (string.IsNullOrWhiteSpace(launcher))
            {
                log.LogWarning("SteamService IFEO not registered: NextGPU.Launcher.exe not found.");
                return;
            }

            using RegistryKey ifeoRoot = Registry.LocalMachine.CreateSubKey(IfeoRootPath, writable: true)
                ?? throw new InvalidOperationException("IFEO root missing");
            using RegistryKey imageKey = ifeoRoot.CreateSubKey(ImageName, writable: true)
                ?? throw new InvalidOperationException("IFEO SteamService.exe key missing");

            // Never put Debugger on the unfiltered image key.
            imageKey.DeleteValue("Debugger", throwOnMissingValue: false);
            imageKey.SetValue("UseFilter", 1, RegistryValueKind.DWord);

            using RegistryKey filterKey = imageKey.CreateSubKey(FilterSubKeyName, writable: true)
                ?? throw new InvalidOperationException("IFEO SteamService filter key missing");
            filterKey.SetValue("FilterFullPath", BinFullPath, RegistryValueKind.String);
            string debugger = $"\"{launcher}\" {DebuggerFlag}";
            filterKey.SetValue("Debugger", debugger, RegistryValueKind.String);
            log.LogInformation("SteamService IFEO registered for {Path} -> {Debugger}", BinFullPath, debugger);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Failed to register SteamService IFEO (fail-open)");
        }
    }

    public static IDisposable? TrySuspendBinDebugger(ILogger log)
    {
        try
        {
            using RegistryKey? ifeoRoot = Registry.LocalMachine.OpenSubKey(IfeoRootPath, writable: true);
            if (ifeoRoot == null)
                return null;

            using RegistryKey? imageKey = ifeoRoot.OpenSubKey(ImageName, writable: true);
            if (imageKey == null)
                return null;

            using RegistryKey? filterKey = imageKey.OpenSubKey(FilterSubKeyName, writable: true);
            if (filterKey == null)
                return null;

            object? raw = filterKey.GetValue("Debugger");
            string? debugger = raw as string;
            if (string.IsNullOrWhiteSpace(debugger))
                return null;
            if (debugger.IndexOf("NextGPU.Launcher", StringComparison.OrdinalIgnoreCase) < 0
                && debugger.IndexOf(DebuggerFlag, StringComparison.OrdinalIgnoreCase) < 0)
            {
                return null;
            }

            filterKey.DeleteValue("Debugger", throwOnMissingValue: false);
            log.LogInformation("SteamService IFEO Debugger suspended for {Path}", BinFullPath);
            return new FilterDebuggerRestore(log, debugger);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Failed to suspend SteamService IFEO Debugger");
            return null;
        }
    }

    private static string? ResolveLauncherPath()
    {
        string[] candidates =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "NextGPU", "Launcher", "NextGPU.Launcher.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "NextGPU", "Launcher", "NextGPU.Launcher.exe"),
            Path.Combine(AppContext.BaseDirectory, "NextGPU.Launcher.exe")
        };
        foreach (string candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    private sealed class FilterDebuggerRestore : IDisposable
    {
        private readonly ILogger _log;
        private readonly string _debugger;
        private bool _disposed;

        public FilterDebuggerRestore(ILogger log, string debugger)
        {
            _log = log;
            _debugger = debugger;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            try
            {
                using RegistryKey ifeoRoot = Registry.LocalMachine.CreateSubKey(IfeoRootPath, writable: true)
                    ?? throw new InvalidOperationException("IFEO root missing");
                using RegistryKey imageKey = ifeoRoot.CreateSubKey(ImageName, writable: true)
                    ?? throw new InvalidOperationException("IFEO SteamService.exe key missing");
                imageKey.SetValue("UseFilter", 1, RegistryValueKind.DWord);
                using RegistryKey filterKey = imageKey.CreateSubKey(FilterSubKeyName, writable: true)
                    ?? throw new InvalidOperationException("IFEO SteamService filter key missing");
                filterKey.SetValue("FilterFullPath", BinFullPath, RegistryValueKind.String);
                filterKey.SetValue("Debugger", _debugger, RegistryValueKind.String);
                _log.LogInformation("SteamService IFEO Debugger restored for {Path}", BinFullPath);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Failed to restore SteamService IFEO Debugger; re-run Register-NextGpuSteamServiceIfeo.ps1");
            }
        }
    }
}
