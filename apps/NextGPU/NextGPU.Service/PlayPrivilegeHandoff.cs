using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace NextGPU.Service;

/// <summary>
/// After a Steam Play, intercept only privilege failures. Stop the current game,
/// rerun the same command with enough privilege, then relaunch through Steam.
/// </summary>
public sealed class PlayPrivilegeHandoff : IDisposable
{
    private const int ErrorAccessDenied = 5;
    private const int ErrorElevationRequired = 740;
    private const int InstallTimeoutMs = 30 * 60 * 1000;
    private static readonly Regex PathToken = new(
        "\"([^\"]+)\"|([A-Za-z]:\\\\[^\\s\"]+)|([^\\s\"]+\\.(?:exe|bat|cmd|ps1|msi|vbs|js))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly ILogger<PlayPrivilegeHandoff> _log;
    private readonly AllowlistService _allowlist;
    private readonly ElevatedLauncher _elevated;
    private readonly SessionLauncher _session;
    private readonly object _gate = new();
    private readonly HashSet<string> _activeInstallScriptFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _registeredHelpers = new();
    private readonly HashSet<string> _rerunCommands = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, WatchedProcess> _watched = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _watchTask;
    private PlayState? _play;
    private int _installScriptDepth;
    private bool _handoffBusy;
    private bool _disposed;

    public PlayPrivilegeHandoff(
        ILogger<PlayPrivilegeHandoff> log,
        AllowlistService allowlist,
        ElevatedLauncher elevated,
        SessionLauncher session)
    {
        _log = log;
        _allowlist = allowlist;
        _elevated = elevated;
        _session = session;
    }

    public string? CurrentInstallDir
    {
        get
        {
            lock (_gate)
                return _play?.InstallDir;
        }
    }

    public int CurrentSteamAppId
    {
        get
        {
            lock (_gate)
            {
                if (_play == null)
                    return 0;
                return _play.SteamAppId != 0 ? _play.SteamAppId : _play.AppId;
            }
        }
    }

    public void Start()
    {
        if (_watchTask != null)
            return;
        _watchTask = Task.Run(() => WatchLoop(_cts.Token));
    }

    public void NotePlay(int appId, string? installDir, string? steamArgs, string? steamExe)
    {
        int mappedId = appId;
        ResolvedApp? mapped = appId != 0 ? _allowlist.Map(appId) : null;
        if (mapped == null && appId != 0)
        {
            int? sunshine = _allowlist.FindSunshineAppIdBySteamAppId(appId);
            if (sunshine is int sid)
            {
                mappedId = sid;
                mapped = _allowlist.Map(sid);
            }
        }

        string? dir = installDir;
        if ((string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) && mapped != null)
            dir = mapped.WorkingDir;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return;

        dir = Path.GetFullPath(dir);
        if (LaunchPathUtil.IsRenterPath(dir))
            return;
        if (mappedId != 0 && mapped == null && !_allowlist.IsKnownInstallDirectory(dir))
            return;

        int steamAppId = ParseSteamAppId(steamArgs);
        if (steamAppId == 0 && mapped != null)
            steamAppId = ParseSteamAppId(mapped.Args);
        if (steamAppId == 0)
            steamAppId = appId;

        string steamPath = steamExe ?? "";
        if (string.IsNullOrWhiteSpace(steamPath) && mapped != null &&
            Path.GetFileName(mapped.Exe).Equals("steam.exe", StringComparison.OrdinalIgnoreCase))
        {
            steamPath = mapped.Exe;
        }
        if (string.IsNullOrWhiteSpace(steamPath))
            steamPath = @"C:\Program Files (x86)\Steam\steam.exe";

        lock (_gate)
        {
            bool samePlay = _play != null &&
                _play.AppId == mappedId &&
                string.Equals(_play.InstallDir, dir, StringComparison.OrdinalIgnoreCase);
            if (!samePlay)
            {
                _play = new PlayState
                {
                    AppId = mappedId,
                    SteamAppId = steamAppId,
                    InstallDir = dir,
                    SteamExe = steamPath,
                    GameExe = mapped?.Exe ?? ""
                };
                _rerunCommands.Clear();
                _registeredHelpers.Clear();
            }
            else if (_play != null)
            {
                if (_play.SteamAppId == 0)
                    _play.SteamAppId = steamAppId;
                if (string.IsNullOrWhiteSpace(_play.SteamExe))
                    _play.SteamExe = steamPath;
            }
        }

        _log.LogInformation(
            "Play recorded appId={AppId} steamAppId={SteamAppId} dir={Dir}",
            mappedId, steamAppId, dir);
    }

    public void RememberRegisteredHelpers(IEnumerable<string> paths)
    {
        int count;
        lock (_gate)
        {
            _registeredHelpers.Clear();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths)
            {
                if (string.IsNullOrWhiteSpace(path))
                    continue;
                string normalized = LaunchPathUtil.NormalizePath(path);
                if (seen.Add(normalized))
                    _registeredHelpers.Add(normalized);
            }

            count = _registeredHelpers.Count;
        }

        _log.LogInformation("Remembered {Count} Play helper(s) for installscript suspend", count);
    }

    public List<string> CopyRegisteredHelpers()
    {
        lock (_gate)
            return new List<string>(_registeredHelpers);
    }

    public void BeginInstallScript(IEnumerable<string> paths)
    {
        int count;
        lock (_gate)
        {
            _installScriptDepth++;
            foreach (string path in paths)
            {
                if (!string.IsNullOrWhiteSpace(path))
                    _activeInstallScriptFiles.Add(LaunchPathUtil.NormalizePath(path));
            }

            count = _activeInstallScriptFiles.Count;
        }

        _log.LogInformation("Installscript active helperCount={Count}", count);
    }

    public void EndInstallScript(IEnumerable<string> paths)
    {
        lock (_gate)
        {
            foreach (string path in paths)
                _activeInstallScriptFiles.Remove(LaunchPathUtil.NormalizePath(path));
            if (_installScriptDepth > 0)
                _installScriptDepth--;
        }
    }

    public PipeResponse HandleAdminHelper(string exe, string args, int parentPid)
    {
        if (TryBuildInstallScriptCall(exe, args, out PendingCall? scriptCall))
        {
            _log.LogInformation(
                "Installscript helper caught by IFEO; running {Exe} {Args} parent={Parent}",
                scriptCall!.Exe, scriptCall.Args, parentPid);
            int scriptExit = RunInstallScriptHelper(scriptCall);
            bool scriptOk = scriptExit == 0 || scriptExit == 3010 || scriptExit == 1638;
            return new PipeResponse
            {
                Version = 1,
                Ok = scriptOk,
                ExitCode = scriptExit,
                Error = scriptOk ? null : "installscript helper exit " + scriptExit
            };
        }

        if (!TryBuildAdminCall(exe, args, parentPid, out PendingCall? call, out string? ignore))
        {
            _log.LogInformation("Admin helper ignored: {Reason} exe={Exe}", ignore, exe);
            return new PipeResponse { Version = 1, Ok = true, ExitCode = 0, Error = ignore };
        }

        int exitCode = RunHandoff(call!);
        return new PipeResponse
        {
            Version = 1,
            Ok = exitCode == 0 || exitCode == 3010 || exitCode == 1638,
            ExitCode = exitCode,
            Pid = 0
        };
    }

    private bool TryBuildInstallScriptCall(string exe, string args, out PendingCall? call)
    {
        call = null;
        if (!IsInstallScriptActive())
            return false;

        PlayState? play = SnapshotPlay();
        if (play == null || !SessionAllows(play.AppId))
            return false;

        string full = ResolveCalledPath(exe, play.InstallDir);
        if (string.IsNullOrWhiteSpace(full) || !File.Exists(full))
            return false;
        if (!PeManifest.RequiresAdministrator(full))
            return false;
        if (LaunchPathUtil.IsRenterPath(full) || LaunchPathUtil.ContainsRenterPathReference(args))
            return false;

        string resolved = LaunchPathUtil.ResolveFinalTarget(full) ?? LaunchPathUtil.NormalizePath(full);
        bool listed = IsActiveInstallScriptFile(full) || IsActiveInstallScriptFile(resolved);
        bool emptyFallback = ActiveInstallScriptFileCount() == 0 && IsUnderPlayDir(resolved, play.InstallDir);
        if (!listed && !emptyFallback)
            return false;

        call = new PendingCall
        {
            Exe = full,
            Args = args ?? "",
            WorkingDir = Path.GetDirectoryName(full) ?? play.InstallDir,
            Reason = "installscript"
        };
        return true;
    }

    private int RunInstallScriptHelper(PendingCall call)
    {
        var status = new GamePrereqStatusWriter(_log);
        bool ok = RunSameCommand(call, status, out int exitCode);
        if (ok)
            return exitCode;
        return exitCode == 0 ? 1 : exitCode;
    }

    private bool TryBuildAdminCall(string exe, string args, int parentPid, out PendingCall? call, out string? ignore)
    {
        call = null;
        ignore = null;
        PlayState? play = SnapshotPlay();
        if (play == null)
        {
            ignore = "no current Play";
            return false;
        }

        if (!SessionAllows(play.AppId))
        {
            ignore = "session AppID does not match current Play";
            return false;
        }

        string full = ResolveCalledPath(exe, TryParentDirectory(parentPid) ?? play.InstallDir);
        if (string.IsNullOrWhiteSpace(full) || !File.Exists(full))
        {
            ignore = "helper path missing";
            return false;
        }

        if (!PeManifest.RequiresAdministrator(full))
        {
            ignore = "helper does not require Administrator";
            return false;
        }

        if (!IsAcceptedCall(play, full, args, parentPid, requirePath: true, out ignore))
            return false;

        call = new PendingCall
        {
            Exe = full,
            Args = args ?? "",
            WorkingDir = Path.GetDirectoryName(full) ?? play.InstallDir,
            Reason = "requireAdministrator"
        };
        return true;
    }

    private void WatchLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                ScanInterpreters();
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Interpreter watch scan failed");
            }

            try { Task.Delay(400, ct).Wait(ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private void ScanInterpreters()
    {
        PlayState? play = SnapshotPlay();
        if (play == null || _handoffBusy)
            return;

        var live = new HashSet<int>();
        foreach (Process proc in Process.GetProcesses())
        {
            try
            {
                string leaf = proc.ProcessName;
                if (!IsInterpreter(leaf))
                    continue;

                live.Add(proc.Id);
                lock (_gate)
                {
                    if (_watched.ContainsKey(proc.Id))
                        continue;
                }

                string? image = ProcessInspect.TryGetImagePath(proc.Id);
                string? command = ProcessInspect.TryGetCommandLine(proc.Id);
                int parentPid = ProcessInspect.TryGetParentPid(proc.Id);
                string? cwd = ProcessInspect.TryGetCurrentDirectory(proc.Id);
                IntPtr handle = ProcessInspect.TryOpenForExit(proc.Id);
                lock (_gate)
                {
                    _watched[proc.Id] = new WatchedProcess
                    {
                        Pid = proc.Id,
                        Image = image ?? "",
                        CommandLine = command ?? "",
                        ParentPid = parentPid,
                        CurrentDirectory = cwd ?? "",
                        Handle = handle
                    };
                }
            }
            catch
            {
                // process exited during enumeration
            }
            finally
            {
                proc.Dispose();
            }
        }

        List<WatchedProcess> finished = new();
        lock (_gate)
        {
            foreach (var kv in _watched)
            {
                if (live.Contains(kv.Key))
                    continue;
                finished.Add(kv.Value);
            }
            foreach (WatchedProcess done in finished)
                _watched.Remove(done.Pid);
        }

        foreach (WatchedProcess done in finished)
        {
            int exitCode;
            bool gotExit = done.Handle != IntPtr.Zero
                ? ProcessInspect.TryGetExitCode(done.Handle, out exitCode)
                : ProcessInspect.TryGetExitCode(done.Pid, out exitCode);
            ProcessInspect.Close(done.Handle);
            done.Handle = IntPtr.Zero;
            if (!gotExit)
                continue;
            if (exitCode != ErrorAccessDenied && exitCode != ErrorElevationRequired)
                continue;

            _log.LogInformation(
                "Interpreter privilege failure pid={Pid} exit={Exit} cmd={Cmd}",
                done.Pid, exitCode, done.CommandLine);

            if (!TryBuildInterpreterCall(play, done, out PendingCall? call, out string? ignore))
            {
                _log.LogInformation("Interpreter privilege failure ignored: {Reason}", ignore);
                continue;
            }

            RunHandoff(call!);
        }
    }

    private bool TryBuildInterpreterCall(PlayState play, WatchedProcess watched, out PendingCall? call, out string? ignore)
    {
        call = null;
        ignore = null;
        if (!SessionAllows(play.AppId))
        {
            ignore = "session AppID does not match current Play";
            return false;
        }

        string command = watched.CommandLine;
        if (string.IsNullOrWhiteSpace(command))
        {
            ignore = "command line unavailable";
            return false;
        }

        string cwd = watched.CurrentDirectory;
        if (string.IsNullOrWhiteSpace(cwd))
            cwd = play.InstallDir;

        bool encoded = command.IndexOf("-EncodedCommand", StringComparison.OrdinalIgnoreCase) >= 0
            || command.IndexOf("-enc", StringComparison.OrdinalIgnoreCase) >= 0;
        string? script = FindReferencedScript(command, cwd, watched.Image);
        bool hasPath = !string.IsNullOrWhiteSpace(script);

        if (!hasPath)
        {
            if (!encoded)
            {
                ignore = "interpreter command has no script path";
                return false;
            }

            if (!ParentIsCurrentGame(play, watched.ParentPid))
            {
                ignore = "EncodedCommand parent is not the current game";
                return false;
            }
        }
        else if (!IsAcceptedCall(play, script!, command, watched.ParentPid, requirePath: true, out ignore))
        {
            return false;
        }

        if (hasPath && !IsAcceptedParent(play, watched.ParentPid, script!))
        {
            ignore = "interpreter parent is outside the current Play";
            return false;
        }

        SplitCommand(command, watched.Image, out string exe, out string args);
        call = new PendingCall
        {
            Exe = exe,
            Args = args,
            WorkingDir = Directory.Exists(cwd) ? cwd : play.InstallDir,
            Reason = "exit " + ErrorLabel(watched)
        };
        return true;
    }

    private static string ErrorLabel(WatchedProcess watched) => "privilege";

    private int RunHandoff(PendingCall call)
    {
        PlayState? play = SnapshotPlay();
        if (play == null)
            return 1;

        string key = LaunchPathUtil.NormalizePath(call.Exe) + "\n" + (call.Args ?? "");
        lock (_gate)
        {
            if (_handoffBusy)
            {
                _log.LogInformation("Privilege handoff already running; skip {Exe}", call.Exe);
                return 1;
            }

            if (_play != null && _play.RelaunchUsed)
            {
                _log.LogInformation("Privilege failure after the one allowed relaunch; stopping game and not relaunching");
                StopGameProcesses(_play);
                return 1;
            }

            if (!_rerunCommands.Add(key))
            {
                _log.LogInformation("Command already rerun once this Play: {Exe} {Args}", call.Exe, call.Args);
                return 1;
            }

            _handoffBusy = true;
        }

        uint overlayPid = 0;
        var status = new GamePrereqStatusWriter(_log);
        try
        {
            _log.LogInformation("Privilege handoff start reason={Reason} exe={Exe} args={Args}", call.Reason, call.Exe, call.Args);
            StopGameProcesses(play);
            status.Write(new GamePrereqStatusDto
            {
                Phase = "running",
                AppId = play.AppId,
                InstallDir = play.InstallDir,
                Current = Path.GetFileName(call.Exe),
                Message = "Installing what the game could not install.",
                Index = 1,
                Total = 1
            });
            overlayPid = ShowOverlay();

            bool ok = RunSameCommand(call, status, out int exitCode);
            status.Write(new GamePrereqStatusDto
            {
                Phase = ok ? "done" : "error",
                AppId = play.AppId,
                InstallDir = play.InstallDir,
                Message = ok ? "Install finished." : "Install failed.",
                Current = Path.GetFileName(call.Exe)
            });
            HideOverlay(overlayPid);
            overlayPid = 0;

            if (!ok)
            {
                _log.LogWarning("Service rerun failed exit={Exit}; game will not be relaunched", exitCode);
                return exitCode == 0 ? 1 : exitCode;
            }

            lock (_gate)
            {
                if (_play != null)
                    _play.RelaunchUsed = true;
            }

            Relaunch(play);
            return exitCode;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Privilege handoff failed");
            status.Write(new GamePrereqStatusDto { Phase = "error", Message = ex.Message, AppId = play.AppId });
            return 1;
        }
        finally
        {
            HideOverlay(overlayPid);
            lock (_gate)
                _handoffBusy = false;
        }
    }

    private bool RunSameCommand(PendingCall call, GamePrereqStatusWriter status, out int exitCode)
    {
        exitCode = 1;
        if (LaunchPathUtil.IsRenterPath(call.Exe) || LaunchPathUtil.ContainsRenterPathReference(call.Args))
        {
            status.Log("ERROR", "Blocked rerun of renter path: " + call.Exe);
            return false;
        }

        using IDisposable? helperSuspend = AdminHelperIfeo.TrySuspendFilter(_log, call.Exe);
        LaunchResult started = _elevated.LaunchElevated(new ResolvedApp
        {
            Exe = call.Exe,
            Args = call.Args ?? "",
            WorkingDir = call.WorkingDir,
            RunAsAdmin = true
        });

        if (!started.Ok || started.Pid == 0)
        {
            status.Log("WARN", "Service rerun did not start: " + (started.Error ?? "no pid"));
            return false;
        }

        status.Log("INFO", $"Service rerun started pid={started.Pid} {call.Exe} {call.Args}");
        try
        {
            using var proc = Process.GetProcessById((int)started.Pid);
            if (!proc.WaitForExit(InstallTimeoutMs))
            {
                status.Log("WARN", "Service rerun timed out pid=" + started.Pid);
                return false;
            }

            exitCode = proc.ExitCode;
            status.Log("INFO", $"Service rerun exited pid={started.Pid} code={exitCode}");
            return exitCode == 0 || exitCode == 3010 || exitCode == 1638;
        }
        catch (ArgumentException)
        {
            status.Log("INFO", "Service rerun pid already exited");
            exitCode = 0;
            return true;
        }
    }

    private void Relaunch(PlayState play)
    {
        int appId = play.SteamAppId != 0 ? play.SteamAppId : play.AppId;
        string args = "-applaunch " + appId;
        _log.LogInformation("Relaunching steam.exe {Args} as nextGPU-steam", args);
        LaunchResult launched = _elevated.LaunchAsSteamUser(new ResolvedApp
        {
            Exe = play.SteamExe,
            Args = args,
            WorkingDir = Path.GetDirectoryName(play.SteamExe) ?? ""
        });
        _log.LogInformation("Relaunch result ok={Ok} pid={Pid} err={Err}", launched.Ok, launched.Pid, launched.Error);
    }

    private void StopGameProcesses(PlayState play)
    {
        foreach (Process proc in Process.GetProcesses())
        {
            try
            {
                string? image = ProcessInspect.TryGetImagePath(proc.Id);
                if (string.IsNullOrWhiteSpace(image))
                    continue;
                string leaf = Path.GetFileName(image);
                if (IsSteamClientProcess(leaf) || leaf.Equals("NextGPU.Launcher.exe", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!IsUnderPlayDir(image, play.InstallDir))
                    continue;

                _log.LogInformation("Stopping game process pid={Pid} path={Path}", proc.Id, image);
                proc.Kill(entireProcessTree: true);
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "Stop game process failed pid={Pid}", proc.Id);
            }
            finally
            {
                proc.Dispose();
            }
        }
    }

    private uint ShowOverlay()
    {
        string launcher = ResolveLauncherPath();
        if (string.IsNullOrWhiteSpace(launcher) || !File.Exists(launcher))
        {
            _log.LogWarning("Install overlay not shown: NextGPU.Launcher.exe not found");
            return 0;
        }

        LaunchResult shown = _session.LaunchInSession(new ResolvedApp
        {
            Exe = launcher,
            Args = "--prereq-overlay",
            WorkingDir = Path.GetDirectoryName(launcher) ?? ""
        });
        _log.LogInformation("Install overlay pid={Pid} ok={Ok} err={Err}", shown.Pid, shown.Ok, shown.Error);
        return shown.Ok ? shown.Pid : 0;
    }

    private static void HideOverlay(uint pid)
    {
        if (pid == 0)
            return;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            if (!proc.HasExited)
                proc.Kill(entireProcessTree: true);
        }
        catch
        {
            // overlay already closed
        }
    }

    private bool IsAcceptedCall(
        PlayState play,
        string calledPath,
        string args,
        int parentPid,
        bool requirePath,
        out string? ignore)
    {
        ignore = null;
        string resolved = LaunchPathUtil.ResolveFinalTarget(calledPath) ?? LaunchPathUtil.NormalizePath(calledPath);
        if (LaunchPathUtil.IsRenterPath(calledPath) || LaunchPathUtil.IsRenterPath(resolved) ||
            LaunchPathUtil.ContainsRenterPathReference(args))
        {
            ignore = "renter path";
            return false;
        }

        if (requirePath && !IsUnderPlayDir(resolved, play.InstallDir))
        {
            ignore = "called file is outside the current Play allowlist folder";
            return false;
        }

        if (IsActiveInstallScriptFile(resolved))
        {
            ignore = "file is in the installscript Steam Client Service is running";
            return false;
        }

        if (!IsAcceptedParent(play, parentPid, resolved))
        {
            ignore = "parent process is outside the current Play";
            return false;
        }

        return true;
    }

    private bool IsAcceptedParent(PlayState play, int parentPid, string calledPath)
    {
        if (parentPid <= 0)
            return false;

        string? parentPath = ProcessInspect.TryGetImagePath(parentPid);
        if (string.IsNullOrWhiteSpace(parentPath))
            return false;

        string resolvedParent = LaunchPathUtil.ResolveFinalTarget(parentPath) ?? parentPath;
        string leaf = Path.GetFileName(resolvedParent);
        if (leaf.Equals("SteamService.exe", StringComparison.OrdinalIgnoreCase) ||
            leaf.Equals("steamservice.exe", StringComparison.OrdinalIgnoreCase) ||
            leaf.Equals("NextGPUService.exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IsUnderPlayDir(resolvedParent, play.InstallDir))
            return true;

        if ((leaf.Equals("steam.exe", StringComparison.OrdinalIgnoreCase) ||
             leaf.Equals("steamwebhelper.exe", StringComparison.OrdinalIgnoreCase)) &&
            IsUnderPlayDir(calledPath, play.InstallDir))
        {
            return true;
        }

        return false;
    }

    private bool ParentIsCurrentGame(PlayState play, int parentPid)
    {
        string? parentPath = ProcessInspect.TryGetImagePath(parentPid);
        if (string.IsNullOrWhiteSpace(parentPath))
            return false;
        string resolved = LaunchPathUtil.ResolveFinalTarget(parentPath) ?? parentPath;
        return IsUnderPlayDir(resolved, play.InstallDir) && !IsSteamClientProcess(Path.GetFileName(resolved));
    }

    private bool IsInstallScriptActive()
    {
        lock (_gate)
            return _installScriptDepth > 0;
    }

    private int ActiveInstallScriptFileCount()
    {
        lock (_gate)
            return _activeInstallScriptFiles.Count;
    }

    private bool IsActiveInstallScriptFile(string path)
    {
        lock (_gate)
            return _activeInstallScriptFiles.Contains(LaunchPathUtil.NormalizePath(path));
    }

    private bool SessionAllows(int appId)
    {
        if (appId == 0)
            return true;
        return SessionAppIdGate.Allows(appId, out _);
    }

    private PlayState? SnapshotPlay()
    {
        lock (_gate)
            return _play == null ? null : _play.Clone();
    }

    private static bool IsUnderPlayDir(string path, string installDir)
    {
        string resolved = LaunchPathUtil.ResolveFinalTarget(path) ?? LaunchPathUtil.NormalizePath(path);
        string dir = LaunchPathUtil.ResolveFinalTarget(installDir) ?? LaunchPathUtil.NormalizePath(installDir);
        return LaunchPathUtil.IsUnderDirectory(resolved, dir);
    }

    private static bool IsSteamClientProcess(string leaf) =>
        leaf.Equals("steam.exe", StringComparison.OrdinalIgnoreCase) ||
        leaf.Equals("steamwebhelper.exe", StringComparison.OrdinalIgnoreCase) ||
        leaf.Equals("steamservice.exe", StringComparison.OrdinalIgnoreCase) ||
        leaf.Equals("SteamService.exe", StringComparison.OrdinalIgnoreCase) ||
        leaf.Equals("gameoverlayui.exe", StringComparison.OrdinalIgnoreCase) ||
        leaf.Equals("gameoverlayui64.exe", StringComparison.OrdinalIgnoreCase);

    private static bool IsInterpreter(string processName) =>
        processName.Equals("cmd", StringComparison.OrdinalIgnoreCase) ||
        processName.Equals("powershell", StringComparison.OrdinalIgnoreCase) ||
        processName.Equals("pwsh", StringComparison.OrdinalIgnoreCase) ||
        processName.Equals("wscript", StringComparison.OrdinalIgnoreCase) ||
        processName.Equals("cscript", StringComparison.OrdinalIgnoreCase);

    private static string? FindReferencedScript(string command, string cwd, string image)
    {
        foreach (Match match in PathToken.Matches(command))
        {
            string token = match.Groups[1].Success ? match.Groups[1].Value
                : match.Groups[2].Success ? match.Groups[2].Value
                : match.Groups[3].Value;
            if (string.IsNullOrWhiteSpace(token))
                continue;
            if (token.StartsWith("-") || token.StartsWith("/"))
                continue;

            string leaf = Path.GetFileName(token);
            if (IsInterpreter(Path.GetFileNameWithoutExtension(leaf)) ||
                leaf.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase) ||
                leaf.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase) ||
                leaf.Equals("pwsh.exe", StringComparison.OrdinalIgnoreCase) ||
                leaf.Equals("wscript.exe", StringComparison.OrdinalIgnoreCase) ||
                leaf.Equals("cscript.exe", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string resolved = ResolveCalledPath(token, cwd);
            if (!string.IsNullOrWhiteSpace(resolved))
                return resolved;
        }

        return null;
    }

    private static string ResolveCalledPath(string path, string cwd)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";
        string trimmed = path.Trim().Trim('"');
        try
        {
            if (!Path.IsPathRooted(trimmed) && !string.IsNullOrWhiteSpace(cwd))
                trimmed = Path.Combine(cwd, trimmed);
            return Path.GetFullPath(trimmed);
        }
        catch
        {
            return trimmed;
        }
    }

    private static void SplitCommand(string command, string image, out string exe, out string args)
    {
        exe = image;
        args = "";
        string trimmed = command.Trim();
        if (trimmed.StartsWith('"'))
        {
            int end = trimmed.IndexOf('"', 1);
            if (end > 1)
            {
                exe = trimmed[1..end];
                args = trimmed[(end + 1)..].Trim();
                return;
            }
        }

        int space = trimmed.IndexOf(' ');
        if (space > 0)
        {
            exe = trimmed[..space];
            args = trimmed[(space + 1)..].Trim();
        }
        else if (!string.IsNullOrWhiteSpace(trimmed))
        {
            exe = trimmed;
        }

        if (string.IsNullOrWhiteSpace(exe))
            exe = image;
    }

    private static string? TryParentDirectory(int parentPid)
    {
        string? parent = ProcessInspect.TryGetImagePath(parentPid);
        return string.IsNullOrWhiteSpace(parent) ? null : Path.GetDirectoryName(parent);
    }

    private static int ParseSteamAppId(string? args)
    {
        if (string.IsNullOrWhiteSpace(args))
            return 0;
        Match m = Regex.Match(args, @"-applaunch\s+(\d+)", RegexOptions.IgnoreCase);
        return m.Success && int.TryParse(m.Groups[1].Value, out int id) ? id : 0;
    }

    private static string ResolveLauncherPath()
    {
        string[] candidates =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NextGPU", "Launcher", "NextGPU.Launcher.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "NextGPU", "Launcher", "NextGPU.Launcher.exe")
        };
        foreach (string candidate in candidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }
        return candidates[0];
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _cts.Cancel();
        _cts.Dispose();
    }

    private sealed class PlayState
    {
        public int AppId { get; set; }
        public int SteamAppId { get; set; }
        public string InstallDir { get; set; } = "";
        public string SteamExe { get; set; } = "";
        public string GameExe { get; set; } = "";
        public bool RelaunchUsed { get; set; }

        public PlayState Clone() => new()
        {
            AppId = AppId,
            SteamAppId = SteamAppId,
            InstallDir = InstallDir,
            SteamExe = SteamExe,
            GameExe = GameExe,
            RelaunchUsed = RelaunchUsed
        };
    }

    private sealed class PendingCall
    {
        public string Exe { get; set; } = "";
        public string Args { get; set; } = "";
        public string WorkingDir { get; set; } = "";
        public string Reason { get; set; } = "";
    }

    private sealed class WatchedProcess
    {
        public int Pid { get; set; }
        public string Image { get; set; } = "";
        public string CommandLine { get; set; } = "";
        public int ParentPid { get; set; }
        public string CurrentDirectory { get; set; } = "";
        public IntPtr Handle { get; set; }
    }
}
