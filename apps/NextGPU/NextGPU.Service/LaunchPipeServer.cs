using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Timer = System.Threading.Timer;

namespace NextGPU.Service;

public sealed class LaunchPipeServer : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };
    private const string PipeName = "NextGPUControl";
    private const int BufferSize = 64 * 1024;
    private const int MaxServerInstances = NamedPipeServerStream.MaxAllowedServerInstances;

    private readonly ILogger<LaunchPipeServer> _log;
    private readonly AllowlistService _allowlistService;
    private readonly ElevatedHelpersService _elevatedHelpers;
    private readonly SessionLauncher _sessionLauncher;
    private readonly ElevatedLauncher _elevatedLauncher;
    private readonly LaunchCompanionService _companionService;
    private readonly GamePrereqService _gamePrereqService;
    private readonly SteamInstallScriptForwarder _installScript;
    private readonly PlayPrivilegeHandoff _playHandoff;
    /// <summary>
    /// Elevate-only dedup. Keyed separately from steam-user launches so
    /// steam.exe PID for AppID N is never returned to IFEO game elevate.
    /// </summary>
    private readonly Dictionary<string, (DateTime Time, uint Pid, string ExeLeaf)> _dedupWindow =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly object _dedupLock = new();
    private readonly Timer _dedupCleanup;
    private readonly CancellationTokenSource _cts = new();
    private bool _disposed;

    public LaunchPipeServer(
        ILogger<LaunchPipeServer> log,
        AllowlistService allowlistService,
        ElevatedHelpersService elevatedHelpers,
        SessionLauncher sessionLauncher,
        ElevatedLauncher elevatedLauncher,
        LaunchCompanionService companionService,
        GamePrereqService gamePrereqService,
        SteamInstallScriptForwarder installScript,
        PlayPrivilegeHandoff playHandoff)
    {
        _log = log;
        _allowlistService = allowlistService;
        _elevatedHelpers = elevatedHelpers;
        _sessionLauncher = sessionLauncher;
        _elevatedLauncher = elevatedLauncher;
        _companionService = companionService;
        _gamePrereqService = gamePrereqService;
        _installScript = installScript;
        _playHandoff = playHandoff;
        _dedupCleanup = new Timer(_ => CleanupDedup(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public async Task RunAsync(CancellationToken ct)
    {
        _log.LogInformation("LaunchPipeServer starting on \\\\.\\pipe\\{PipeName}", PipeName);

        NamedPipeServerStream? currentPipe = null;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (currentPipe == null)
                {
                    currentPipe = CreatePipeServer();
                }

                var pendingAr = currentPipe.BeginWaitForConnection(null!, null);

                await Task.Factory.FromAsync(pendingAr, _ => { }, TaskCreationOptions.None);

                currentPipe.EndWaitForConnection(pendingAr);
                _log.LogDebug("Client connected");

                var pipeToHandle = currentPipe;
                currentPipe = null;
                _ = Task.Run(() => HandleConnection(pipeToHandle), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (IOException ex) when (ex.Message.Contains("busy") || ex.Message.Contains("All pipe instances"))
            {
                _log.LogDebug("Pipe slot busy, retrying...");
                currentPipe?.Dispose();
                currentPipe = null;
                await Task.Delay(50, ct);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Error in pipe accept loop");
                currentPipe?.Dispose();
                currentPipe = null;
                await Task.Delay(500, ct);
            }
        }

        currentPipe?.Dispose();
    }

    /// <summary>
    /// Create the pipe with SY + BA + BU via PipeSecurity at create time.
    /// Users remain on the ACL so nextGPU / Playnite wrappers can connect; launch
    /// authorization is enforced by client impersonation + allowlist policy (not ACL alone).
    /// </summary>
    private NamedPipeServerStream CreatePipeServer()
    {
        LaunchInterop.EnsureInitialized();

        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
            AccessControlType.Allow));

        var pipe = NamedPipeServerStreamAcl.Create(
            PipeName,
            PipeDirection.InOut,
            MaxServerInstances,
            PipeTransmissionMode.Message,
            PipeOptions.Asynchronous,
            BufferSize,
            BufferSize,
            security);

        _log.LogInformation("Pipe ACL set at create: SYSTEM + Administrators + Users (policy auth)");
        return pipe;
    }

    private void HandleConnection(NamedPipeServerStream pipe)
    {
        try
        {
            // Read first so ImpersonateNamedPipeClient has client traffic on the pipe.
            uint length = ReadUInt32(pipe);
            if (length == 0 || length > BufferSize)
            {
                _log.LogWarning("Invalid message length: {Length}", length);
                return;
            }

            byte[] buffer = new byte[length];
            int totalRead = 0;
            while (totalRead < length)
            {
                int read = pipe.Read(buffer, totalRead, (int)length - totalRead);
                if (read == 0) return;
                totalRead += read;
            }

            var caller = ResolveCaller(pipe);

            string json = Encoding.UTF8.GetString(buffer, 0, totalRead);
            _log.LogDebug("Received from {Caller}: {Json}", caller.Name, json);

            var request = JsonSerializer.Deserialize<PipeRequest>(json, JsonOptions);
            if (request == null)
            {
                SendResponse(pipe, new PipeResponse { Version = 1, Ok = false, Error = "invalid request" });
                return;
            }

            var response = ProcessRequest(request, caller);
            SendResponse(pipe, response);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error handling pipe connection");
        }
        finally
        {
            try { pipe.Dispose(); } catch { }
        }
    }

    private CallerAuth ResolveCaller(NamedPipeServerStream pipe)
    {
        WindowsIdentity? clientId = null;
        try
        {
            pipe.RunAsClient(() =>
            {
                using var current = WindowsIdentity.GetCurrent();
                clientId = (WindowsIdentity)current.Clone();
            });
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Pipe client impersonation failed; treating as unprivileged");
            return new CallerAuth(IsPrivileged: false, Name: "(unknown)");
        }

        if (clientId == null)
            return new CallerAuth(IsPrivileged: false, Name: "(unknown)");

        using (clientId)
        {
            string name = clientId.Name ?? "(unknown)";
            bool isSystem = clientId.User?.IsWellKnown(WellKnownSidType.LocalSystemSid) == true;
            bool isAdmin = new WindowsPrincipal(clientId).IsInRole(WindowsBuiltInRole.Administrator);
            bool privileged = isSystem || isAdmin;
            _log.LogDebug(
                "Pipe caller {Name} privileged={Privileged} system={System} admin={Admin}",
                name, privileged, isSystem, isAdmin);
            return new CallerAuth(privileged, name);
        }
    }

    private PipeResponse ProcessRequest(PipeRequest request, CallerAuth caller)
    {
        if (request.Version != 1)
            return new PipeResponse { Version = 1, Ok = false, Error = "unsupported protocol version" };

        if (request.Op == "ping")
        {
            _log.LogDebug("Ping received from {Caller}", caller.Name);
            return new PipeResponse { Version = 1, Ok = true };
        }

        if (string.Equals(request.Op, "ensure-game-prereqs", StringComparison.OrdinalIgnoreCase))
            return HandleEnsureGamePrereqs(request, caller);

        if (string.Equals(request.Op, "ensure-steam-client-service", StringComparison.OrdinalIgnoreCase))
            return HandleEnsureSteamClientService(request, caller);

        if (string.Equals(request.Op, "ensure-admin-helper", StringComparison.OrdinalIgnoreCase))
            return HandleEnsureAdminHelper(request, caller);

        if (request.Op == "launch" ||
            request.Op == "launch-elevated" ||
            request.Op == "launch-as-steam-user")
        {
            return HandleLaunch(request, caller);
        }

        return new PipeResponse { Version = 1, Ok = false, Error = $"unknown op: {request.Op}" };
    }

    private PipeResponse HandleEnsureGamePrereqs(PipeRequest request, CallerAuth caller)
    {
        int appId = request.AppID is int id ? id : 0;
        string? installDir = request.InstallDir;
        if (string.IsNullOrWhiteSpace(installDir))
            installDir = request.WorkingDir;

        if (!caller.IsPrivileged)
        {
            if (appId == 0 && string.IsNullOrWhiteSpace(installDir))
            {
                return new PipeResponse
                {
                    Version = 1,
                    Ok = false,
                    Error = "ensure-game-prereqs requires appId and/or installDir"
                };
            }

            if (appId != 0 && !SessionAppIdGate.Allows(appId, out string? gateError))
            {
                // Allow ensure when session gate unset/mismatched only if installDir is known — still require allowlist path.
                _log.LogDebug("ensure-game-prereqs session gate note appId={AppId}: {Error}", appId, gateError);
            }
        }

        if (LaunchPathUtil.IsRenterPath(installDir) || LaunchPathUtil.IsRenterPath(request.WorkingDir))
        {
            _log.LogWarning(
                "Denied ensure-game-prereqs from {Caller}: renter path rejected (installDir={Dir})",
                caller.Name, installDir ?? request.WorkingDir ?? "(null)");
            return new PipeResponse
            {
                Version = 1,
                Ok = false,
                Error = "renter user path is not allowed"
            };
        }

        _log.LogInformation(
            "ensure-game-prereqs from {Caller} appId={AppId} installDir={Dir}",
            caller.Name, appId, installDir ?? "(resolve)");
        // Repair Steam Client Service before Play. Ensure itself does not run installscript.
        SteamClientServiceEnsurer.EnsureReady(_log);
        if (InterventionPolicy.Enabled)
            _playHandoff.NotePlay(appId, installDir, null, null);
        return _gamePrereqService.Ensure(appId, installDir);
    }

    private PipeResponse HandleEnsureAdminHelper(PipeRequest request, CallerAuth caller)
    {
        if (!caller.IsPrivileged && !IsSteamUserCaller(caller))
        {
            _log.LogWarning("Denied ensure-admin-helper from {Caller}", caller.Name);
            return new PipeResponse
            {
                Version = 1,
                Ok = false,
                Error = "ensure-admin-helper is limited to nextGPU-steam or privileged callers"
            };
        }

        string exe = (request.Exe ?? "").Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(exe) ||
            !AdminHelperIfeo.IsAllowedHelperPath(exe, _allowlistService))
        {
            _log.LogWarning(
                "Denied ensure-admin-helper path from {Caller}: {Exe}",
                caller.Name, exe);
            return new PipeResponse
            {
                Version = 1,
                Ok = true,
                Error = "ensure-admin-helper path is not an allowed Admin helper"
            };
        }

        _log.LogInformation(
            "ensure-admin-helper from {Caller} exe={Exe} parent={Parent}",
            caller.Name, exe, request.ParentPid ?? 0);
        if (!InterventionPolicy.Enabled)
        {
            return new PipeResponse
            {
                Version = 1,
                Ok = false,
                ExitCode = 1,
                Error = "admin helper intercept is disabled"
            };
        }

        return _playHandoff.HandleAdminHelper(exe, request.Args ?? "", request.ParentPid ?? 0);
    }

    private PipeResponse HandleEnsureSteamClientService(PipeRequest request, CallerAuth caller)
    {
        if (!caller.IsPrivileged && !IsSteamUserCaller(caller))
        {
            _log.LogWarning(
                "Denied ensure-steam-client-service from {Caller}",
                caller.Name);
            return new PipeResponse
            {
                Version = 1,
                Ok = false,
                ExitCode = 1,
                Error = "ensure-steam-client-service is limited to nextGPU-steam or privileged callers"
            };
        }

        _log.LogInformation(
            "ensure-steam-client-service from {Caller} args={Args}",
            caller.Name, request.Args ?? "");
        if (!InterventionPolicy.Enabled)
            return _installScript.ForwardOnly(request.Args);

        return _installScript.Handle(request.Args);
    }

    private static bool IsSteamUserCaller(CallerAuth caller)
    {
        string name = caller.Name ?? "";
        int slash = name.LastIndexOf('\\');
        string leaf = slash >= 0 ? name[(slash + 1)..] : name;
        return leaf.Equals("nextGPU-steam", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSteamExePath(string? exe)
    {
        if (string.IsNullOrWhiteSpace(exe))
            return false;
        return exe.TrimEnd().EndsWith("steam.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPrepareSteamPlayLauncher(string? exe, string? args)
    {
        if (string.IsNullOrWhiteSpace(exe))
            return false;
        if (!exe.TrimEnd().EndsWith("NextGPU.Launcher.exe", StringComparison.OrdinalIgnoreCase))
            return false;
        return (args ?? "").Contains("--prepare-steam-play", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPlayniteUiExePath(string? exe)
    {
        if (string.IsNullOrWhiteSpace(exe))
            return false;
        string leaf = Path.GetFileName(exe.Trim().Trim('"'));
        return leaf.Equals("Playnite.DesktopApp.exe", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("Playnite.FullscreenApp.exe", StringComparison.OrdinalIgnoreCase);
    }

    private PipeResponse HandleLaunch(PipeRequest request, CallerAuth caller)
    {
        ResolvedApp? app;
        bool steamUserOp = string.Equals(request.Op, "launch-as-steam-user", StringComparison.OrdinalIgnoreCase);

        // Playnite sends the Steam AppID (e.g. 11020). Translate to the Sunshine AppID the
        // allowlist is keyed by (e.g. 46761822) when the raw ID isn't known.
        if (steamUserOp && request.AppID is int steamId && steamId != 0 && _allowlistService.Map(steamId) == null)
        {
            int? sunshineId = _allowlistService.FindSunshineAppIdBySteamAppId(steamId);
            if (sunshineId is int mappedId)
            {
                _log.LogInformation("launch-as-steam-user: Steam AppID {SteamId} -> Sunshine AppID {SunshineId}", steamId, mappedId);
                request.AppID = mappedId;
            }
        }

        int appId = request.AppID is int id && id != 0 ? id : 0;

        if (caller.IsPrivileged)
        {
            var privileged = ResolvePrivilegedLaunch(request, appId);
            if (privileged.EarlyResponse != null)
                return privileged.EarlyResponse;
            if (!privileged.Ok)
                return privileged.ErrorResponse!;
            app = privileged.App!;
            appId = privileged.AppId;
        }
        else
        {
            var restricted = ResolveRestrictedLaunch(request, appId);
            if (restricted.EarlyResponse != null)
                return restricted.EarlyResponse;
            if (!restricted.Ok)
                return restricted.ErrorResponse!;
            app = restricted.App!;
            appId = restricted.AppId;

            if (!SessionAppIdGate.Allows(appId, out string? gateError))
            {
                _log.LogWarning("Session AppID gate denied appID={AppId} exe={Exe}: {Error}", appId, app.Exe, gateError);
                return new PipeResponse { Version = 1, Ok = false, Error = gateError ?? "session AppID denied" };
            }
        }

        if (LaunchPathUtil.IsRenterPath(app.Exe) ||
            LaunchPathUtil.IsRenterPath(app.WorkingDir) ||
            LaunchPathUtil.ContainsRenterPathReference(app.Args))
        {
            _log.LogWarning(
                "Denied {Op} for {Caller}: renter path rejected (exe={Exe} cwd={Cwd})",
                request.Op, caller.Name, app.Exe, app.WorkingDir);
            return new PipeResponse
            {
                Version = 1,
                Ok = false,
                Error = "renter user path is not allowed"
            };
        }

        if (steamUserOp)
        {
            bool allowLauncherPrepare = IsPrepareSteamPlayLauncher(app.Exe, app.Args);
            bool allowPlayniteUi = IsPlayniteUiExePath(app.Exe);
            if (!IsSteamExePath(app.Exe) && !allowLauncherPrepare && !allowPlayniteUi)
            {
                _log.LogWarning(
                    "Denied launch-as-steam-user for {Caller}: exe is not steam.exe / prepare launcher / Playnite UI ({Exe})",
                    caller.Name, app.Exe);
                return new PipeResponse
                {
                    Version = 1,
                    Ok = false,
                    Error = "launch-as-steam-user only allows steam.exe, Playnite UI, or NextGPU.Launcher --prepare-steam-play"
                };
            }

            if (IsSteamExePath(app.Exe))
            {
                SteamClientServiceEnsurer.EnsureReady(_log);
                if (InterventionPolicy.Enabled)
                {
                    string? helperDir = app.WorkingDir;
                    if (appId != 0)
                    {
                        ResolvedApp? mapped = _allowlistService.Map(appId);
                        if (mapped != null && !string.IsNullOrWhiteSpace(mapped.WorkingDir))
                            helperDir = mapped.WorkingDir;
                    }
                    List<string> helpers = AdminHelperIfeo.EnsureForInstallDir(helperDir, appId, _allowlistService, _log);
                    _playHandoff.NotePlay(appId, helperDir, app.Args, app.Exe);
                    _playHandoff.RememberRegisteredHelpers(helpers);
                }
                TryShowSessionLaunchNotification("Game Launcher", "Game is launching, please wait...");
            }

            // Do NOT store steam PID in elevate dedup — IFEO play-elevated shares AppID
            // and would otherwise wait on steam.exe instead of spawning the game.
            LaunchResult steamResult = _elevatedLauncher.LaunchAsSteamUser(app);
            if (steamResult.Ok)
                return new PipeResponse { Version = 1, Ok = true, Pid = steamResult.Pid };

            return new PipeResponse { Version = 1, Ok = false, Error = steamResult.Error };
        }

        LaunchResult result;
        bool wantsElevated = caller.IsPrivileged
            ? (request.Op == "launch-elevated" || app.RunAsAdmin)
            : app.RunAsAdmin;

        if (!caller.IsPrivileged &&
            string.Equals(request.Op, "launch-elevated", StringComparison.OrdinalIgnoreCase) &&
            !app.RunAsAdmin)
        {
            _log.LogWarning(
                "Denied force-elevate for non-privileged {Caller}: exe={Exe} is not RunAsAdmin",
                caller.Name, app.Exe);
            return new PipeResponse
            {
                Version = 1,
                Ok = false,
                Error = "elevation denied: allowlisted app is not marked @ADMIN / runAsAdmin"
            };
        }

        if (wantsElevated)
        {
            _companionService.EnsureCompanions(app);
            result = _elevatedLauncher.LaunchElevated(app);
        }
        else
        {
            result = _sessionLauncher.LaunchInSession(app);
        }

        if (result.Ok)
        {
            RememberElevateDedup(appId, app.Exe, result.Pid);
            return new PipeResponse { Version = 1, Ok = true, Pid = result.Pid };
        }

        return new PipeResponse { Version = 1, Ok = false, Error = result.Error };
    }

    private LaunchResolveResult ResolvePrivilegedLaunch(PipeRequest request, int appId)
    {
        if (!string.IsNullOrWhiteSpace(request.Exe))
        {
            string exe = request.Exe.Trim();
            string workingDir = string.IsNullOrWhiteSpace(request.WorkingDir)
                ? (Path.GetDirectoryName(exe) ?? "")
                : request.WorkingDir.Trim();
            var app = new ResolvedApp
            {
                Exe = exe,
                Args = request.Args ?? "",
                WorkingDir = workingDir,
                RunAsAdmin = string.Equals(request.Op, "launch-elevated", StringComparison.OrdinalIgnoreCase)
            };
            _log.LogInformation(
                "Privileged launch override op={Op} exe={Exe} workingDir={Dir}",
                request.Op, app.Exe, app.WorkingDir);
            return LaunchResolveResult.Success(app, appId);
        }

        if (request.AppID == null)
            return LaunchResolveResult.Fail("appID required");

        appId = request.AppID.Value;
        string? expectedExe = null;
        var mappedEarly = _allowlistService.Map(appId);
        if (mappedEarly != null)
            expectedExe = mappedEarly.Exe;

        var dedup = TryDedupElevate(appId, expectedExe);
        if (dedup != null)
            return LaunchResolveResult.Early(dedup);

        var mapped = mappedEarly;
        if (mapped == null)
        {
            _log.LogWarning("AppID {AppId} not found in allowlist", appId);
            return LaunchResolveResult.Fail($"appID {appId} not found");
        }

        // Privileged callers may still override Args / WorkingDir (smoke / operator tooling).
        if (!string.IsNullOrEmpty(request.Args) || !string.IsNullOrEmpty(request.WorkingDir))
        {
            mapped = new ResolvedApp
            {
                Exe = mapped.Exe,
                Args = !string.IsNullOrEmpty(request.Args) ? request.Args : mapped.Args,
                WorkingDir = !string.IsNullOrEmpty(request.WorkingDir) ? request.WorkingDir : mapped.WorkingDir,
                Kind = mapped.Kind,
                RunAsAdmin = mapped.RunAsAdmin
            };
        }

        return LaunchResolveResult.Success(mapped, appId);
    }

    private LaunchResolveResult ResolveRestrictedLaunch(PipeRequest request, int appId)
    {
        // Prefer AppID when non-zero; ignore client Args / WorkingDir (F-03).
        if (request.AppID is int reqId && reqId != 0)
        {
            appId = reqId;
            var mapped = _allowlistService.Map(appId);
            if (mapped == null)
            {
                _log.LogWarning("AppID {AppId} not found in allowlist (restricted caller)", appId);
                return LaunchResolveResult.Fail($"appID {appId} not found");
            }

            var dedup = TryDedupElevate(appId, mapped.Exe);
            if (dedup != null)
                return LaunchResolveResult.Early(dedup);

            if (!string.IsNullOrEmpty(request.Args) || !string.IsNullOrEmpty(request.WorkingDir))
            {
                _log.LogInformation(
                    "Ignoring client Args/WorkingDir override for restricted caller appID={AppId}",
                    appId);
            }

            return LaunchResolveResult.Success(mapped, appId);
        }

        if (string.IsNullOrWhiteSpace(request.Exe))
            return LaunchResolveResult.Fail("appID or allowlisted exe required");

        string exe = request.Exe.Trim();
        string args = request.Args ?? "";

        ResolvedApp? matched = _allowlistService.TryMapByLaunch(exe, args, out int mappedAppId);
        if (matched == null)
            matched = _elevatedHelpers.TryMap(exe, args);
        else if (mappedAppId != 0)
            appId = mappedAppId;

        if (matched == null)
        {
            _log.LogWarning(
                "Denied exe override for restricted caller: exe={Exe} args={Args} (not on allowlist/helpers)",
                exe, args);
            return LaunchResolveResult.Fail(
                "exe not allowlisted: use a Sunshine AppID or an exact allowlisted/helper exe+args");
        }

        // IFEO play-elevated sends appID=0; after allowlist maps AppID, dedup Steam retries.
        var exeDedup = TryDedupElevate(appId, matched.Exe);
        if (exeDedup != null)
            return LaunchResolveResult.Early(exeDedup);

        _log.LogInformation(
            "Restricted launch matched allowlist/helper exe={Exe} runAsAdmin={Admin} appId={AppId}",
            matched.Exe, matched.RunAsAdmin, appId);
        return LaunchResolveResult.Success(matched, appId);
    }

    private static string ElevateDedupKey(int appId, string? exe)
    {
        // Prefer exe identity so steam -applaunch AppID never aliases the game binary.
        string norm = LaunchPathUtil.NormalizePath(exe ?? "");
        if (!string.IsNullOrEmpty(norm))
            return "elevate:exe:" + norm;
        if (appId != 0)
            return "elevate:app:" + appId;
        return "";
    }

    private void RememberElevateDedup(int appId, string? exe, uint pid)
    {
        string key = ElevateDedupKey(appId, exe);
        if (string.IsNullOrEmpty(key) || pid == 0)
            return;

        string leaf = Path.GetFileName(LaunchPathUtil.NormalizePath(exe ?? "")) ?? "";
        lock (_dedupLock)
        {
            _dedupWindow[key] = (DateTime.UtcNow, pid, leaf);
        }
    }

    private PipeResponse? TryDedupElevate(int appId, string? expectedExe)
    {
        string key = ElevateDedupKey(appId, expectedExe);
        if (string.IsNullOrEmpty(key))
            return null;

        string expectedLeaf = Path.GetFileName(LaunchPathUtil.NormalizePath(expectedExe ?? "")) ?? "";

        lock (_dedupLock)
        {
            if (!_dedupWindow.TryGetValue(key, out var existing))
                return null;

            bool alive = IsMatchingElevateProcessAlive(existing.Pid, expectedLeaf, existing.ExeLeaf);
            double ageSec = (DateTime.UtcNow - existing.Time).TotalSeconds;

            // Prefer live matching game PID (Steam IFEO retry spam).
            if (alive || (ageSec < 5 && string.Equals(existing.ExeLeaf, expectedLeaf, StringComparison.OrdinalIgnoreCase)))
            {
                if (alive)
                    _dedupWindow[key] = (DateTime.UtcNow, existing.Pid, existing.ExeLeaf);

                _log.LogInformation(
                    "Elevate dedup hit key={Key} PID {Pid} (alive={Alive} ageSec={Age:0.0} leaf={Leaf})",
                    key, existing.Pid, alive, ageSec, existing.ExeLeaf);
                return new PipeResponse { Version = 1, Ok = true, Pid = existing.Pid };
            }
        }

        return null;
    }

    private static bool IsMatchingElevateProcessAlive(uint pid, string expectedLeaf, string storedLeaf)
    {
        if (pid == 0)
            return false;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            if (p.HasExited)
                return false;

            // Reject steam.exe (or any other image) left over from a wrong prior dedup key.
            string want = !string.IsNullOrEmpty(expectedLeaf) ? expectedLeaf : storedLeaf;
            if (string.IsNullOrEmpty(want))
                return true;

            string procName = p.ProcessName + ".exe";
            if (!string.Equals(procName, want, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(p.ProcessName, Path.GetFileNameWithoutExtension(want), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static uint ReadUInt32(NamedPipeServerStream pipe)
    {
        byte[] lenBuf = new byte[4];
        int read = pipe.Read(lenBuf, 0, 4);
        if (read < 4) return 0;
        return BitConverter.ToUInt32(lenBuf, 0);
    }

    private static void SendResponse(NamedPipeServerStream pipe, PipeResponse response)
    {
        string json = JsonSerializer.Serialize(response, JsonOptions);
        byte[] jsonBytes = Encoding.UTF8.GetBytes(json);
        byte[] lenBytes = BitConverter.GetBytes(jsonBytes.Length);
        pipe.Write(lenBytes, 0, 4);
        pipe.Write(jsonBytes, 0, jsonBytes.Length);
        pipe.WaitForPipeDrain();
    }

    private void CleanupDedup()
    {
        lock (_dedupLock)
        {
            var cutoff = DateTime.UtcNow.AddSeconds(-10);
            var toRemove = new List<string>();
            foreach (var kv in _dedupWindow)
            {
                if (kv.Value.Time >= cutoff)
                    continue;
                // Keep entries whose matching game process is still running.
                if (IsMatchingElevateProcessAlive(kv.Value.Pid, kv.Value.ExeLeaf, kv.Value.ExeLeaf))
                    continue;
                toRemove.Add(kv.Key);
            }
            foreach (var key in toRemove)
                _dedupWindow.Remove(key);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _dedupCleanup.Dispose();
        _cts.Dispose();
    }

    private void TryShowSessionLaunchNotification(string title, string message)
    {
        _ = Task.Run(() =>
        {
            try
            {
                string launcherExe = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "NextGPU", "Launcher", "NextGPU.Launcher.exe");
                if (!File.Exists(launcherExe))
                    return;

                string safeTitle = title.Replace("\"", "'");
                string safeMsg = message.Replace("\"", "'");
                _sessionLauncher.LaunchInSession(new ResolvedApp
                {
                    Exe = launcherExe,
                    Args = $"--notify \"{safeTitle}\" \"{safeMsg}\"",
                    WorkingDir = Path.GetDirectoryName(launcherExe) ?? ""
                });
            }
            catch
            {
                // Best-effort UI notification only.
            }
        });
    }

    private readonly record struct CallerAuth(bool IsPrivileged, string Name);

    private sealed class LaunchResolveResult
    {
        public bool Ok { get; private init; }
        public ResolvedApp? App { get; private init; }
        public int AppId { get; private init; }
        public PipeResponse? ErrorResponse { get; private init; }
        public PipeResponse? EarlyResponse { get; private init; }

        public static LaunchResolveResult Success(ResolvedApp app, int appId) => new()
        {
            Ok = true,
            App = app,
            AppId = appId
        };

        public static LaunchResolveResult Fail(string error) => new()
        {
            Ok = false,
            ErrorResponse = new PipeResponse { Version = 1, Ok = false, Error = error }
        };

        public static LaunchResolveResult Early(PipeResponse response) => new()
        {
            Ok = false,
            EarlyResponse = response
        };
    }
}

public sealed class PipeRequest
{
    public int Version { get; set; }
    public string? Op { get; set; }
    public int? AppID { get; set; }
    public string? Exe { get; set; }
    public string? Args { get; set; }
    public string? WorkingDir { get; set; }
    public string? InstallDir { get; set; }
    public int? ParentPid { get; set; }
}

public sealed class PipeResponse
{
    public int Version { get; set; } = 1;
    public bool Ok { get; set; }
    public uint Pid { get; set; }
    public int? ExitCode { get; set; }
    public string? Error { get; set; }
}
