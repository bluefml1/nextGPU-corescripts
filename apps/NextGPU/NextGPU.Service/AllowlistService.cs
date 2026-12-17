using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Timer = System.Threading.Timer;

namespace NextGPU.Service;

public sealed class LaunchResult
{
    public bool Ok { get; set; }
    public uint Pid { get; set; }
    public string? Error { get; set; }
}

public sealed class ResolvedApp
{
    public required string Exe { get; init; }
    public string Args { get; init; } = "";
    public string WorkingDir { get; init; } = "";
    public AppKind Kind { get; init; } = AppKind.Exe;
    public bool RunAsAdmin { get; init; }
}

public enum AppKind
{
    Exe,
    PlayniteStart,
}

public sealed class AllowlistService
{
    private readonly ILogger<AllowlistService> _log;
    private readonly string _resolvedTxtPath;
    private readonly string _resolvedJsonPath;
    private readonly Dictionary<int, ResolvedApp> _appMap = new();
    /// <summary>
    /// IFEO game EXEs resolved from @ADMIN install dirs (Steam steam.exe -applaunch | installDir).
    /// Key = normalized full path of the game binary.
    /// </summary>
    private readonly Dictionary<string, (int AppId, ResolvedApp App)> _adminGameByExe =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private readonly Timer _fallbackTimer;
    private FileSystemWatcher? _watcher;
    private bool _initialized;

    private static readonly Regex AdminMarkerRegex = new(@"\s@ADMIN\b", RegexOptions.Compiled);

    private static readonly HashSet<string> LauncherExeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam.exe", "steamwebhelper.exe",
        "EpicGamesLauncher.exe", "EOSOverlayRenderer-Win64-Shipping.exe"
    };

    private static readonly string[] InstallDirExeSkipPatterns =
    {
        "UnityCrashHandler", "CrashReport", "crashpad", "uninstall",
        "vcredist", "vc_redist", "dxsetup", "DirectX", "redistributable",
        "install", "setup"
    };

    public AllowlistService(ILogger<AllowlistService> log)
    {
        _log = log;
        string configDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Sunshine", "config");
        _resolvedTxtPath = Path.Combine(configDir, "resolved-appids.txt");
        _resolvedJsonPath = Path.Combine(configDir, "resolved-appids.json");

        _fallbackTimer = new Timer(_ => RefreshMap(), null, Timeout.Infinite, Timeout.Infinite);
    }

    private void EnsureInitialized()
    {
        if (_initialized) return;
        lock (_lock)
        {
            if (_initialized) return;
            _initialized = true;

            string? dir = Path.GetDirectoryName(_resolvedTxtPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                try
                {
                    _watcher = new FileSystemWatcher(dir)
                    {
                        Filter = Path.GetFileName(_resolvedTxtPath),
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size,
                        EnableRaisingEvents = true
                    };
                    _watcher.Changed += OnWatcherChanged;
                    _log.LogInformation("AllowlistService watching {Path}", _resolvedTxtPath);
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "AllowlistService could not create FileSystemWatcher");
                }
            }
            else
            {
                _log.LogWarning("Sunshine config dir not found, skipping watcher ({Path})", _resolvedTxtPath);
            }

            try
            {
                RefreshMap();
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "AllowlistService initial load failed");
            }
        }
    }

    private void OnWatcherChanged(object sender, FileSystemEventArgs e)
    {
        _log.LogDebug("FileSystemWatcher triggered: {ChangeType} {FullPath}", e.ChangeType, e.FullPath);
        _fallbackTimer.Change(500, Timeout.Infinite);
    }

    public ResolvedApp? Map(int appId)
    {
        EnsureInitialized();
        lock (_lock)
        {
            return _appMap.TryGetValue(appId, out var app) ? app : null;
        }
    }

    /// <summary>
    /// Playnite / SteamDB use the Steam AppID (e.g. 11020); Sunshine stores a different AppID
    /// (e.g. 46761822) for the same game. Find the allowlisted Sunshine AppID whose launch line
    /// is <c>steam.exe -applaunch &lt;steamAppId&gt;</c>.
    /// </summary>
    public int? FindSunshineAppIdBySteamAppId(int steamAppId)
    {
        EnsureInitialized();
        lock (_lock)
        {
            foreach (var kv in _appMap)
            {
                ResolvedApp app = kv.Value;
                if (!Path.GetFileName(app.Exe ?? "").Equals("steam.exe", StringComparison.OrdinalIgnoreCase))
                    continue;

                Match m = Regex.Match(app.Args ?? "", @"-applaunch\s+(\d+)\b", RegexOptions.IgnoreCase);
                if (m.Success && int.TryParse(m.Groups[1].Value, out int parsed) && parsed == steamAppId)
                    return kv.Key;
            }
        }
        return null;
    }

    /// <summary>
    /// True when <paramref name="installDir"/> matches any allowlisted WorkingDir (install path).
    /// </summary>
    public bool IsKnownInstallDirectory(string installDir)
    {
        EnsureInitialized();
        if (string.IsNullOrWhiteSpace(installDir))
            return false;

        string full;
        try { full = Path.GetFullPath(installDir).TrimEnd('\\'); }
        catch { return false; }

        lock (_lock)
        {
            foreach (ResolvedApp app in _appMap.Values)
            {
                if (string.IsNullOrWhiteSpace(app.WorkingDir))
                    continue;
                string wd;
                try { wd = Path.GetFullPath(app.WorkingDir).TrimEnd('\\'); }
                catch { continue; }

                if (full.Equals(wd, StringComparison.OrdinalIgnoreCase) ||
                    full.StartsWith(wd + "\\", StringComparison.OrdinalIgnoreCase) ||
                    wd.StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Match a client-supplied exe + args to an allowlisted entry (exact path + args),
    /// an allowlisted desktop exe whose Play arguments differ from the export,
    /// or to an @ADMIN install-dir game EXE (IFEO → play-elevated sends the game binary).
    /// </summary>
    public ResolvedApp? TryMapByLaunch(string exe, string? args) =>
        TryMapByLaunch(exe, args, out _);

    /// <inheritdoc cref="TryMapByLaunch(string, string?)"/>
    public ResolvedApp? TryMapByLaunch(string exe, string? args, out int matchedAppId)
    {
        matchedAppId = 0;
        EnsureInitialized();
        string normExe = LaunchPathUtil.NormalizePath(exe);
        string normArgs = LaunchPathUtil.NormalizeArgs(args);

        lock (_lock)
        {
            ResolvedApp? match = null;
            int matchId = 0;
            foreach (var kv in _appMap)
            {
                var app = kv.Value;
                if (!LaunchPathUtil.PathsEqual(normExe, LaunchPathUtil.NormalizePath(app.Exe)))
                    continue;
                if (!string.Equals(normArgs, LaunchPathUtil.NormalizeArgs(app.Args), StringComparison.OrdinalIgnoreCase))
                    continue;

                if (match != null &&
                    (!string.Equals(match.Exe, app.Exe, StringComparison.OrdinalIgnoreCase) ||
                     !string.Equals(match.Args, app.Args, StringComparison.OrdinalIgnoreCase) ||
                     match.RunAsAdmin != app.RunAsAdmin))
                {
                    _log.LogWarning(
                        "Ambiguous allowlist match for exe={Exe} args={Args}; rejecting",
                        normExe, normArgs);
                    return null;
                }

                match = app;
                matchId = kv.Key;
            }

            if (match != null)
            {
                matchedAppId = matchId;
                return match;
            }

            // Desktop export stores empty args, while Playnite Play sends the library
            // arguments (Garena: -silentlaunch -gxxsvclaunch). Match the allowlisted
            // desktop exe by path and keep the caller arguments.
            if (AllowsDesktopPathMatch(normExe))
            {
                ResolvedApp? pathMatch = null;
                int pathMatchId = 0;
                bool ambiguous = false;
                foreach (var kv in _appMap)
                {
                    var app = kv.Value;
                    if (app.Kind == AppKind.PlayniteStart)
                        continue;
                    if (!LaunchPathUtil.PathsEqual(normExe, LaunchPathUtil.NormalizePath(app.Exe)))
                        continue;

                    if (pathMatch != null && pathMatch.RunAsAdmin != app.RunAsAdmin)
                    {
                        ambiguous = true;
                        break;
                    }

                    pathMatch = app;
                    pathMatchId = kv.Key;
                }

                if (ambiguous)
                {
                    _log.LogWarning(
                        "Ambiguous allowlist path match for exe={Exe}; rejecting",
                        normExe);
                    return null;
                }

                if (pathMatch != null)
                {
                    matchedAppId = pathMatchId;
                    _log.LogInformation(
                        "Matched allowlisted desktop exe={Exe} appId={AppId} with caller args={Args}",
                        normExe, pathMatchId, args ?? "");
                    return new ResolvedApp
                    {
                        Exe = pathMatch.Exe,
                        Args = args ?? "",
                        WorkingDir = pathMatch.WorkingDir,
                        Kind = pathMatch.Kind,
                        RunAsAdmin = pathMatch.RunAsAdmin
                    };
                }
            }

            // IFEO path: game EXE under @ADMIN install directory (not steam.exe -applaunch).
            if (_adminGameByExe.TryGetValue(normExe, out var gameHit))
            {
                matchedAppId = gameHit.AppId;
                _log.LogInformation(
                    "Matched @ADMIN install-dir game exe={Exe} appId={AppId}",
                    normExe, gameHit.AppId);
                return new ResolvedApp
                {
                    Exe = gameHit.App.Exe,
                    // Preserve IFEO/Steam-supplied args; allowlist launch line is steam -applaunch.
                    Args = args ?? "",
                    WorkingDir = gameHit.App.WorkingDir,
                    Kind = AppKind.Exe,
                    RunAsAdmin = true
                };
            }

            return null;
        }
    }

    public void RefreshMap()
    {
        if (!File.Exists(_resolvedTxtPath))
        {
            _log.LogWarning("resolved-appids.txt not found at {Path}", _resolvedTxtPath);
            return;
        }

        Dictionary<int, ResolvedApp> newMap = new();
        Dictionary<string, (int AppId, ResolvedApp App)> newAdminGames = new(StringComparer.OrdinalIgnoreCase);

        try
        {
            var content = File.ReadAllText(_resolvedTxtPath);
            var lines = content.Split('\n', StringSplitOptions.RemoveEmptyEntries);

            string? currentSection = null;

            foreach (string rawLine in lines)
            {
                var line = rawLine.Trim();

                if (string.IsNullOrEmpty(line))
                    continue;

                // Section header lines (Steam:, Desktop:, Epic:)
                if (line.EndsWith(':'))
                {
                    currentSection = line.TrimEnd(':').Trim();
                    continue;
                }

                // Data lines: "appId: launchPath | installDir"
                int colonIdx = line.IndexOf(':');
                if (colonIdx <= 0)
                    continue;

                var idPart = line[..colonIdx].Trim();
                if (!int.TryParse(idPart, out int appId))
                    continue;

                var afterColon = line[(colonIdx + 1)..].Trim();

                // Split on "|" to separate launchPath from installDir (tolerate missing spaces)
                string launchPath;
                string installDir;

                int pipeIdx = afterColon.IndexOf('|');
                if (pipeIdx >= 0)
                {
                    launchPath = afterColon[..pipeIdx].Trim();
                    installDir = afterColon[(pipeIdx + 1)..].Trim().Trim('"');
                }
                else
                {
                    // No pipe — treat whole thing as launchPath
                    launchPath = afterColon;
                    installDir = "";
                }

                bool runAsAdmin = AdminMarkerRegex.IsMatch(launchPath);
                var cleanLaunchPath = AdminMarkerRegex.Replace(launchPath, " ").Trim();
                while (cleanLaunchPath.Contains("  ", StringComparison.Ordinal))
                    cleanLaunchPath = cleanLaunchPath.Replace("  ", " ", StringComparison.Ordinal);

                // Extract Exe and Args from launchPath
                // Format: &"path" args  or  "path" args  or  path args
                string exePath;
                string args;

                if (cleanLaunchPath.StartsWith('&'))
                {
                    // PowerShell call operator: &"D:\path\app.exe" --arg
                    var rest = cleanLaunchPath[1..].TrimStart();
                    if (rest.StartsWith('"'))
                    {
                        var endQuote = rest.IndexOf('"', 1);
                        if (endQuote > 0)
                        {
                            exePath = rest[1..endQuote];
                            args = rest[(endQuote + 1)..].Trim();
                        }
                        else
                        {
                            exePath = rest;
                            args = "";
                        }
                    }
                    else
                    {
                        var spaceIdx = rest.IndexOf(' ');
                        if (spaceIdx > 0)
                        {
                            exePath = rest[..spaceIdx];
                            args = rest[(spaceIdx + 1)..].Trim();
                        }
                        else
                        {
                            exePath = rest;
                            args = "";
                        }
                    }
                }
                else if (cleanLaunchPath.StartsWith('"'))
                {
                    var endQuote = cleanLaunchPath.IndexOf('"', 1);
                    if (endQuote > 0)
                    {
                        exePath = cleanLaunchPath[1..endQuote];
                        args = cleanLaunchPath[(endQuote + 1)..].Trim();
                    }
                    else
                    {
                        exePath = cleanLaunchPath;
                        args = "";
                    }
                }
                else
                {
                    var spaceIdx = cleanLaunchPath.IndexOf(' ');
                    if (spaceIdx > 0)
                    {
                        exePath = cleanLaunchPath[..spaceIdx];
                        args = cleanLaunchPath[(spaceIdx + 1)..].Trim();
                    }
                    else
                    {
                        exePath = cleanLaunchPath;
                        args = "";
                    }
                }

                if (string.IsNullOrEmpty(exePath))
                    continue;

                // Resolve working directory
                string workingDir = installDir;
                if (string.IsNullOrEmpty(workingDir))
                    workingDir = Path.GetDirectoryName(exePath) ?? "";

                // Resolve args from JSON if available
                string resolvedArgs = ResolveArgsFromJson(appId, args);

                AppKind kind = AppKind.Exe;
                if (exePath.EndsWith("Playnite.DesktopApp.exe", StringComparison.OrdinalIgnoreCase)
                    && (resolvedArgs.Contains("--start", StringComparison.OrdinalIgnoreCase)
                        || args.Contains("--start", StringComparison.OrdinalIgnoreCase)))
                {
                    kind = AppKind.PlayniteStart;
                }

                if (string.Equals(currentSection, "Steam", StringComparison.OrdinalIgnoreCase)
                    && kind == AppKind.PlayniteStart)
                {
                    _log.LogError(
                        "Skipping Steam Sunshine app {AppId}: resolved-appids still uses Playnite --start. Re-export so the allowlist maps the game exe (IFEO elevates the game, not steam.exe -applaunch).",
                        appId);
                    continue;
                }

                var resolvedApp = new ResolvedApp
                {
                    Exe = exePath,
                    Args = resolvedArgs,
                    WorkingDir = workingDir,
                    Kind = kind,
                    RunAsAdmin = runAsAdmin
                };

                newMap[appId] = resolvedApp;

                // Steam/Epic @ADMIN rows keep launcher exe on the AppID map; also index the
                // install-dir game binary so IFEO play-elevated (game EXE, empty args) matches.
                if (runAsAdmin
                    && !string.IsNullOrWhiteSpace(installDir)
                    && IsLauncherExe(exePath))
                {
                    string? gameExe = ResolvePrimaryGameExeFromInstallDir(installDir);
                    if (!string.IsNullOrEmpty(gameExe))
                    {
                        string normGame = LaunchPathUtil.NormalizePath(gameExe);
                        newAdminGames[normGame] = (appId, new ResolvedApp
                        {
                            Exe = gameExe,
                            Args = "",
                            WorkingDir = installDir,
                            Kind = AppKind.Exe,
                            RunAsAdmin = true
                        });
                        _log.LogInformation(
                            "Allowlist IFEO game exe appId={AppId}: {Exe}",
                            appId, gameExe);
                    }
                    else
                    {
                        _log.LogWarning(
                            "Allowlist @ADMIN appId={AppId}: no game EXE under {Dir}",
                            appId, installDir);
                    }
                }
            }

            lock (_lock)
            {
                _appMap.Clear();
                foreach (var kv in newMap)
                    _appMap[kv.Key] = kv.Value;

                _adminGameByExe.Clear();
                foreach (var kv in newAdminGames)
                    _adminGameByExe[kv.Key] = kv.Value;
            }

            _log.LogInformation(
                "AllowlistService loaded {Count} apps, {IfeoCount} IFEO game EXE(s) from resolved-appids.txt",
                newMap.Count, newAdminGames.Count);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Failed to parse resolved-appids.txt");
        }
    }

    private static bool AllowsDesktopPathMatch(string exePath)
    {
        string leaf = Path.GetFileName(exePath);
        if (string.IsNullOrEmpty(leaf))
            return false;

        return !leaf.Equals("steam.exe", StringComparison.OrdinalIgnoreCase)
            && !leaf.Equals("Playnite.DesktopApp.exe", StringComparison.OrdinalIgnoreCase)
            && !leaf.Equals("Playnite.FullscreenApp.exe", StringComparison.OrdinalIgnoreCase)
            && !leaf.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase)
            && !leaf.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase)
            && !leaf.Equals("pwsh.exe", StringComparison.OrdinalIgnoreCase)
            && !leaf.Equals("wscript.exe", StringComparison.OrdinalIgnoreCase)
            && !leaf.Equals("cscript.exe", StringComparison.OrdinalIgnoreCase)
            && !leaf.Equals("NextGPU.Launcher.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLauncherExe(string exePath)
    {
        string leaf = Path.GetFileName(exePath);
        return !string.IsNullOrEmpty(leaf) && LauncherExeNames.Contains(leaf);
    }

    private static bool ShouldSkipInstallDirExe(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return true;
        if (LauncherExeNames.Contains(fileName))
            return true;
        if (fileName.Equals("NextGPU.Launcher.exe", StringComparison.OrdinalIgnoreCase))
            return true;
        foreach (string p in InstallDirExeSkipPatterns)
        {
            if (fileName.Contains(p, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Prefer folder-named EXE (TaskbarHero → TaskBarHero.exe); else largest top-level EXE.
    /// </summary>
    private static string? ResolvePrimaryGameExeFromInstallDir(string installDir)
    {
        if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
            return null;

        string dirName = Path.GetFileName(installDir.TrimEnd('\\', '/'));
        FileInfo[] exes;
        try
        {
            exes = new DirectoryInfo(installDir).GetFiles("*.exe", SearchOption.TopDirectoryOnly);
            if (exes.Length == 0)
            {
                exes = new DirectoryInfo(installDir).GetFiles("*.exe", SearchOption.AllDirectories)
                    .Where(f =>
                    {
                        string? parent = f.DirectoryName;
                        if (parent == null) return false;
                        string rel = Path.GetRelativePath(installDir, parent);
                        return rel == "." || (rel.IndexOf(Path.DirectorySeparatorChar) < 0
                                              && rel.IndexOf(Path.AltDirectorySeparatorChar) < 0);
                    })
                    .ToArray();
            }
        }
        catch
        {
            return null;
        }

        var candidates = exes
            .Where(f => !ShouldSkipInstallDirExe(f.Name))
            .ToList();
        if (candidates.Count == 0)
            return null;

        FileInfo? preferred = candidates.FirstOrDefault(f =>
            string.Equals(Path.GetFileNameWithoutExtension(f.Name), dirName, StringComparison.OrdinalIgnoreCase));
        if (preferred != null)
            return preferred.FullName;

        return candidates.OrderByDescending(f => f.Length).First().FullName;
    }

    private string ResolveArgsFromJson(int appId, string fallbackArgs)
    {
        if (!File.Exists(_resolvedJsonPath))
            return fallbackArgs;

        try
        {
            var json = File.ReadAllText(_resolvedJsonPath);
            using var doc = JsonDocument.Parse(json);
            foreach (var elem in doc.RootElement.EnumerateArray())
            {
                if (!elem.TryGetProperty("AppID", out var appIdProp))
                    continue;
                if (!int.TryParse(appIdProp.GetString(), out var jsonAppId))
                    continue;
                if (jsonAppId != appId)
                    continue;

                if (elem.TryGetProperty("Args", out var argsProp))
                {
                    var args = argsProp.GetString();
                    if (!string.IsNullOrEmpty(args))
                        return args;
                }
                break;
            }
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Could not resolve args from JSON for appID {AppId}", appId);
        }

        return fallbackArgs;
    }

    public void Dispose()
    {
        _fallbackTimer.Dispose();
        _watcher?.Dispose();
    }
}