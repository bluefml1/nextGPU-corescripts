using System;
using System.Collections.Generic;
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
    private readonly Dictionary<int, (DateTime Time, uint Pid)> _dedupWindow = new();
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
        LaunchCompanionService companionService)
    {
        _log = log;
        _allowlistService = allowlistService;
        _elevatedHelpers = elevatedHelpers;
        _sessionLauncher = sessionLauncher;
        _elevatedLauncher = elevatedLauncher;
        _companionService = companionService;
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

        if (request.Op == "launch" || request.Op == "launch-elevated")
        {
            return HandleLaunch(request, caller);
        }

        return new PipeResponse { Version = 1, Ok = false, Error = $"unknown op: {request.Op}" };
    }

    private PipeResponse HandleLaunch(PipeRequest request, CallerAuth caller)
    {
        ResolvedApp? app;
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
            if (appId != 0)
            {
                lock (_dedupLock)
                {
                    _dedupWindow[appId] = (DateTime.UtcNow, result.Pid);
                }
            }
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
                RunAsAdmin = request.Op == "launch-elevated"
            };
            _log.LogInformation("Privileged launch override exe={Exe} workingDir={Dir}", app.Exe, app.WorkingDir);
            return LaunchResolveResult.Success(app, appId);
        }

        if (request.AppID == null)
            return LaunchResolveResult.Fail("appID required");

        appId = request.AppID.Value;
        var dedup = TryDedup(appId);
        if (dedup != null)
            return LaunchResolveResult.Early(dedup);

        var mapped = _allowlistService.Map(appId);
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
            var dedup = TryDedup(appId);
            if (dedup != null)
                return LaunchResolveResult.Early(dedup);

            var mapped = _allowlistService.Map(appId);
            if (mapped == null)
            {
                _log.LogWarning("AppID {AppId} not found in allowlist (restricted caller)", appId);
                return LaunchResolveResult.Fail($"appID {appId} not found");
            }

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

        var matched = _allowlistService.TryMapByLaunch(exe, args)
                      ?? _elevatedHelpers.TryMap(exe, args);

        if (matched == null)
        {
            _log.LogWarning(
                "Denied exe override for restricted caller: exe={Exe} args={Args} (not on allowlist/helpers)",
                exe, args);
            return LaunchResolveResult.Fail(
                "exe not allowlisted: use a Sunshine AppID or an exact allowlisted/helper exe+args");
        }

        _log.LogInformation(
            "Restricted launch matched allowlist/helper exe={Exe} runAsAdmin={Admin}",
            matched.Exe, matched.RunAsAdmin);
        return LaunchResolveResult.Success(matched, appId);
    }

    private PipeResponse? TryDedup(int appId)
    {
        lock (_dedupLock)
        {
            if (_dedupWindow.TryGetValue(appId, out var existing) &&
                (DateTime.UtcNow - existing.Time).TotalSeconds < 5)
            {
                _log.LogInformation("Dedup hit for appID {AppId}, returning existing PID {Pid}", appId, existing.Pid);
                return new PipeResponse { Version = 1, Ok = true, Pid = existing.Pid };
            }
        }

        return null;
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
            var toRemove = _dedupWindow.Where(kv => kv.Value.Time < cutoff).Select(kv => kv.Key).ToList();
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
}

public sealed class PipeResponse
{
    public int Version { get; set; } = 1;
    public bool Ok { get; set; }
    public uint Pid { get; set; }
    public string? Error { get; set; }
}
