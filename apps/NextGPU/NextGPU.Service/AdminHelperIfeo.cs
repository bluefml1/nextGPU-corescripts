using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace NextGPU.Service;

/// <summary>
/// Path-filtered IFEO for Steam-library helpers whose manifest requires Administrator.
/// Steam game EXEs stay on nextGPU-steam Play. Only leftover Admin helpers are redirected
/// to NextGPU.Launcher --ensure-admin-helper.
/// </summary>
internal static class AdminHelperIfeo
{
    internal const string DebuggerFlag = "--ensure-admin-helper";
    internal const string FilterPrefix = "NextGPUAdmin_";
    private const int MaxHelpers = 64;
    private const long MaxHelperBytes = 80L * 1024 * 1024;
    private const string IfeoRootPath =
        @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";

    public static void UnregisterAll(ILogger log)
    {
        int removed = 0;
        try
        {
            using RegistryKey? ifeoRoot = Registry.LocalMachine.OpenSubKey(IfeoRootPath, writable: true);
            if (ifeoRoot == null)
                return;

            foreach (string imageName in ifeoRoot.GetSubKeyNames())
            {
                using RegistryKey? imageKey = ifeoRoot.OpenSubKey(imageName, writable: true);
                if (imageKey == null)
                    continue;

                foreach (string subName in imageKey.GetSubKeyNames())
                {
                    if (!subName.StartsWith(FilterPrefix, StringComparison.OrdinalIgnoreCase))
                        continue;

                    using RegistryKey? filterKey = imageKey.OpenSubKey(subName, writable: true);
                    if (filterKey == null)
                        continue;

                    string? debugger = filterKey.GetValue("Debugger") as string;
                    if (string.IsNullOrWhiteSpace(debugger) ||
                        debugger.IndexOf("NextGPU.Launcher", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    filterKey.DeleteValue("Debugger", throwOnMissingValue: false);
                    removed++;
                }
            }

            log.LogInformation("Admin helper IFEO Debugger removed for {Count} filter(s)", removed);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Failed to remove Admin helper IFEO");
        }
    }

    public static List<string> EnsureForInstallDir(
        string? installDir,
        int appId,
        AllowlistService allowlist,
        ILogger log)
    {
        var registeredPaths = new List<string>();
        try
        {
            if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
                return registeredPaths;

            string root = Path.GetFullPath(installDir.TrimEnd('\\', '/'));
            string? gameExe = ResolveGameExe(allowlist, appId, root);
            string? launcher = ResolveLauncherPath();
            if (string.IsNullOrWhiteSpace(launcher))
            {
                log.LogWarning("Admin helper IFEO not registered: NextGPU.Launcher.exe not found.");
                return registeredPaths;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int registered = 0;

            foreach (GamePrereqStep step in GamePrereqDiscovery.Discover(root, log, appId))
            {
                if (registered >= MaxHelpers)
                    break;
                if (step.Kind != GamePrereqKind.RunProcess)
                    continue;
                if (!File.Exists(step.ProcessPath))
                    continue;
                if (!seen.Add(Path.GetFullPath(step.ProcessPath)))
                    continue;
                if (!ShouldIntercept(step.ProcessPath, gameExe, ignoreSize: true))
                    continue;
                if (!RegisterFilter(step.ProcessPath, launcher, log))
                    continue;
                registeredPaths.Add(Path.GetFullPath(step.ProcessPath));
                registered++;
            }

            foreach (string exe in EnumerateCandidateExes(root, log))
            {
                if (registered >= MaxHelpers)
                    break;
                string full;
                try { full = Path.GetFullPath(exe); }
                catch { continue; }
                if (!seen.Add(full))
                    continue;
                if (!ShouldIntercept(full, gameExe, ignoreSize: false))
                    continue;
                if (!RegisterFilter(full, launcher, log))
                    continue;
                registeredPaths.Add(full);
                registered++;
            }

            log.LogInformation(
                "Admin helper IFEO registered {Count} requireAdministrator helper(s) under {Dir}",
                registered, root);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Admin helper IFEO registration failed (fail-open)");
        }

        return registeredPaths;
    }

    public static bool IsAllowedHelperPath(string exe, AllowlistService allowlist)
    {
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            return false;
        if (LaunchPathUtil.IsRenterPath(exe))
            return false;

        string full;
        try { full = Path.GetFullPath(exe); }
        catch { return false; }

        if (!PeManifest.RequiresAdministrator(full))
            return false;

        string leaf = Path.GetFileName(full);
        if (leaf.Equals("steam.exe", StringComparison.OrdinalIgnoreCase) ||
            leaf.Equals("NextGPU.Launcher.exe", StringComparison.OrdinalIgnoreCase) ||
            leaf.Equals("SteamService.exe", StringComparison.OrdinalIgnoreCase) ||
            leaf.Equals("steamservice.exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string? dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrWhiteSpace(dir) && allowlist.IsKnownInstallDirectory(dir))
            return true;

        return full.Contains("\\steamapps\\common\\", StringComparison.OrdinalIgnoreCase);
    }

    public static IDisposable SuspendFilters(ILogger log, IEnumerable<string> targetExes)
    {
        var held = new List<IDisposable>();
        foreach (string exe in targetExes)
        {
            IDisposable? one = TrySuspendFilter(log, exe);
            if (one != null)
                held.Add(one);
        }
        return new SuspendGroup(held);
    }

    public static IDisposable? TrySuspendFilter(ILogger log, string targetExe)
    {
        try
        {
            string full = Path.GetFullPath(targetExe.Trim().Trim('"'));
            string imageName = Path.GetFileName(full);
            using RegistryKey? ifeoRoot = Registry.LocalMachine.OpenSubKey(IfeoRootPath, writable: true);
            if (ifeoRoot == null)
                return null;

            using RegistryKey? imageKey = ifeoRoot.OpenSubKey(imageName, writable: true);
            if (imageKey == null)
                return null;

            foreach (string subName in imageKey.GetSubKeyNames())
            {
                if (!subName.StartsWith(FilterPrefix, StringComparison.OrdinalIgnoreCase) &&
                    !subName.Equals("NextGPUSteamBin", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                using RegistryKey? filterKey = imageKey.OpenSubKey(subName, writable: true);
                if (filterKey == null)
                    continue;

                string? filterPath = filterKey.GetValue("FilterFullPath") as string;
                if (string.IsNullOrWhiteSpace(filterPath) ||
                    !string.Equals(Path.GetFullPath(filterPath), full, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string? debugger = filterKey.GetValue("Debugger") as string;
                if (string.IsNullOrWhiteSpace(debugger) ||
                    debugger.IndexOf("NextGPU.Launcher", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                filterKey.DeleteValue("Debugger", throwOnMissingValue: false);
                log.LogInformation("Admin helper IFEO Debugger suspended for {Path}", full);
                return new FilterDebuggerRestore(log, imageName, subName, debugger, filterPath);
            }
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Failed to suspend Admin helper IFEO for {Exe}", targetExe);
        }

        return null;
    }

    private static bool RegisterFilter(string exe, string launcher, ILogger log)
    {
        string full = Path.GetFullPath(exe);
        string imageName = Path.GetFileName(full);
        string filterName = FilterPrefix + StableId(full);
        string debugger = $"\"{launcher}\" {DebuggerFlag}";

        using RegistryKey ifeoRoot = Registry.LocalMachine.CreateSubKey(IfeoRootPath, writable: true)
            ?? throw new InvalidOperationException("IFEO root missing");
        using RegistryKey imageKey = ifeoRoot.CreateSubKey(imageName, writable: true)
            ?? throw new InvalidOperationException("IFEO image key missing");

        // Never put Debugger on the unfiltered image key. Same leaf can exist in
        // more than one library, and a parent Debugger would catch every copy.
        imageKey.DeleteValue("Debugger", throwOnMissingValue: false);
        imageKey.SetValue("UseFilter", 1, RegistryValueKind.DWord);

        using RegistryKey filterKey = imageKey.CreateSubKey(filterName, writable: true)
            ?? throw new InvalidOperationException("IFEO filter key missing");
        filterKey.SetValue("FilterFullPath", full, RegistryValueKind.String);
        filterKey.SetValue("Debugger", debugger, RegistryValueKind.String);
        log.LogInformation("Admin helper IFEO {Path} -> {Debugger}", full, debugger);
        return true;
    }

    private static IEnumerable<string> EnumerateCandidateExes(string root, ILogger log)
    {
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(root, "*.exe", SearchOption.AllDirectories);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Enumerate helper EXEs under {Dir} failed", root);
            yield break;
        }

        foreach (string file in files)
            yield return file;
    }

    private static bool ShouldIntercept(string exe, string? gameExe, bool ignoreSize)
    {
        try
        {
            var info = new FileInfo(exe);
            if (!info.Exists || info.Length <= 0)
                return false;
            if (!ignoreSize && info.Length > MaxHelperBytes)
                return false;

            string leaf = info.Name;
            if (leaf.Equals("steam.exe", StringComparison.OrdinalIgnoreCase) ||
                leaf.Equals("NextGPU.Launcher.exe", StringComparison.OrdinalIgnoreCase) ||
                leaf.Equals("SteamService.exe", StringComparison.OrdinalIgnoreCase) ||
                leaf.Equals("steamservice.exe", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(gameExe) &&
                string.Equals(Path.GetFullPath(exe), Path.GetFullPath(gameExe), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return PeManifest.RequiresAdministrator(exe);
        }
        catch
        {
            return false;
        }
    }

    private static string? ResolveGameExe(AllowlistService allowlist, int appId, string installDir)
    {
        if (appId != 0)
        {
            ResolvedApp? mapped = allowlist.Map(appId);
            if (mapped != null && !string.IsNullOrWhiteSpace(mapped.Exe) && File.Exists(mapped.Exe))
                return mapped.Exe;
        }

        return null;
    }

    private static string? ResolveLauncherPath()
    {
        string[] candidates =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "NextGPU", "Launcher", "NextGPU.Launcher.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "NextGPU", "Launcher", "NextGPU.Launcher.exe")
        };
        foreach (string candidate in candidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    private static string StableId(string fullPath)
    {
        unchecked
        {
            int hash = 23;
            foreach (char c in fullPath.ToUpperInvariant())
                hash = hash * 31 + c;
            return ((uint)hash).ToString("X8");
        }
    }

    private sealed class SuspendGroup : IDisposable
    {
        private readonly List<IDisposable> _held;
        private bool _disposed;

        public SuspendGroup(List<IDisposable> held) => _held = held;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            for (int i = _held.Count - 1; i >= 0; i--)
            {
                try { _held[i].Dispose(); }
                catch { /* restore is best-effort */ }
            }
        }
    }

    private sealed class FilterDebuggerRestore : IDisposable
    {
        private readonly ILogger _log;
        private readonly string _imageName;
        private readonly string _filterName;
        private readonly string _debugger;
        private readonly string _filterPath;
        private bool _disposed;

        public FilterDebuggerRestore(
            ILogger log,
            string imageName,
            string filterName,
            string debugger,
            string filterPath)
        {
            _log = log;
            _imageName = imageName;
            _filterName = filterName;
            _debugger = debugger;
            _filterPath = filterPath;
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
                using RegistryKey imageKey = ifeoRoot.CreateSubKey(_imageName, writable: true)
                    ?? throw new InvalidOperationException("IFEO image key missing");
                imageKey.SetValue("UseFilter", 1, RegistryValueKind.DWord);
                using RegistryKey filterKey = imageKey.CreateSubKey(_filterName, writable: true)
                    ?? throw new InvalidOperationException("IFEO filter key missing");
                filterKey.SetValue("FilterFullPath", _filterPath, RegistryValueKind.String);
                filterKey.SetValue("Debugger", _debugger, RegistryValueKind.String);
                _log.LogInformation("Admin helper IFEO Debugger restored for {Path}", _filterPath);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Failed to restore Admin helper IFEO Debugger for {Path}", _filterPath);
            }
        }
    }
}
