using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace NextGPU.Service;

/// <summary>
/// Discovers Admin-predicted InstallScript steps under a game install directory.
/// Skips Firewall, uninstall, AsCurrentUser; leaves non-Admin Registry/Copy to Steam.
/// </summary>
internal static class GamePrereqDiscovery
{
    private static readonly string[] TrustedFolderNames =
    {
        "_CommonRedist", "CommonRedist", "redist", "Redistributables",
        "EasyAntiCheat", "EasyAntiCheat_EOS"
    };

    private static readonly Regex KvPair = new(
        "\"([^\"]+)\"\\s+\"([^\"]*)\"",
        RegexOptions.Compiled);

    private static readonly string[] AdminNameHints =
    {
        "setup", "install", "redist", "vcredist", "vc_redist", "dxsetup", "directx",
        "dotnet", "eac", "anticheat", "prereq", "redistributable", "sdk", "runtime"
    };

    public static List<GamePrereqStep> Discover(string installDir, ILogger log)
    {
        var steps = new List<GamePrereqStep>();
        if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
            return steps;

        string root = Path.GetFullPath(installDir.TrimEnd('\\', '/'));
        var scripts = new List<string>();
        try
        {
            scripts.AddRange(Directory.EnumerateFiles(root, "installscript*.vdf", SearchOption.AllDirectories));
            scripts.AddRange(Directory.EnumerateFiles(root, "InstallScript*.vdf", SearchOption.AllDirectories));
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Enumerate installscript under {Dir} failed", root);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string script in scripts.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!seen.Add(script))
                continue;
            try
            {
                string text = File.ReadAllText(script);
                ParseInstallScript(text, root, steps, log);
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Failed to parse {Script}", script);
            }
        }

        AddTrustedFolderFallbacks(root, steps);
        return Deduplicate(steps);
    }

    private static void ParseInstallScript(string text, string installRoot, List<GamePrereqStep> steps, ILogger log)
    {
        // Drop uninstall blocks so we never pick their processes.
        text = Regex.Replace(
            text,
            "\"Run Process On Uninstall\"\\s*\\{[^{}]*(?:\\{[^{}]*\\}[^{}]*)*\\}",
            "",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        text = Regex.Replace(
            text,
            "\"Delete Files On Uninstall\"\\s*\\{[^{}]*(?:\\{[^{}]*\\}[^{}]*)*\\}",
            "",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        text = Regex.Replace(
            text,
            "\"Firewall\"\\s*\\{[^{}]*(?:\\{[^{}]*\\}[^{}]*)*\\}",
            "",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        Match runBlock = Regex.Match(
            text,
            "\"Run Process\"\\s*\\{(.*)\\}\\s*(?:\"Copy Files\"|\"Registry\"|\"registry\"|\"Firewall\"|\"Run Process On Uninstall\"|\"kvsignatures\"|$)",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!runBlock.Success)
        {
            // Fallback: grab from "Run Process" to next top-ish section
            runBlock = Regex.Match(
                text,
                "\"Run Process\"\\s*\\{(.*)$",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
        }

        if (runBlock.Success)
            ParseRunProcessBlock(runBlock.Groups[1].Value, installRoot, steps);

        Match copyBlock = Regex.Match(
            text,
            "\"Copy Files\"\\s*\\{(.*?)\\}\\s*(?:\"Delete Files On Uninstall\"|\"Run Process\"|\"Registry\"|\"kvsignatures\"|$)",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (copyBlock.Success)
            ParseCopyFilesBlock(copyBlock.Groups[1].Value, installRoot, steps, log);

        string? regBody = ExtractNamedBlock(text, "Registry");
        if (!string.IsNullOrEmpty(regBody))
            ParseRegistryBlock(regBody, installRoot, steps, log);
    }

    private static string? ExtractNamedBlock(string text, string blockName)
    {
        Match m = Regex.Match(text, "\"" + Regex.Escape(blockName) + "\"\\s*\\{", RegexOptions.IgnoreCase);
        if (!m.Success)
            return null;
        int start = m.Index + m.Length;
        int depth = 1;
        bool inQuotes = false;
        for (int i = start; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\' && inQuotes && i + 1 < text.Length) { i++; continue; }
            if (c == '"') { inQuotes = !inQuotes; continue; }
            if (inQuotes) continue;
            if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                    return text.Substring(start, i - start);
            }
        }
        return null;
    }

    private static void ParseRegistryBlock(string body, string installRoot, List<GamePrereqStep> steps, ILogger log)
    {
        var entries = new List<(string KeyPath, string ValueName, string ValueData, bool IsDword)>();
        int idx = 0;
        while (idx < body.Length)
        {
            Match keyMatch = Regex.Match(body.Substring(idx), "\"([^\"]+)\"\\s*\\{");
            if (!keyMatch.Success)
                break;

            string rawKey = UnescapeVdf(keyMatch.Groups[1].Value);
            int innerStart = idx + keyMatch.Index + keyMatch.Length;
            int depth = 1;
            bool inQuotes = false;
            int innerEnd = innerStart;
            for (int i = innerStart; i < body.Length; i++)
            {
                char c = body[i];
                if (c == '\\' && inQuotes && i + 1 < body.Length) { i++; continue; }
                if (c == '"') { inQuotes = !inQuotes; continue; }
                if (inQuotes) continue;
                if (c == '{') depth++;
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0) { innerEnd = i; break; }
                }
            }

            if (depth != 0)
                break;

            string keyBody = body.Substring(innerStart, innerEnd - innerStart);
            idx = innerEnd + 1;

            bool addedAny = false;
            foreach (var (typeName, isDword) in new[] { ("string", false), ("dword", true) })
            {
                string? valBlock = ExtractNamedBlock(keyBody, typeName);
                if (string.IsNullOrEmpty(valBlock))
                    continue;
                foreach (Match kv in Regex.Matches(valBlock, "\"((?:[^\"\\\\]|\\\\.)*)\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\""))
                {
                    string vName = UnescapeVdf(kv.Groups[1].Value);
                    string vData = ExpandInstallVars(UnescapeVdf(kv.Groups[2].Value), installRoot);
                    entries.Add((rawKey, vName, vData, isDword));
                    addedAny = true;
                }
            }

            if (!addedAny)
                entries.Add((rawKey, "", "", false));
        }

        if (entries.Count > 0)
        {
            log.LogInformation("Registry block: {Count} entry/entries discovered", entries.Count);
            steps.Add(new GamePrereqStep
            {
                Kind = GamePrereqKind.Registry,
                Name = "Registry",
                RegistryEntries = entries
            });
        }
    }

    private static string UnescapeVdf(string s) => s.Replace("\\\\", "\\").Replace("\\\"", "\"");

    private static void ParseRunProcessBlock(string body, string installRoot, List<GamePrereqStep> steps)
    {
        // Named sub-blocks: "Name" { ... }
        foreach (Match block in Regex.Matches(
                     body,
                     "\"([^\"]+)\"\\s*\\{([^{}]*)\\}",
                     RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            string name = block.Groups[1].Value.Trim();
            if (name.Equals("Run Process", StringComparison.OrdinalIgnoreCase))
                continue;

            string inner = block.Groups[2].Value;
            var map = ReadKvMap(inner);

            if (map.TryGetValue("AsCurrentUser", out string? asUser) &&
                (asUser == "1" || asUser.Equals("true", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            map.TryGetValue("process 1", out string? process);
            if (string.IsNullOrWhiteSpace(process))
                map.TryGetValue("Process 1", out process);
            if (string.IsNullOrWhiteSpace(process))
                continue;

            map.TryGetValue("command 1", out string? command);
            if (command == null)
                map.TryGetValue("Command 1", out command);
            command ??= "";

            map.TryGetValue("HasRunKey", out string? hasRunKey);
            if (hasRunKey == null)
                map.TryGetValue("hasrunkey", out hasRunKey);

            map.TryGetValue("HasRunStringKey", out string? hasRunStringKey);
            map.TryGetValue("HasRunStringValue", out string? hasRunStringValue);

            string resolved = ExpandInstallVars(process, installRoot);

            steps.Add(new GamePrereqStep
            {
                Kind = GamePrereqKind.RunProcess,
                Name = name,
                ProcessPath = resolved,
                Arguments = ExpandInstallVars(command, installRoot),
                HasRunKey = hasRunKey,
                HasRunStringKey = hasRunStringKey,
                HasRunStringValue = hasRunStringValue
            });
        }
    }

    private static void ParseCopyFilesBlock(string body, string installRoot, List<GamePrereqStep> steps, ILogger log)
    {
        foreach (Match block in Regex.Matches(
                     body,
                     "\"([^\"]+)\"\\s*\\{([^{}]*)\\}",
                     RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            string name = block.Groups[1].Value.Trim();
            var map = ReadKvMap(block.Groups[2].Value);
            var pairs = new List<(string Src, string Dst)>();

            for (int i = 1; i <= 64; i++)
            {
                string srcKey = $"SrcFile{i}";
                string dstKey = $"DstFile{i}";
                if (!map.TryGetValue(srcKey, out string? src) &&
                    !map.TryGetValue(srcKey.ToLowerInvariant(), out src))
                    break;
                if (!map.TryGetValue(dstKey, out string? dst) &&
                    !map.TryGetValue(dstKey.ToLowerInvariant(), out dst))
                    break;

                src = ExpandInstallVars(src, installRoot);
                dst = ExpandInstallVars(dst, installRoot);
                if (IsProtectedDestination(dst))
                    pairs.Add((src, dst));
            }

            if (pairs.Count == 0)
                continue;

            log.LogInformation("Copy Files '{Name}': {Count} protected destination(s)", name, pairs.Count);
            steps.Add(new GamePrereqStep
            {
                Kind = GamePrereqKind.CopyFiles,
                Name = name,
                CopyPairs = pairs
            });
        }
    }

    private static void AddTrustedFolderFallbacks(string installRoot, List<GamePrereqStep> steps)
    {
        var existing = new HashSet<string>(
            steps.Where(s => s.Kind == GamePrereqKind.RunProcess).Select(s => s.ProcessPath),
            StringComparer.OrdinalIgnoreCase);

        foreach (string folderName in TrustedFolderNames)
        {
            string[] matches;
            try
            {
                matches = Directory.GetDirectories(installRoot, folderName, SearchOption.AllDirectories);
            }
            catch
            {
                continue;
            }

            foreach (string dir in matches)
            {
                string[] exes;
                try
                {
                    exes = Directory.GetFiles(dir, "*.*", SearchOption.AllDirectories)
                        .Where(p =>
                        {
                            string ext = Path.GetExtension(p);
                            return ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                                   || ext.Equals(".msi", StringComparison.OrdinalIgnoreCase)
                                   || ext.Equals(".bat", StringComparison.OrdinalIgnoreCase)
                                   || ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase);
                        })
                        .Take(32)
                        .ToArray();
                }
                catch
                {
                    continue;
                }

                foreach (string exe in exes)
                {
                    if (!IsAdminPredictedRun(Path.GetFileName(exe), exe, ""))
                        continue;
                    if (!existing.Add(exe))
                        continue;
                    steps.Add(new GamePrereqStep
                    {
                        Kind = GamePrereqKind.RunProcess,
                        Name = "trusted:" + Path.GetFileName(exe),
                        ProcessPath = exe,
                        Arguments = GuessQuietArgs(exe)
                    });
                }
            }
        }
    }

    private static string GuessQuietArgs(string path)
    {
        string leaf = Path.GetFileName(path).ToLowerInvariant();
        if (leaf.Contains("dxsetup"))
            return "/silent";
        if (leaf.Contains("vcredist") || leaf.Contains("vc_redist") || leaf.EndsWith(".msi"))
            return "/quiet /norestart";
        if (leaf.Contains("eac") || leaf.Contains("anticheat"))
            return "";
        return "/quiet";
    }

    private static bool IsAdminPredictedRun(string name, string path, string args)
    {
        string blob = (name + " " + path + " " + args).ToLowerInvariant();
        if (AdminNameHints.Any(h => blob.Contains(h)))
            return true;
        string ext = Path.GetExtension(path);
        if (ext.Equals(".msi", StringComparison.OrdinalIgnoreCase))
            return true;
        if (ext.Equals(".bat", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase))
            return true;
        // Quiet installer flags without AsCurrentUser are typically Admin redists.
        if (Regex.IsMatch(args, @"(?i)(^|\s)(/quiet|/q\b|/silent|/s\b|/verysilent)"))
            return true;
        return false;
    }

    private static bool IsProtectedDestination(string dst)
    {
        string d = dst.Trim();
        string progData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        return StartsWithPath(d, progData)
               || StartsWithPath(d, pf)
               || StartsWithPath(d, pf86)
               || StartsWithPath(d, win)
               || d.StartsWith("%PROGRAMDATA%", StringComparison.OrdinalIgnoreCase)
               || d.StartsWith("%PROGRAMFILES%", StringComparison.OrdinalIgnoreCase)
               || d.StartsWith("%WINDIR%", StringComparison.OrdinalIgnoreCase)
               || d.StartsWith("%SYSTEMROOT%", StringComparison.OrdinalIgnoreCase);
    }

    private static bool StartsWithPath(string path, string root)
    {
        if (string.IsNullOrEmpty(root))
            return false;
        string full;
        try { full = Path.GetFullPath(path); }
        catch { return false; }
        string rootFull = Path.GetFullPath(root).TrimEnd('\\') + "\\";
        return full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)
               || string.Equals(full.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPathTrusted(string path, string installRoot)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string root = Path.GetFullPath(installRoot).TrimEnd('\\') + "\\";
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return true;

            // Steamworks Shared CommonRedist under Steam\steamapps\common
            if (full.Contains("\\steamapps\\common\\steamworks shared\\", StringComparison.OrdinalIgnoreCase))
                return true;
            if (full.Contains("\\Steamworks Shared\\", StringComparison.OrdinalIgnoreCase))
                return true;

            // Standard Windows registration/installer tools invoked by Steam installscript.vdf
            // (e.g. %WinDir%\System32\regsvr32.exe /s %InstallDir%\ThumbGbx.dll).
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\');
            if (full.StartsWith(winDir + "\\System32\\", StringComparison.OrdinalIgnoreCase) ||
                full.StartsWith(winDir + "\\SysWOW64\\", StringComparison.OrdinalIgnoreCase))
            {
                string leaf = Path.GetFileName(full);
                if (leaf.Equals("regsvr32.exe", StringComparison.OrdinalIgnoreCase) ||
                    leaf.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch
        {
            return false;
        }
        return false;
    }

    private static string ExpandInstallVars(string value, string installRoot)
    {
        string v = value
            .Replace("%INSTALLDIR%", installRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            .Replace("%PROGRAMDATA%", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), StringComparison.OrdinalIgnoreCase)
            .Replace("%PROGRAMFILES%", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase)
            .Replace("%PROGRAMFILES(X86)%", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), StringComparison.OrdinalIgnoreCase)
            .Replace("%WINDIR%", Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)
            .Replace("%SYSTEMROOT%", Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase);
        return v;
    }

    private static Dictionary<string, string> ReadKvMap(string inner)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in KvPair.Matches(inner))
            map[m.Groups[1].Value] = m.Groups[2].Value;
        return map;
    }

    private static List<GamePrereqStep> Deduplicate(List<GamePrereqStep> steps)
    {
        var result = new List<GamePrereqStep>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (GamePrereqStep s in steps)
        {
            string key = s.Kind == GamePrereqKind.CopyFiles
                ? "copy:" + s.Name
                : "run:" + s.ProcessPath + "|" + s.Arguments;
            if (seen.Add(key))
                result.Add(s);
        }
        return result;
    }
}
