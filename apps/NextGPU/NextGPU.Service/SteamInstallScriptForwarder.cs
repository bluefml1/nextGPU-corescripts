using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;

namespace NextGPU.Service;

/// <summary>
/// Forwards Steam\bin\SteamService.exe /installscript to the real binary after
/// Steam Client Service is ready. NextGPU does not run the script itself.
/// </summary>
public sealed class SteamInstallScriptForwarder
{
    private const int InstallTimeoutMs = 45 * 60 * 1000;

    private readonly ILogger _log;
    private readonly AllowlistService _allowlist;
    private readonly PlayPrivilegeHandoff _play;

    public SteamInstallScriptForwarder(
        ILogger log,
        AllowlistService allowlist,
        PlayPrivilegeHandoff play)
    {
        _log = log;
        _allowlist = allowlist;
        _play = play;
    }

    public PipeResponse ForwardOnly(string? rawArgs)
    {
        SteamClientServiceEnsurer.EnsureReady(_log);
        if (!TryParseInstallScript(rawArgs, out _, out string forwardedArgs))
            return new PipeResponse { Version = 1, Ok = true, ExitCode = 0 };

        if (!File.Exists(SteamClientServiceEnsurer.SteamBinServiceExe))
        {
            return new PipeResponse
            {
                Version = 1,
                Ok = false,
                ExitCode = 1,
                Error = "Steam\\bin\\SteamService.exe not found"
            };
        }

        SteamServiceIfeo.Unregister(_log);
        AdminHelperIfeo.UnregisterAll(_log);
        int exitCode = RunRealSteamService(forwardedArgs);
        _log.LogInformation("SteamService.exe forwarded without intervention, exit {Code}", exitCode);
        return new PipeResponse
        {
            Version = 1,
            Ok = exitCode == 0,
            ExitCode = exitCode,
            Error = exitCode == 0 ? null : "installscript exit " + exitCode
        };
    }

    public PipeResponse Handle(string? rawArgs)
    {
        SteamClientServiceEnsurer.EnsureReady(_log);

        if (!TryParseInstallScript(rawArgs, out string scriptPath, out string forwardedArgs))
        {
            _log.LogInformation("ensure-steam-client-service: not /installscript; service ready");
            return new PipeResponse { Version = 1, Ok = true, ExitCode = 0 };
        }

        _log.LogInformation("ensure-steam-client-service /installscript script={Script} args={Args}", scriptPath, forwardedArgs);

        if (!TryAcceptScript(scriptPath, forwardedArgs, out string installRoot, out string? reject))
        {
            _log.LogWarning("Rejected /installscript path {Script}: {Reason}", scriptPath, reject);
            return new PipeResponse { Version = 1, Ok = false, ExitCode = 1, Error = reject };
        }

        if (!File.Exists(SteamClientServiceEnsurer.SteamBinServiceExe))
        {
            return new PipeResponse
            {
                Version = 1,
                Ok = false,
                ExitCode = 1,
                Error = "Steam\\bin\\SteamService.exe not found"
            };
        }

        List<string> installerPaths = GamePrereqDiscovery.CollectInstallScriptProcessPaths(scriptPath, installRoot, _log);
        if (installerPaths.Count == 0)
        {
            List<string> remembered = _play.CopyRegisteredHelpers();
            if (remembered.Count > 0)
            {
                installerPaths = remembered;
                _log.LogWarning(
                    "Installscript paths unavailable; using {Count} helper(s) remembered at Play",
                    remembered.Count);
            }
        }

        _log.LogInformation("Installscript helper IFEO suspend count={Count}", installerPaths.Count);
        _play.BeginInstallScript(installerPaths);
        try
        {
            using IDisposable? binSuspend = SteamServiceIfeo.TrySuspendBinDebugger(_log);
            using IDisposable helperSuspend = AdminHelperIfeo.SuspendFilters(_log, installerPaths);
            int exitCode = RunRealSteamService(forwardedArgs);
            _log.LogInformation("SteamService.exe /installscript exited {Code}", exitCode);
            return new PipeResponse
            {
                Version = 1,
                Ok = exitCode == 0,
                ExitCode = exitCode,
                Error = exitCode == 0 ? null : "installscript exit " + exitCode
            };
        }
        finally
        {
            _play.EndInstallScript(installerPaths);
        }
    }

    private int RunRealSteamService(string arguments)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = SteamClientServiceEnsurer.SteamBinServiceExe,
                Arguments = arguments,
                WorkingDirectory = Path.GetDirectoryName(SteamClientServiceEnsurer.SteamBinServiceExe) ?? "",
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        if (!proc.Start())
            return 1;

        if (!proc.WaitForExit(InstallTimeoutMs))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            _log.LogWarning("SteamService.exe /installscript timed out after {Ms}ms", InstallTimeoutMs);
            return 1;
        }

        try { return proc.ExitCode; }
        catch { return 1; }
    }

    private bool TryAcceptScript(string scriptPath, string forwardedArgs, out string installRoot, out string? reject)
    {
        installRoot = "";
        reject = null;

        if (string.IsNullOrWhiteSpace(scriptPath) || !File.Exists(scriptPath))
        {
            reject = "installscript path missing";
            return false;
        }

        if (LaunchPathUtil.IsRenterPath(scriptPath))
        {
            reject = "renter user path is not allowed";
            return false;
        }

        string full = LaunchPathUtil.NormalizePath(scriptPath);
        string resolved = LaunchPathUtil.ResolveFinalTarget(full) ?? full;
        if (LaunchPathUtil.IsRenterPath(resolved))
        {
            reject = "installscript link resolves to a renter path";
            return false;
        }

        string? playDir = _play.CurrentInstallDir;
        int scriptAppId = ParseInstallScriptAppId(forwardedArgs, resolved);
        int playSteamAppId = _play.CurrentSteamAppId;
        if (scriptAppId != 0 && playSteamAppId != 0 && scriptAppId != playSteamAppId)
        {
            reject = "installscript AppID does not match the current Play";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(playDir) && IsUnderGameOrLibrary(resolved, playDir))
        {
            installRoot = playDir;
            return true;
        }

        // Steam CommonRedist scripts live in Steamworks Shared on the Steam client
        // library, even when the current Play game is installed in another library.
        if (!string.IsNullOrWhiteSpace(playDir) && IsSteamworksSharedInstallScript(resolved))
        {
            installRoot = Path.GetDirectoryName(resolved) ?? resolved;
            _log.LogInformation(
                "Accepted Steamworks Shared installscript for current Play dir={Dir} script={Script}",
                playDir, resolved);
            return true;
        }

        if (_allowlist.IsKnownInstallDirectory(Path.GetDirectoryName(resolved) ?? resolved))
        {
            installRoot = Path.GetDirectoryName(resolved) ?? resolved;
            return true;
        }

        string? library = SteamLibraryRoot(resolved);
        if (!string.IsNullOrWhiteSpace(library) && LibraryBelongsToAllowlist(library))
        {
            installRoot = !string.IsNullOrWhiteSpace(playDir) ? playDir : library;
            return true;
        }

        reject = "installscript is not under the allowlisted game or its Steam library";
        return false;
    }

    internal static bool IsSteamworksSharedInstallScript(string path)
    {
        string full = path.Replace('/', '\\');
        return full.IndexOf(@"\steamapps\common\Steamworks Shared\", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    internal static int ParseInstallScriptAppId(string forwardedArgs, string scriptPath)
    {
        if (string.IsNullOrWhiteSpace(forwardedArgs))
            return 0;

        List<string> tokens = SplitArgs(forwardedArgs);
        int flag = tokens.FindIndex(t => t.Equals("/installscript", StringComparison.OrdinalIgnoreCase)
            || t.Equals("-installscript", StringComparison.OrdinalIgnoreCase));
        if (flag < 0 || flag + 2 >= tokens.Count)
            return 0;

        return int.TryParse(tokens[flag + 2].Trim().Trim('"'), out int appId) ? appId : 0;
    }

    private bool LibraryBelongsToAllowlist(string libraryRoot)
    {
        // A script under this library is accepted only when some allowlisted game lives in the same library.
        string common = Path.Combine(libraryRoot, "steamapps", "common");
        if (!Directory.Exists(common))
            return _allowlist.IsKnownInstallDirectory(libraryRoot);

        try
        {
            foreach (string dir in Directory.EnumerateDirectories(common))
            {
                if (_allowlist.IsKnownInstallDirectory(dir))
                    return true;
            }
        }
        catch
        {
            return false;
        }

        return false;
    }

    internal static bool IsUnderGameOrLibrary(string path, string gameInstallDir)
    {
        string game = LaunchPathUtil.NormalizePath(gameInstallDir);
        string resolvedGame = LaunchPathUtil.ResolveFinalTarget(game) ?? game;
        if (LaunchPathUtil.IsUnderDirectory(path, resolvedGame))
            return true;

        string? library = SteamLibraryRoot(resolvedGame);
        return !string.IsNullOrWhiteSpace(library) && LaunchPathUtil.IsUnderDirectory(path, library);
    }

    internal static string? SteamLibraryRoot(string path)
    {
        string full = path.Replace('/', '\\');
        int idx = full.IndexOf("\\steamapps\\", StringComparison.OrdinalIgnoreCase);
        if (idx <= 0)
            return null;
        return full[..idx];
    }

    internal static bool TryParseInstallScript(string? rawArgs, out string scriptPath, out string forwardedArgs)
    {
        scriptPath = "";
        forwardedArgs = "";
        if (string.IsNullOrWhiteSpace(rawArgs))
            return false;

        List<string> tokens = SplitArgs(rawArgs);
        int flag = tokens.FindIndex(t => t.Equals("/installscript", StringComparison.OrdinalIgnoreCase)
            || t.Equals("-installscript", StringComparison.OrdinalIgnoreCase));
        if (flag < 0 || flag + 1 >= tokens.Count)
            return false;

        scriptPath = tokens[flag + 1].Trim().Trim('"');
        var sb = new StringBuilder();
        for (int i = 0; i < tokens.Count; i++)
        {
            if (i == 0 && LooksLikeSteamServicePath(tokens[i]))
                continue;
            if (sb.Length > 0)
                sb.Append(' ');
            sb.Append(QuoteIfNeeded(tokens[i]));
        }

        forwardedArgs = sb.ToString();
        return !string.IsNullOrWhiteSpace(scriptPath);
    }

    private static bool LooksLikeSteamServicePath(string token)
    {
        string leaf = Path.GetFileName(token.Trim().Trim('"'));
        return leaf.Equals("SteamService.exe", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("steamservice.exe", StringComparison.OrdinalIgnoreCase);
    }

    internal static List<string> SplitArgs(string raw)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;
        foreach (char c in raw)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }

            current.Append(c);
        }

        if (current.Length > 0)
            tokens.Add(current.ToString());
        return tokens;
    }

    private static string QuoteIfNeeded(string token)
    {
        if (token.Length == 0 || token.IndexOfAny([' ', '\t', '"']) >= 0)
            return "\"" + token.Replace("\"", "\\\"") + "\"";
        return token;
    }
}
