using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace NextGPU.Service;

public sealed class GamePrereqService
{
    private const int DefaultStepTimeoutMs = 30 * 60 * 1000;

    private readonly ILogger<GamePrereqService> _log;
    private readonly ElevatedLauncher _elevatedLauncher;
    private readonly AllowlistService _allowlist;
    private readonly CredentialService _credentialService;
    private readonly object _gate = new();

    public GamePrereqService(
        ILogger<GamePrereqService> log,
        ElevatedLauncher elevatedLauncher,
        AllowlistService allowlist,
        CredentialService credentialService)
    {
        _log = log;
        _elevatedLauncher = elevatedLauncher;
        _allowlist = allowlist;
        _credentialService = credentialService;
    }

    public PipeResponse Ensure(int appId, string? installDir)
    {
        lock (_gate)
        {
            var status = new GamePrereqStatusWriter(_log);
            try
            {
                string? dir = ResolveInstallDir(appId, installDir);
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                {
                    status.Log("WARN", $"Install directory missing appId={appId} dir={installDir}");
                    status.Write(new GamePrereqStatusDto
                    {
                        Phase = "done",
                        AppId = appId > 0 ? appId : null,
                        Message = "no install dir"
                    });
                    return new PipeResponse { Version = 1, Ok = true };
                }

                dir = Path.GetFullPath(dir);
                if (!IsInstallDirAllowed(dir, appId))
                {
                    status.Log("ERROR", $"Install dir not allowlisted: {dir}");
                    status.Write(new GamePrereqStatusDto { Phase = "error", Message = "install dir not allowlisted", InstallDir = dir, AppId = appId > 0 ? appId : null });
                    return new PipeResponse { Version = 1, Ok = false, Error = "install dir not allowlisted / not under Steam library" };
                }

                List<GamePrereqStep> steps = GamePrereqDiscovery.Discover(dir, _log);
                status.Log("INFO", $"Discovered {steps.Count} Admin-predicted step(s) under {dir}");
                status.Write(new GamePrereqStatusDto
                {
                    Phase = "running",
                    AppId = appId > 0 ? appId : null,
                    InstallDir = dir,
                    Index = 0,
                    Total = steps.Count,
                    Message = "starting"
                });

                int index = 0;
                foreach (GamePrereqStep step in steps)
                {
                    index++;
                    status.Write(new GamePrereqStatusDto
                    {
                        Phase = "running",
                        AppId = appId > 0 ? appId : null,
                        InstallDir = dir,
                        Index = index,
                        Total = steps.Count,
                        Current = step.Name,
                        Message = step.Kind == GamePrereqKind.CopyFiles ? "copy files" : step.ProcessPath
                    });

                    try
                    {
                        if (step.Kind == GamePrereqKind.CopyFiles)
                        {
                            RunCopyFiles(step, status);
                            continue;
                        }

                        if (step.Kind == GamePrereqKind.Registry)
                        {
                            RunRegistryEntries(step, status);
                            continue;
                        }

                        if (IsRunKeySatisfied(step))
                        {
                            status.Log("INFO", $"Skip (run key present): {step.Name}");
                            continue;
                        }

                        if (!File.Exists(step.ProcessPath) &&
                            !step.ProcessPath.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                        {
                            status.Log("WARN", $"Missing process, skip: {step.ProcessPath}");
                            continue;
                        }

                        status.Log("INFO", $"Run Admin: {step.Name} => {step.ProcessPath} {step.Arguments}");
                        if (!RunElevatedAndWait(step, status))
                        {
                            status.Log("WARN", $"Step failed (fail-open): {step.Name}");
                            continue;
                        }

                        TrySetRunKeys(step, status);
                    }
                    catch (Exception ex)
                    {
                        status.Log("ERROR", $"Step '{step.Name}' exception (fail-open): {ex.Message}");
                    }
                }

                status.Write(new GamePrereqStatusDto
                {
                    Phase = "done",
                    AppId = appId > 0 ? appId : null,
                    InstallDir = dir,
                    Index = steps.Count,
                    Total = steps.Count,
                    Message = "complete"
                });
                status.Log("INFO", "Ensure complete (fail-open)");
                return new PipeResponse { Version = 1, Ok = true };
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "ensure-game-prereqs failed");
                status.Write(new GamePrereqStatusDto { Phase = "error", Message = ex.Message, AppId = appId > 0 ? appId : null });
                // Fail-open for launch path
                return new PipeResponse { Version = 1, Ok = true, Error = ex.Message };
            }
        }
    }

    private string? ResolveInstallDir(int appId, string? installDir)
    {
        if (!string.IsNullOrWhiteSpace(installDir) && Directory.Exists(installDir))
            return installDir.Trim();

        if (appId != 0)
        {
            ResolvedApp? mapped = _allowlist.Map(appId);
            if (mapped != null && !string.IsNullOrWhiteSpace(mapped.WorkingDir) && Directory.Exists(mapped.WorkingDir))
                return mapped.WorkingDir;
        }

        return installDir;
    }

    private bool IsInstallDirAllowed(string installDir, int appId)
    {
        if (LaunchPathUtil.IsRenterPath(installDir))
            return false;

        string full = Path.GetFullPath(installDir).TrimEnd('\\');
        if (appId != 0)
        {
            ResolvedApp? mapped = _allowlist.Map(appId);
            if (mapped != null && !string.IsNullOrWhiteSpace(mapped.WorkingDir))
            {
                string mappedDir = Path.GetFullPath(mapped.WorkingDir).TrimEnd('\\');
                if (full.Equals(mappedDir, StringComparison.OrdinalIgnoreCase) ||
                    full.StartsWith(mappedDir + "\\", StringComparison.OrdinalIgnoreCase) ||
                    mappedDir.StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        // Steam library heuristic: ...\steamapps\common\<game>
        if (full.Contains("\\steamapps\\common\\", StringComparison.OrdinalIgnoreCase))
            return true;

        return _allowlist.IsKnownInstallDirectory(full);
    }

    private void RunCopyFiles(GamePrereqStep step, GamePrereqStatusWriter status)
    {
        foreach ((string src, string dst) in step.CopyPairs)
        {
            try
            {
                string srcFull = Path.GetFullPath(src);
                string dstFull = Path.GetFullPath(dst);
                if (LaunchPathUtil.IsRenterPath(srcFull) || LaunchPathUtil.IsRenterPath(dstFull))
                {
                    status.Log("ERROR", $"Blocked CopyFiles involving renter path: {srcFull} -> {dstFull}");
                    continue;
                }
                if (!File.Exists(srcFull))
                {
                    status.Log("WARN", $"Copy src missing: {srcFull}");
                    continue;
                }

                string? dstDir = Path.GetDirectoryName(dstFull);
                if (!string.IsNullOrEmpty(dstDir))
                    Directory.CreateDirectory(dstDir);

                File.Copy(srcFull, dstFull, overwrite: true);
                status.Log("INFO", $"Copied {srcFull} -> {dstFull}");
            }
            catch (Exception ex)
            {
                status.Log("WARN", $"Copy failed {src} -> {dst}: {ex.Message}");
            }
        }
    }

    private void RunRegistryEntries(GamePrereqStep step, GamePrereqStatusWriter status)
    {
        int applied = 0;
        foreach (var (rawKey, valueName, valueData, isDword) in step.RegistryEntries)
        {
            try
            {
                if (!TryParseAnyRegPath(rawKey, out RegistryHive hive, out string subKey, out bool use64))
                    continue;

                if (hive == RegistryHive.CurrentUser)
                {
                    string? sid = TryGetSteamUserSid();
                    if (sid == null) continue;
                    using RegistryKey users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Default);
                    using RegistryKey? sidRoot = users.OpenSubKey(sid);
                    if (sidRoot == null) continue;
                    using RegistryKey k = users.CreateSubKey(sid + "\\" + subKey, writable: true)!;
                    SetRegValue(k, valueName, valueData, isDword);
                    applied++;
                    continue;
                }

                using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, use64 ? RegistryView.Registry64 : RegistryView.Registry32);
                using RegistryKey key = baseKey.CreateSubKey(subKey, writable: true)!;
                SetRegValue(key, valueName, valueData, isDword);
                applied++;
            }
            catch (Exception ex)
            {
                status.Log("WARN", $"Registry entry failed ({rawKey}\\{valueName}): {ex.Message}");
            }
        }
        status.Log("INFO", $"Applied {applied}/{step.RegistryEntries.Count} installscript Registry entry/entries");
    }

    private static void SetRegValue(RegistryKey key, string valueName, string valueData, bool isDword)
    {
        if (string.IsNullOrEmpty(valueName) && string.IsNullOrEmpty(valueData) && !isDword)
            return; // key-only creation
        string? name = valueName.Equals("(Default)", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(valueName)
            ? null
            : valueName;
        if (isDword && int.TryParse(valueData, out int num))
            key.SetValue(name, num, RegistryValueKind.DWord);
        else
            key.SetValue(name, valueData, RegistryValueKind.String);
    }

    private static bool TryParseAnyRegPath(string raw, out RegistryHive hive, out string subKey, out bool use64)
    {
        hive = RegistryHive.LocalMachine;
        subKey = "";
        use64 = true;

        string p = raw.Trim().Replace('/', '\\');
        use64 = !p.Contains("WOW64_32", StringComparison.OrdinalIgnoreCase);

        Match m = Regex.Match(
            p,
            @"^(?<root>HKEY_CLASSES_ROOT|HKCR|HKEY_LOCAL_MACHINE|HKEY_CURRENT_USER|HKLM|HKCU)(?:_WOW64_32|_WOW64_64)?\\(?<rest>.+)$",
            RegexOptions.IgnoreCase);
        if (!m.Success)
            return false;

        string root = m.Groups["root"].Value.ToUpperInvariant();
        subKey = m.Groups["rest"].Value;
        hive = root switch
        {
            "HKEY_CLASSES_ROOT" or "HKCR" => RegistryHive.ClassesRoot,
            "HKEY_CURRENT_USER" or "HKCU" => RegistryHive.CurrentUser,
            _ => RegistryHive.LocalMachine
        };
        return true;
    }

    private bool RunElevatedAndWait(GamePrereqStep step, GamePrereqStatusWriter status)
    {
        if (LaunchPathUtil.IsRenterPath(step.ProcessPath) ||
            LaunchPathUtil.ContainsRenterPathReference(step.Arguments))
        {
            status.Log("ERROR", $"Blocked prereq step involving renter path: {step.ProcessPath}");
            return false;
        }

        string exe;
        string args;
        string cwd;

        string ext = Path.GetExtension(step.ProcessPath);
        if (ext.Equals(".msi", StringComparison.OrdinalIgnoreCase))
        {
            exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "msiexec.exe");
            args = $"/i \"{step.ProcessPath}\" {step.Arguments}".Trim();
            cwd = Path.GetDirectoryName(step.ProcessPath) ?? "";
        }
        else if (ext.Equals(".bat", StringComparison.OrdinalIgnoreCase) ||
                 ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            args = $"/c \"\"{step.ProcessPath}\" {step.Arguments}\"".Trim();
            cwd = Path.GetDirectoryName(step.ProcessPath) ?? "";
        }
        else
        {
            exe = step.ProcessPath;
            args = QuoteUnquotedRegsvrPath(exe, step.Arguments);
            cwd = Path.GetDirectoryName(step.ProcessPath) ?? "";
        }

        // Silent/CLI tools (regsvr32, msiexec, /s, /quiet, /silent) exit quickly and do not
        // need an interactive GUI desktop — run directly as LocalSystem so they never trip
        // NextGPU.Launcher's 1500ms GUI settle check.
        if (IsHeadlessSilentStep(exe, args))
        {
            return RunLocalSystemAndWait(exe, args, cwd, step.Name, status);
        }

        LaunchResult result = _elevatedLauncher.LaunchElevated(new ResolvedApp
        {
            Exe = exe,
            Args = args,
            WorkingDir = cwd,
            RunAsAdmin = true
        });

        if (!result.Ok)
        {
            status.Log("WARN", $"Elevate failed: {result.Error}");
            return false;
        }

        if (result.Pid == 0)
            return true;

        try
        {
            using var proc = Process.GetProcessById((int)result.Pid);
            if (!proc.WaitForExit(DefaultStepTimeoutMs))
            {
                status.Log("WARN", $"Timeout waiting for PID {result.Pid} ({step.Name})");
                return false;
            }

            status.Log("INFO", $"Process exited pid={result.Pid} code={SafeExitCode(proc)}");
            return true;
        }
        catch (ArgumentException)
        {
            status.Log("INFO", $"PID {result.Pid} already exited");
            return true;
        }
    }

    private static bool IsHeadlessSilentStep(string exe, string args)
    {
        string leaf = Path.GetFileName(exe);
        if (leaf.Equals("regsvr32.exe", StringComparison.OrdinalIgnoreCase) ||
            leaf.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return Regex.IsMatch(args ?? "", @"(?i)(^|\s)(/quiet|/q\b|/silent|/s\b|/verysilent)");
    }

    private static string QuoteUnquotedRegsvrPath(string exe, string args)
    {
        if (!Path.GetFileName(exe).Equals("regsvr32.exe", StringComparison.OrdinalIgnoreCase))
            return args;
        if (string.IsNullOrWhiteSpace(args) || args.Contains('"'))
            return args;
        // e.g. "/s Z:\SteamLibrary\steamapps\common\TrackMania Nations Forever\ThumbGbx.dll"
        Match m = Regex.Match(args, @"^(?<flags>(?:(?:/|-)\S+\s+)*)(?<path>[A-Za-z]:\\.+)$");
        if (m.Success)
        {
            string flags = m.Groups["flags"].Value;
            string path = m.Groups["path"].Value.Trim();
            if (path.Contains(' '))
                return $"{flags}\"{path}\"";
        }
        return args;
    }

    private static bool RunLocalSystemAndWait(
        string exe, string args, string cwd, string stepName, GamePrereqStatusWriter status)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    WorkingDirectory = Directory.Exists(cwd) ? cwd : "",
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            proc.Start();
            if (!proc.WaitForExit(DefaultStepTimeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                status.Log("WARN", $"Timeout waiting for LocalSystem step ({stepName})");
                return false;
            }
            int code = SafeExitCode(proc);
            status.Log("INFO", $"LocalSystem step exited ({stepName}) code={code}");
            // 0 = success, 3010 = reboot required (ok), 1638 = already installed (ok)
            return code == 0 || code == 3010 || code == 1638;
        }
        catch (Exception ex)
        {
            status.Log("WARN", $"LocalSystem step failed ({stepName}): {ex.Message}");
            return false;
        }
    }

    private static int SafeExitCode(Process proc)
    {
        try { return proc.ExitCode; }
        catch { return -1; }
    }

    private bool IsRunKeySatisfied(GamePrereqStep step)
    {
        if (!string.IsNullOrWhiteSpace(step.HasRunStringKey))
        {
            if (TryReadRegistryString(step.HasRunStringKey!, out string? value))
            {
                if (string.IsNullOrEmpty(step.HasRunStringValue))
                    return !string.IsNullOrEmpty(value);
                return string.Equals(value, step.HasRunStringValue, StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }

        if (!string.IsNullOrWhiteSpace(step.HasRunKey))
            return RegistryRunValueSatisfied(step.HasRunKey!, step.Name);

        return false;
    }

    private void TrySetRunKeys(GamePrereqStep step, GamePrereqStatusWriter status)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(step.HasRunStringKey))
            {
                WriteRegistryString(step.HasRunStringKey!, step.HasRunStringValue ?? "1");
                status.Log("INFO", $"Set HasRunStringKey {step.HasRunStringKey}={step.HasRunStringValue}");
            }

            if (!string.IsNullOrWhiteSpace(step.HasRunKey))
            {
                EnsureRegistryRunValue(step.HasRunKey!, step.Name);
                status.Log("INFO", $"Set HasRunKey {step.HasRunKey}\\{step.Name}=1");
            }
        }
        catch (Exception ex)
        {
            status.Log("WARN", $"Failed to set run key: {ex.Message}");
        }
    }

    private static bool TryParseRegPath(string raw, out RegistryHive hive, out string subKey, out bool use64)
    {
        hive = RegistryHive.LocalMachine;
        subKey = "";
        use64 = true;

        string p = raw.Trim().Replace('/', '\\');
        use64 = !p.Contains("WOW64_32", StringComparison.OrdinalIgnoreCase);

        Match m = Regex.Match(
            p,
            @"^(?<root>HKEY_LOCAL_MACHINE|HKEY_CURRENT_USER|HKLM|HKCU)(?:_WOW64_32|_WOW64_64)?\\(?<rest>.+)$",
            RegexOptions.IgnoreCase);
        if (!m.Success)
            return false;

        string root = m.Groups["root"].Value.ToUpperInvariant();
        subKey = m.Groups["rest"].Value;
        hive = root is "HKEY_CURRENT_USER" or "HKCU"
            ? RegistryHive.CurrentUser
            : RegistryHive.LocalMachine;
        return true;
    }

    private bool RegistryRunValueSatisfied(string rawPath, string valueName)
    {
        if (!TryParseRegPath(rawPath, out RegistryHive hive, out string subKey, out bool use64))
            return false;

        if (hive == RegistryHive.CurrentUser)
            return SteamUserRegistryRunValueSatisfied(subKey, valueName);

        using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, use64 ? RegistryView.Registry64 : RegistryView.Registry32);
        using RegistryKey? k = baseKey.OpenSubKey(subKey);
        if (k == null)
            return false;
        if (string.IsNullOrWhiteSpace(valueName))
            return true;
        object? v = k.GetValue(valueName);
        return IsTruthyRunValue(v);
    }

    private static bool IsTruthyRunValue(object? v)
    {
        if (v == null) return false;
        if (v is int i) return i >= 1;
        if (v is long l) return l >= 1;
        if (int.TryParse(v.ToString(), out int parsed)) return parsed >= 1;
        return !string.IsNullOrWhiteSpace(v.ToString());
    }

    private bool TryReadRegistryString(string rawPath, out string? value)
    {
        value = null;
        if (!TryParseRegPath(rawPath, out RegistryHive hive, out string subKey, out bool use64))
            return false;

        // HasRunStringKey usually points at a value name on a key — Steam format is often the key path with default value,
        // or key\value. Treat last segment as value name if OpenSubKey fails.
        string keyPath = subKey;
        string? valueName = null;
        int lastSlash = subKey.LastIndexOf('\\');
        if (lastSlash > 0)
        {
            string maybeKey = subKey[..lastSlash];
            string maybeVal = subKey[(lastSlash + 1)..];
            // Prefer full path as key first
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(
                hive == RegistryHive.CurrentUser ? RegistryHive.LocalMachine : hive,
                use64 ? RegistryView.Registry64 : RegistryView.Registry32);

            if (hive == RegistryHive.CurrentUser)
            {
                // Read via steam-user hive path under HKU when possible — fallback LM skip
                return TryReadSteamUserString(subKey, out value);
            }

            using (RegistryKey? full = baseKey.OpenSubKey(subKey))
            {
                if (full != null)
                {
                    object? def = full.GetValue(null);
                    value = def?.ToString();
                    return value != null;
                }
            }

            using RegistryKey? parent = baseKey.OpenSubKey(maybeKey);
            if (parent != null)
            {
                object? v = parent.GetValue(maybeVal);
                if (v != null)
                {
                    value = v.ToString();
                    return true;
                }
            }
        }

        if (hive == RegistryHive.CurrentUser)
            return TryReadSteamUserString(subKey, out value);

        using RegistryKey baseKey2 = RegistryKey.OpenBaseKey(hive, use64 ? RegistryView.Registry64 : RegistryView.Registry32);
        using RegistryKey? k = baseKey2.OpenSubKey(keyPath);
        if (k == null)
            return false;
        object? dv = k.GetValue(valueName);
        value = dv?.ToString();
        return value != null;
    }

    private void EnsureRegistryRunValue(string rawPath, string valueName)
    {
        if (!TryParseRegPath(rawPath, out RegistryHive hive, out string subKey, out bool use64))
            return;

        if (hive == RegistryHive.CurrentUser)
        {
            EnsureSteamUserRegistryRunValue(subKey, valueName);
            return;
        }

        using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, use64 ? RegistryView.Registry64 : RegistryView.Registry32);
        using RegistryKey k = baseKey.CreateSubKey(subKey, writable: true)!;
        if (!string.IsNullOrWhiteSpace(valueName))
            k.SetValue(valueName, 1, RegistryValueKind.DWord);
    }

    private void WriteRegistryString(string rawPath, string data)
    {
        if (!TryParseRegPath(rawPath, out RegistryHive hive, out string subKey, out bool use64))
            return;

        if (hive == RegistryHive.CurrentUser)
        {
            WriteSteamUserRegistryString(subKey, data);
            return;
        }

        string keyPath = subKey;
        string valueName = "";
        int lastSlash = subKey.LastIndexOf('\\');
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, use64 ? RegistryView.Registry64 : RegistryView.Registry32);

        using (RegistryKey? asKey = baseKey.OpenSubKey(subKey, writable: true))
        {
            if (asKey != null)
            {
                asKey.SetValue(null, data, RegistryValueKind.String);
                return;
            }
        }

        if (lastSlash > 0)
        {
            keyPath = subKey[..lastSlash];
            valueName = subKey[(lastSlash + 1)..];
            using RegistryKey k = baseKey.CreateSubKey(keyPath, writable: true)!;
            k.SetValue(valueName, data, RegistryValueKind.String);
            return;
        }

        using RegistryKey created = baseKey.CreateSubKey(subKey, writable: true)!;
        created.SetValue(null, data, RegistryValueKind.String);
    }

    private bool SteamUserRegistryRunValueSatisfied(string subKey, string valueName)
    {
        string? sid = TryGetSteamUserSid();
        if (sid == null)
            return false;
        using RegistryKey? hku = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Default).OpenSubKey(sid + "\\" + subKey);
        if (hku == null)
            return false;
        if (string.IsNullOrWhiteSpace(valueName))
            return true;
        return IsTruthyRunValue(hku.GetValue(valueName));
    }

    private bool TryReadSteamUserString(string subKey, out string? value)
    {
        value = null;
        string? sid = TryGetSteamUserSid();
        if (sid == null)
            return false;

        using RegistryKey users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Default);
        using (RegistryKey? full = users.OpenSubKey(sid + "\\" + subKey))
        {
            if (full != null)
            {
                value = full.GetValue(null)?.ToString();
                return value != null;
            }
        }

        int lastSlash = subKey.LastIndexOf('\\');
        if (lastSlash > 0)
        {
            string parent = subKey[..lastSlash];
            string name = subKey[(lastSlash + 1)..];
            using RegistryKey? k = users.OpenSubKey(sid + "\\" + parent);
            if (k != null)
            {
                value = k.GetValue(name)?.ToString();
                return value != null;
            }
        }

        return false;
    }

    private void EnsureSteamUserRegistryRunValue(string subKey, string valueName)
    {
        string? sid = TryGetSteamUserSid();
        if (sid == null)
        {
            // Fallback: write via reg.exe as steam-user so HKCU hive gets loaded
            if (!string.IsNullOrWhiteSpace(valueName))
                RunRegAsSteamUser($"add \"HKCU\\{subKey}\" /v \"{valueName}\" /t REG_DWORD /d 1 /f");
            else
                RunRegAsSteamUser($"add \"HKCU\\{subKey}\" /f");
            return;
        }

        using RegistryKey users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Default);
        using RegistryKey? sidRoot = users.OpenSubKey(sid);
        if (sidRoot == null)
        {
            if (!string.IsNullOrWhiteSpace(valueName))
                RunRegAsSteamUser($"add \"HKCU\\{subKey}\" /v \"{valueName}\" /t REG_DWORD /d 1 /f");
            else
                RunRegAsSteamUser($"add \"HKCU\\{subKey}\" /f");
            return;
        }
        using RegistryKey k = users.CreateSubKey(sid + "\\" + subKey, writable: true)!;
        if (!string.IsNullOrWhiteSpace(valueName))
            k.SetValue(valueName, 1, RegistryValueKind.DWord);
    }

    private void WriteSteamUserRegistryString(string subKey, string data)
    {
        string? sid = TryGetSteamUserSid();
        if (sid == null)
        {
            RunRegAsSteamUser($"add \"HKCU\\{subKey}\" /ve /d \"{data.Replace("\"", "\\\"")}\" /f");
            return;
        }

        using RegistryKey users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Default);
        int lastSlash = subKey.LastIndexOf('\\');
        using (RegistryKey? full = users.OpenSubKey(sid + "\\" + subKey, writable: true))
        {
            if (full != null)
            {
                full.SetValue(null, data, RegistryValueKind.String);
                return;
            }
        }

        if (lastSlash > 0)
        {
            string parent = subKey[..lastSlash];
            string name = subKey[(lastSlash + 1)..];
            using RegistryKey k = users.CreateSubKey(sid + "\\" + parent, writable: true)!;
            k.SetValue(name, data, RegistryValueKind.String);
            return;
        }

        using RegistryKey created = users.CreateSubKey(sid + "\\" + subKey, writable: true)!;
        created.SetValue(null, data, RegistryValueKind.String);
    }

    private void RunRegAsSteamUser(string regArgs)
    {
        string reg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "reg.exe");
        LaunchResult r = _elevatedLauncher.LaunchAsSteamUser(new ResolvedApp
        {
            Exe = reg,
            Args = regArgs,
            WorkingDir = Environment.GetFolderPath(Environment.SpecialFolder.System)
        });
        if (r.Ok && r.Pid != 0)
        {
            try
            {
                using var p = Process.GetProcessById((int)r.Pid);
                p.WaitForExit(60_000);
            }
            catch { /* ignore */ }
        }
    }

    private string? TryGetSteamUserSid()
    {
        try
        {
            SteamUserCredential? cred = _credentialService.ReadSteamUserCredential();
            if (cred == null)
                return null;
            string user = cred.UserName;
            if (user.Contains('\\'))
                user = user.Split('\\')[^1];
            var nt = new NTAccount(Environment.MachineName, user);
            var sid = (SecurityIdentifier)nt.Translate(typeof(SecurityIdentifier));
            return sid.Value;
        }
        catch (Exception ex)
        {
            _log.LogDebug(ex, "Could not resolve steam-user SID");
            return null;
        }
    }
}
