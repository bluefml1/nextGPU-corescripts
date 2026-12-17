using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace NextGPU.Service;

/// <summary>
/// Discovers Admin-predicted InstallScript steps under a game install directory.
/// Policy (game-agnostic):
/// 1. Parse InstallScript Process/Command as written (source of truth for args).
/// 2. Service executes common Admin redists (VC++/DX/.NET/MSI/UE/EAC/Vulkan/…).
/// 3. Other InstallScript Run Process steps (publisher launchers, Social Club, EA, …)
///    also run elevated in-session. Leaving them to nextGPU-steam hits UAC deny.
/// 4. Folder scan only fills gaps with the same common-redist allowlist.
/// 5. When appmanifest SharedDepots maps packages to Steamworks Shared (228980), also discover
///    CommonRedist installers there and attach Steam HasRunKey paths so Steam skips elevate.
/// Skips Firewall, uninstall, AsCurrentUser at parse time.
/// </summary>
internal static class GamePrereqDiscovery
{
    private const string SteamworksSharedDepotId = "228980";
    private const string CommonRedistRegRoot =
        @"HKEY_LOCAL_MACHINE\Software\Wow6432Node\Valve\Steam\Apps\CommonRedist";

    private static readonly string[] TrustedFolderNames =
    {
        "_CommonRedist", "CommonRedist", "redist", "Redistributables",
        "EasyAntiCheat", "EasyAntiCheat_EOS"
    };

    private static readonly Regex KvPair = new(
        "\"([^\"]+)\"\\s+\"([^\"]*)\"",
        RegexOptions.Compiled);

    /// <summary>
    /// Steam SharedDepots package id → installer under Steamworks Shared + registry completion key.
    /// Value names match common Steam installscript / live CommonRedist dumps.
    /// </summary>
    private static readonly Dictionary<string, SharedRedistPackage> SharedRedistByPackageId =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["228985"] = new(
                "dxsetup",
                new[] { @"_CommonRedist\DirectX\Jun2010\DXSETUP.exe" },
                "/silent",
                CommonRedistRegRoot + @"\DirectX\Jun2010"),
            ["228986"] = new(
                "vcredist 2010 x86",
                new[] { @"_CommonRedist\vcredist\2010\vcredist_x86.exe" },
                "/quiet /norestart",
                CommonRedistRegRoot + @"\vcredist\2010\x86"),
            ["228987"] = new(
                "vcredist 2010 x64",
                new[] { @"_CommonRedist\vcredist\2010\vcredist_x64.exe" },
                "/quiet /norestart",
                CommonRedistRegRoot + @"\vcredist\2010\x64"),
            ["228988"] = new(
                "x86 Update 4",
                new[]
                {
                    @"_CommonRedist\vcredist\2012\vcredist_x86.exe",
                    @"_CommonRedist\vcredist\2012\Update 4\vcredist_x86.exe"
                },
                "/quiet /norestart",
                CommonRedistRegRoot + @"\vcredist\2012"),
            ["228989"] = new(
                "x64 Update 4",
                new[]
                {
                    @"_CommonRedist\vcredist\2012\vcredist_x64.exe",
                    @"_CommonRedist\vcredist\2012\Update 4\vcredist_x64.exe"
                },
                "/quiet /norestart",
                CommonRedistRegRoot + @"\vcredist\2012"),
            ["228990"] = new(
                "vcredist 2013 x86",
                new[] { @"_CommonRedist\vcredist\2013\vcredist_x86.exe" },
                "/quiet /norestart",
                CommonRedistRegRoot + @"\vcredist\2013\x86"),
            ["228991"] = new(
                "vcredist 2013 x64",
                new[] { @"_CommonRedist\vcredist\2013\vcredist_x64.exe" },
                "/quiet /norestart",
                CommonRedistRegRoot + @"\vcredist\2013\x64"),
            ["229000"] = new(
                "vcredist 2015+ x86",
                new[]
                {
                    @"_CommonRedist\vcredist\2015 to 2022\vc_redist.x86.exe",
                    @"_CommonRedist\vcredist\2019 to 2022\vc_redist.x86.exe",
                    @"_CommonRedist\vcredist\2015\vc_redist.x86.exe",
                    @"_CommonRedist\vcredist\2015\vcredist_x86.exe"
                },
                "/quiet /norestart",
                CommonRedistRegRoot + @"\vcredist\2015 to 2022\x86"),
            ["229001"] = new(
                "dotnet40",
                new[]
                {
                    @"_CommonRedist\DotNet\dotNetFx40_Full_setup.exe",
                    @"_CommonRedist\DotNet\dotNetFx40_Client_setup.exe",
                    @"_CommonRedist\DotNet\ndp48-x86-x64-allos-enu.exe",
                    @"Microsoft .NET Framework 4.0.cmd",
                    @".NET Framework 4.0.cmd"
                },
                "/q /norestart",
                CommonRedistRegRoot + @"\DotNet\v4.0 Client"),
            ["229002"] = new(
                "vcredist 2015+ x64",
                new[]
                {
                    @"_CommonRedist\vcredist\2015 to 2022\vc_redist.x64.exe",
                    @"_CommonRedist\vcredist\2019 to 2022\vc_redist.x64.exe",
                    @"_CommonRedist\vcredist\2015\vc_redist.x64.exe",
                    @"_CommonRedist\vcredist\2015\vcredist_x64.exe"
                },
                "/quiet /norestart",
                CommonRedistRegRoot + @"\vcredist\2015 to 2022\x64"),
            ["229003"] = new(
                "vcredist 2015+ x86 alt",
                new[]
                {
                    @"_CommonRedist\vcredist\2015 to 2022\vc_redist.x86.exe",
                    @"_CommonRedist\vcredist\2019 to 2022\vc_redist.x86.exe"
                },
                "/quiet /norestart",
                CommonRedistRegRoot + @"\vcredist\2015 to 2022\x86"),
            ["229004"] = new(
                "vcredist 2015+ x64 alt",
                new[]
                {
                    @"_CommonRedist\vcredist\2015 to 2022\vc_redist.x64.exe",
                    @"_CommonRedist\vcredist\2019 to 2022\vc_redist.x64.exe"
                },
                "/quiet /norestart",
                CommonRedistRegRoot + @"\vcredist\2015 to 2022\x64"),
            ["229006"] = new(
                "oalinst",
                new[] { @"_CommonRedist\OpenAL\oalinst.exe", @"_CommonRedist\oalinst.exe" },
                "/s",
                CommonRedistRegRoot + @"\OpenAL"),
        };

    private readonly record struct SharedRedistPackage(
        string ValueName,
        string[] RelativePaths,
        string Arguments,
        string HasRunKey);

    /// <summary>
    /// Process paths named by one installscript. Used to suspend helper IFEO while
    /// Steam Client Service runs that script. Does not run any installer.
    /// </summary>
    internal static List<string> CollectInstallScriptProcessPaths(string scriptPath, string installRoot, ILogger log)
    {
        var paths = new List<string>();
        if (string.IsNullOrWhiteSpace(scriptPath) || !File.Exists(scriptPath))
            return paths;

        string root = installRoot;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            root = Path.GetDirectoryName(scriptPath) ?? "";

        var steps = new List<GamePrereqStep>();
        var remembered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? text = TryReadSharedText(scriptPath, log);
        if (text == null)
        {
            log.LogWarning("Failed to read installscript process paths from {Script}", scriptPath);
            return paths;
        }

        try
        {
            ParseInstallScript(text, root, steps, remembered, log);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Failed to parse installscript process paths from {Script}", scriptPath);
            return paths;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (GamePrereqStep step in steps)
        {
            if (step.Kind != GamePrereqKind.RunProcess || string.IsNullOrWhiteSpace(step.ProcessPath))
                continue;
            string processPath = step.ProcessPath;
            if (!Path.IsPathRooted(processPath) && !string.IsNullOrWhiteSpace(root))
            {
                try { processPath = Path.GetFullPath(Path.Combine(root, processPath)); }
                catch { processPath = Path.Combine(root, processPath); }
            }

            if (seen.Add(processPath))
                paths.Add(processPath);
        }

        foreach (string rememberedPath in remembered)
        {
            if (rememberedPath.IndexOf('\\') < 0 && rememberedPath.IndexOf('/') < 0)
                continue;
            string processPath = rememberedPath;
            if (!Path.IsPathRooted(processPath) && !string.IsNullOrWhiteSpace(root))
            {
                try { processPath = Path.GetFullPath(Path.Combine(root, processPath)); }
                catch { processPath = Path.Combine(root, processPath); }
            }

            if (seen.Add(processPath))
                paths.Add(processPath);
        }

        return paths;
    }

    /// <summary>
    /// Read a Steam VDF while Steam or Steam Client Service still has the file open.
    /// File.ReadAllText uses FileShare.Read and fails with a sharing violation in that window.
    /// </summary>
    internal static string? TryReadSharedText(string path, ILogger log, int attempts = 8, int delayMs = 200)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        Exception? last = null;
        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
                return reader.ReadToEnd();
            }
            catch (IOException ex)
            {
                last = ex;
            }
            catch (UnauthorizedAccessException ex)
            {
                last = ex;
            }

            if (attempt < attempts)
            {
                log.LogWarning(
                    last,
                    "Installscript locked, retry {Attempt}/{Attempts}: {Path}",
                    attempt, attempts, path);
                Thread.Sleep(delayMs);
            }
        }

        if (last != null)
            log.LogWarning(last, "Installscript still unreadable after {Attempts} attempts: {Path}", attempts, path);
        return null;
    }

    public static List<GamePrereqStep> Discover(string installDir, ILogger log, int appId = 0)
    {
        var steps = new List<GamePrereqStep>();
        if (string.IsNullOrWhiteSpace(installDir) || !Directory.Exists(installDir))
            return steps;

        string root = Path.GetFullPath(installDir.TrimEnd('\\', '/'));
        var installScriptProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        DiscoverUnderRoot(root, steps, installScriptProcesses, log);
        AddSharedDepotFallbacks(root, appId, steps, installScriptProcesses, log);
        return Deduplicate(steps);
    }

    private static void DiscoverUnderRoot(
        string root,
        List<GamePrereqStep> steps,
        HashSet<string> installScriptProcesses,
        ILogger log)
    {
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

        // Leaf names (and full paths) referenced by InstallScript — including AsCurrentUser skips.
        // Trusted-folder fallback must not re-add these with guessed /quiet args.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string script in scripts.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!seen.Add(script))
                continue;
            try
            {
                string? text = TryReadSharedText(script, log);
                if (text == null)
                {
                    log.LogWarning("Failed to parse {Script}", script);
                    continue;
                }

                ParseInstallScript(text, root, steps, installScriptProcesses, log);
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Failed to parse {Script}", script);
            }
        }

        AddTrustedFolderFallbacks(root, steps, installScriptProcesses, log);
        AttachInferredCommonRedistRunKeys(steps, log);
    }

    private static void ParseInstallScript(
        string text,
        string installRoot,
        List<GamePrereqStep> steps,
        HashSet<string> installScriptProcesses,
        ILogger log)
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

        string? runBody = ExtractNamedBlock(text, "Run Process");
        if (!string.IsNullOrEmpty(runBody))
            ParseRunProcessBlock(runBody, installRoot, steps, installScriptProcesses, log);

        string? copyBody = ExtractNamedBlock(text, "Copy Files");
        if (!string.IsNullOrEmpty(copyBody))
            ParseCopyFilesBlock(copyBody, installRoot, steps, log);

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

    private static void ParseRunProcessBlock(
        string body,
        string installRoot,
        List<GamePrereqStep> steps,
        HashSet<string> installScriptProcesses,
        ILogger log)
    {
        // Named sub-blocks: "Name" { ... } — brace-depth walk so nested Requirement_OS is kept.
        int idx = 0;
        while (idx < body.Length)
        {
            Match nameMatch = Regex.Match(body.Substring(idx), "\"([^\"]+)\"\\s*\\{");
            if (!nameMatch.Success)
                break;

            string name = nameMatch.Groups[1].Value.Trim();
            int innerStart = idx + nameMatch.Index + nameMatch.Length;
            if (!TryExtractBalancedBlock(body, innerStart, out string inner, out int afterBlock))
                break;
            idx = afterBlock;

            if (name.Equals("Run Process", StringComparison.OrdinalIgnoreCase))
                continue;

            var map = ReadKvMap(inner);

            map.TryGetValue("process 1", out string? process);
            if (string.IsNullOrWhiteSpace(process))
                map.TryGetValue("Process 1", out process);
            if (string.IsNullOrWhiteSpace(process))
                continue;

            string resolved = NormalizePath(ExpandInstallVars(process, installRoot));
            RememberInstallScriptProcess(installScriptProcesses, resolved);

            if (map.TryGetValue("AsCurrentUser", out string? asUser) &&
                (asUser == "1" || asUser.Equals("true", StringComparison.OrdinalIgnoreCase)))
            {
                log.LogInformation(
                    "InstallScript Run Process '{Name}' skipped (AsCurrentUser); will not invent trusted quiet args for {Exe}",
                    name,
                    Path.GetFileName(resolved));
                continue;
            }

            map.TryGetValue("command 1", out string? command);
            if (command == null)
                map.TryGetValue("Command 1", out command);
            command ??= "";

            map.TryGetValue("HasRunKey", out string? hasRunKey);
            if (hasRunKey == null)
                map.TryGetValue("hasrunkey", out hasRunKey);

            map.TryGetValue("HasRunStringKey", out string? hasRunStringKey);
            map.TryGetValue("HasRunStringValue", out string? hasRunStringValue);

            string args = ExpandInstallVars(command, installRoot);
            log.LogInformation(
                "InstallScript Run Process '{Name}': {Exe} {Args}",
                name,
                resolved,
                args);

            steps.Add(new GamePrereqStep
            {
                Kind = GamePrereqKind.RunProcess,
                Name = name,
                ProcessPath = resolved,
                Arguments = args,
                HasRunKey = hasRunKey,
                HasRunStringKey = hasRunStringKey,
                HasRunStringValue = hasRunStringValue
            });
        }
    }

    /// <summary>
    /// Reads a balanced {...} body starting at <paramref name="innerStart"/> (first char after opening brace).
    /// </summary>
    private static bool TryExtractBalancedBlock(string text, int innerStart, out string inner, out int indexAfterClosingBrace)
    {
        inner = "";
        indexAfterClosingBrace = innerStart;
        int depth = 1;
        bool inQuotes = false;
        for (int i = innerStart; i < text.Length; i++)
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
                {
                    inner = text.Substring(innerStart, i - innerStart);
                    indexAfterClosingBrace = i + 1;
                    return true;
                }
            }
        }
        return false;
    }

    private static void RememberInstallScriptProcess(HashSet<string> set, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        set.Add(path);
        string leaf = Path.GetFileName(path);
        if (!string.IsNullOrWhiteSpace(leaf))
            set.Add(leaf);
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return path;
        try
        {
            // VDF often stores "%INSTALLDIR%\\Redistributables\\foo.exe" → collapse before compare.
            return Path.GetFullPath(path);
        }
        catch
        {
            return path.Replace('/', '\\');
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

    private static void AddTrustedFolderFallbacks(
        string installRoot,
        List<GamePrereqStep> steps,
        HashSet<string> installScriptProcesses,
        ILogger log)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (GamePrereqStep s in steps.Where(s => s.Kind == GamePrereqKind.RunProcess))
        {
            string full = NormalizePath(s.ProcessPath);
            existing.Add(full);
            string leaf = Path.GetFileName(full);
            if (!string.IsNullOrWhiteSpace(leaf))
                existing.Add(leaf);
        }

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

                foreach (string exeRaw in exes)
                {
                    string exe = NormalizePath(exeRaw);
                    string leaf = Path.GetFileName(exe);

                    // InstallScript already named this binary (even AsCurrentUser skip) → do not re-add.
                    if (installScriptProcesses.Contains(exe) || installScriptProcesses.Contains(leaf))
                    {
                        log.LogDebug("Skip trusted fallback for InstallScript-referenced {Exe}", leaf);
                        continue;
                    }

                    if (!IsCommonAdminRedist(exe))
                    {
                        log.LogDebug(
                            "Skip trusted fallback for {Exe} (not a common Admin redist; leave to Steam)",
                            leaf);
                        continue;
                    }

                    if (!existing.Add(exe))
                        continue;
                    if (!string.IsNullOrWhiteSpace(leaf))
                        existing.Add(leaf);

                    string args = GuessUniversalRedistArgs(exe);
                    TryInferCommonRedistRunKey(exe, out string? hasRunKey, out string? valueName);
                    log.LogInformation("Trusted redist fallback: {Exe} {Args}", exe, args);
                    steps.Add(new GamePrereqStep
                    {
                        Kind = GamePrereqKind.RunProcess,
                        Name = !string.IsNullOrWhiteSpace(valueName) ? valueName! : "trusted:" + leaf,
                        ProcessPath = exe,
                        Arguments = args,
                        HasRunKey = hasRunKey
                    });
                }
            }
        }
    }

    /// <summary>
    /// PUBG-style titles declare CommonRedist via appmanifest SharedDepots (→ 228980) with no
    /// installscript under the game folder. Discover Steamworks Shared installers and HasRunKeys.
    /// </summary>
    private static void AddSharedDepotFallbacks(
        string gameInstallRoot,
        int appId,
        List<GamePrereqStep> steps,
        HashSet<string> installScriptProcesses,
        ILogger log)
    {
        if (!TryFindSteamAppsDir(gameInstallRoot, out string? steamApps) || steamApps == null)
        {
            log.LogDebug("SharedDepots: no steamapps parent for {Dir}", gameInstallRoot);
            return;
        }

        HashSet<string> packageIds = ReadSharedDepotPackageIds(steamApps, appId, gameInstallRoot, log);
        if (packageIds.Count == 0)
        {
            log.LogDebug("SharedDepots: none for appId={AppId} under {SteamApps}", appId, steamApps);
            return;
        }

        bool needsSteamworksShared = packageIds.Any(id =>
            SharedRedistByPackageId.ContainsKey(id) ||
            string.Equals(id, SteamworksSharedDepotId, StringComparison.OrdinalIgnoreCase));

        // Right-hand SharedDepots values are the content depot (almost always 228980).
        if (!needsSteamworksShared)
        {
            // Still honor any package we do not map yet if the manifest targets 228980 via value side.
            string? manifestText = TryReadAppManifestText(steamApps, appId, gameInstallRoot);
            if (manifestText == null ||
                !manifestText.Contains("\"" + SteamworksSharedDepotId + "\"", StringComparison.Ordinal))
            {
                log.LogInformation(
                    "SharedDepots: {Count} package(s) but none mapped to Steamworks Shared — skip",
                    packageIds.Count);
                return;
            }
        }

        if (!TryFindSteamworksShared(steamApps, out string? sharedRoot) || sharedRoot == null)
        {
            log.LogWarning(
                "SharedDepots: Steamworks Shared (228980) not found near {SteamApps} — cannot install CommonRedist",
                steamApps);
            return;
        }

        log.LogInformation(
            "SharedDepots: {Count} package(s) → discovering under {Shared}",
            packageIds.Count,
            sharedRoot);

        // Prefer Valve installscript under Steamworks Shared when present.
        DiscoverUnderRoot(sharedRoot, steps, installScriptProcesses, log);

        // Explicit package → installer map (covers hosts with no shared installscript.vdf).
        foreach (string packageId in packageIds)
        {
            if (!SharedRedistByPackageId.TryGetValue(packageId, out SharedRedistPackage pkg))
                continue;

            string? exe = ResolveFirstExisting(sharedRoot, pkg.RelativePaths);
            if (exe == null)
            {
                log.LogWarning(
                    "SharedDepots package {PackageId} ({Name}): installer not found under {Shared}",
                    packageId,
                    pkg.ValueName,
                    sharedRoot);
                continue;
            }

            exe = NormalizePath(exe);
            RememberInstallScriptProcess(installScriptProcesses, exe);

            // Package map is authoritative for Name + HasRunKey (Steam registry value names).
            for (int i = steps.Count - 1; i >= 0; i--)
            {
                if (steps[i].Kind == GamePrereqKind.RunProcess &&
                    string.Equals(NormalizePath(steps[i].ProcessPath), exe, StringComparison.OrdinalIgnoreCase))
                {
                    steps.RemoveAt(i);
                }
            }

            log.LogInformation(
                "SharedDepots package {PackageId}: {Name} => {Exe} {Args} HasRunKey={Key}",
                packageId,
                pkg.ValueName,
                exe,
                pkg.Arguments,
                pkg.HasRunKey);

            steps.Add(new GamePrereqStep
            {
                Kind = GamePrereqKind.RunProcess,
                Name = pkg.ValueName,
                ProcessPath = exe,
                Arguments = pkg.Arguments,
                HasRunKey = pkg.HasRunKey
            });
        }
    }

    private static HashSet<string> ReadSharedDepotPackageIds(
        string steamApps,
        int appId,
        string gameInstallRoot,
        ILogger log)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? text = TryReadAppManifestText(steamApps, appId, gameInstallRoot);
        if (string.IsNullOrEmpty(text))
            return ids;

        string? block = ExtractNamedBlock(text, "SharedDepots");
        if (string.IsNullOrEmpty(block))
            return ids;

        foreach (Match m in KvPair.Matches(block))
        {
            string left = m.Groups[1].Value.Trim();
            string right = m.Groups[2].Value.Trim();
            if (string.IsNullOrEmpty(left))
                continue;
            // Left = package/depot id game depends on; right = content depot (228980).
            ids.Add(left);
            if (!string.IsNullOrEmpty(right))
                ids.Add(right);
        }

        log.LogInformation("SharedDepots parsed: {Ids}", string.Join(", ", ids.OrderBy(x => x)));
        return ids;
    }

    private static string? TryReadAppManifestText(string steamApps, int appId, string gameInstallRoot)
    {
        if (appId > 0)
        {
            string direct = Path.Combine(steamApps, $"appmanifest_{appId}.acf");
            if (File.Exists(direct))
            {
                try { return File.ReadAllText(direct); }
                catch { /* fall through */ }
            }
        }

        // Match installdir folder name to an appmanifest when AppId was not passed.
        string gameLeaf = Path.GetFileName(gameInstallRoot.TrimEnd('\\', '/'));
        if (string.IsNullOrWhiteSpace(gameLeaf))
            return null;

        try
        {
            foreach (string acf in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf"))
            {
                string text = File.ReadAllText(acf);
                Match dir = Regex.Match(text, "\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
                if (dir.Success &&
                    string.Equals(dir.Groups[1].Value, gameLeaf, StringComparison.OrdinalIgnoreCase))
                    return text;
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    private static bool TryFindSteamAppsDir(string gameInstallRoot, out string? steamApps)
    {
        steamApps = null;
        try
        {
            string full = Path.GetFullPath(gameInstallRoot).TrimEnd('\\');
            // ...\steamapps\common\<game>
            const string marker = "\\steamapps\\common\\";
            int idx = full.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return false;
            steamApps = full[..(idx + "\\steamapps".Length)];
            return Directory.Exists(steamApps);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryFindSteamworksShared(string steamApps, out string? sharedRoot)
    {
        sharedRoot = null;
        string candidate = Path.Combine(steamApps, "common", "Steamworks Shared");
        if (Directory.Exists(candidate))
        {
            sharedRoot = Path.GetFullPath(candidate);
            return true;
        }

        // Other libraries from libraryfolders.vdf (same steamapps or Steam install).
        foreach (string libSteamApps in EnumerateLibrarySteamApps(steamApps))
        {
            candidate = Path.Combine(libSteamApps, "common", "Steamworks Shared");
            if (Directory.Exists(candidate))
            {
                sharedRoot = Path.GetFullPath(candidate);
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> EnumerateLibrarySteamApps(string primarySteamApps)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { primarySteamApps };
        string[] vdfCandidates =
        {
            Path.Combine(primarySteamApps, "libraryfolders.vdf"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Steam", "steamapps", "libraryfolders.vdf")
        };

        foreach (string vdf in vdfCandidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(vdf))
                continue;
            string text;
            try { text = File.ReadAllText(vdf); }
            catch { continue; }

            foreach (Match m in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase))
            {
                string libRoot = UnescapeVdf(m.Groups[1].Value).Replace('/', '\\').TrimEnd('\\');
                string libApps = Path.Combine(libRoot, "steamapps");
                if (Directory.Exists(libApps) && seen.Add(libApps))
                    yield return libApps;
            }
        }
    }

    private static string? ResolveFirstExisting(string root, string[] relativePaths)
    {
        foreach (string rel in relativePaths)
        {
            string full = Path.Combine(root, rel);
            if (File.Exists(full))
                return full;
        }

        // Case-insensitive walk for .cmd wrappers named with spaces (Visual C++ / .NET).
        try
        {
            foreach (string rel in relativePaths)
            {
                string leaf = Path.GetFileName(rel);
                if (string.IsNullOrEmpty(leaf))
                    continue;
                foreach (string found in Directory.EnumerateFiles(root, leaf, SearchOption.AllDirectories))
                    return found;
            }
        }
        catch
        {
            // ignore
        }

        return null;
    }

    private static void AttachInferredCommonRedistRunKeys(List<GamePrereqStep> steps, ILogger log)
    {
        for (int i = 0; i < steps.Count; i++)
        {
            GamePrereqStep s = steps[i];
            if (s.Kind != GamePrereqKind.RunProcess || !string.IsNullOrWhiteSpace(s.HasRunKey))
                continue;
            if (!TryInferCommonRedistRunKey(s.ProcessPath, out string? hasRunKey, out string? valueName))
                continue;

            log.LogInformation(
                "Inferred CommonRedist HasRunKey for {Exe}: {Key} value={Value}",
                Path.GetFileName(s.ProcessPath),
                hasRunKey,
                valueName);

            steps[i] = new GamePrereqStep
            {
                Kind = s.Kind,
                Name = !string.IsNullOrWhiteSpace(valueName) ? valueName! : s.Name,
                ProcessPath = s.ProcessPath,
                Arguments = s.Arguments,
                HasRunKey = hasRunKey,
                HasRunStringKey = s.HasRunStringKey,
                HasRunStringValue = s.HasRunStringValue,
                CopyPairs = s.CopyPairs,
                RegistryEntries = s.RegistryEntries
            };
        }
    }

    private static bool TryInferCommonRedistRunKey(string processPath, out string? hasRunKey, out string? valueName)
    {
        hasRunKey = null;
        valueName = null;
        if (string.IsNullOrWhiteSpace(processPath))
            return false;

        string norm = processPath.Replace('/', '\\');
        string leaf = Path.GetFileName(norm);
        string lower = norm.ToLowerInvariant();

        if (lower.Contains("\\directx\\jun2010\\") || leaf.Equals("dxsetup.exe", StringComparison.OrdinalIgnoreCase))
        {
            hasRunKey = CommonRedistRegRoot + @"\DirectX\Jun2010";
            valueName = "dxsetup";
            return true;
        }

        if (leaf.Contains("vcredist", StringComparison.OrdinalIgnoreCase) ||
            leaf.Contains("vc_redist", StringComparison.OrdinalIgnoreCase))
        {
            bool x64 = leaf.Contains("x64", StringComparison.OrdinalIgnoreCase) ||
                       leaf.Contains("x86_64", StringComparison.OrdinalIgnoreCase);
            bool x86 = !x64 && (leaf.Contains("x86", StringComparison.OrdinalIgnoreCase) ||
                                lower.Contains("\\x86"));

            if (lower.Contains("\\vcredist\\2010\\") || lower.Contains("\\2010\\"))
            {
                hasRunKey = CommonRedistRegRoot + @"\vcredist\2010\" + (x64 ? "x64" : "x86");
                valueName = x64 ? "vcredist 2010 x64" : "vcredist 2010 x86";
                return true;
            }

            if (lower.Contains("\\vcredist\\2012\\") || lower.Contains("\\2012\\"))
            {
                hasRunKey = CommonRedistRegRoot + @"\vcredist\2012";
                valueName = x64 ? "x64 Update 4" : "x86 Update 4";
                return true;
            }

            if (lower.Contains("\\vcredist\\2013\\") || lower.Contains("\\2013\\"))
            {
                hasRunKey = CommonRedistRegRoot + @"\vcredist\2013\" + (x64 ? "x64" : "x86");
                valueName = x64 ? "vcredist 2013 x64" : "vcredist 2013 x86";
                return true;
            }

            if (lower.Contains("2015") || lower.Contains("2017") || lower.Contains("2019") ||
                lower.Contains("2022") || leaf.Contains("vc_redist", StringComparison.OrdinalIgnoreCase))
            {
                string arch = x86 && !x64 ? "x86" : "x64";
                hasRunKey = CommonRedistRegRoot + @"\vcredist\2015 to 2022\" + arch;
                valueName = Path.GetFileNameWithoutExtension(leaf);
                return true;
            }
        }

        if (leaf.Contains("dotnet", StringComparison.OrdinalIgnoreCase) ||
            leaf.Contains("dotnetfx", StringComparison.OrdinalIgnoreCase) ||
            (leaf.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) && leaf.Contains(".net", StringComparison.OrdinalIgnoreCase)))
        {
            hasRunKey = CommonRedistRegRoot + @"\DotNet\v4.0 Client";
            valueName = "dotnet40";
            return true;
        }

        if (leaf.Contains("oalinst", StringComparison.OrdinalIgnoreCase))
        {
            hasRunKey = CommonRedistRegRoot + @"\OpenAL";
            valueName = "oalinst";
            return true;
        }

        return false;
    }

    /// <summary>
    /// True when this process is a cross-title Admin redistributable the service should run.
    /// Publisher launchers and store clients return false — Steam runs those on nextGPU-steam.
    /// </summary>
    internal static bool IsCommonAdminRedist(string processPath)
    {
        if (string.IsNullOrWhiteSpace(processPath))
            return false;

        string leaf = Path.GetFileName(processPath).ToLowerInvariant();
        string full = processPath.Replace('/', '\\').ToLowerInvariant();

        // Publisher / store clients — never Admin LocalSystem; leave to Steam.
        if (leaf.Contains("rockstar") || leaf.Contains("social-club") || leaf.Contains("socialclub"))
            return false;
        if (leaf.Contains("eaapp") || leaf.Contains("ea app") || leaf.Contains("origin"))
            return false;
        if (leaf.Contains("ubisoft") || leaf.Contains("uplay") || leaf.Contains("epicgames") || leaf.Contains("epic games"))
            return false;
        if (leaf.Contains("wargaming") || leaf.Contains("battlenet") || leaf.Contains("battle.net") || leaf.Contains("blizzard"))
            return false;
        if (leaf.Contains("launcher") && !leaf.Contains("anticheat") && !leaf.Contains("eac"))
            return false;

        if (leaf.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) ||
            leaf.Equals("regsvr32.exe", StringComparison.OrdinalIgnoreCase))
            return true;
        if (leaf.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
            return true;

        if (leaf.Contains("vcredist") || leaf.Contains("vc_redist") || full.Contains("\\vcredist\\"))
            return true;
        if (leaf.Contains("dxsetup") || leaf.StartsWith("dxwebsetup", StringComparison.Ordinal) || leaf.Contains("directx"))
            return true;
        if (leaf.Contains("dotnet") || leaf.Contains("dotnetfx") || full.Contains("\\dotnet\\"))
            return true;
        if (leaf.Contains("eac") || leaf.Contains("anticheat") || leaf.Contains("easyanticheat") || leaf.Contains("denuvo"))
            return true;
        if (leaf.Contains("ueprereq") || leaf.Contains("ue4prereq") || leaf.Contains("ue5prereq"))
            return true;
        if (leaf.Contains("vulkanrt") || leaf.Contains("vulkan-runtime") || leaf.Contains("vulkan_runtime"))
            return true;
        if (leaf.Contains("oalinst") || leaf.Contains("openal"))
            return true;
        if (leaf.Contains("gameinput"))
            return true;

        // Steamworks Shared wrappers: "Microsoft Visual C++ 2022 x64.cmd", ".NET Framework …cmd"
        if (leaf.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
            leaf.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
        {
            if (leaf.Contains("visual c++") || leaf.Contains("vcredist") || leaf.Contains("vc_redist"))
                return true;
            if (leaf.Contains(".net") || leaf.Contains("dotnet") || leaf.Equals("noop.cmd", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Uninstall / browser / non-prereq helpers — never run from ensure-game-prereqs.
    /// </summary>
    internal static bool IsLeaveToSteamOrSkipRunProcess(GamePrereqStep step)
    {
        if (step.Kind != GamePrereqKind.RunProcess)
            return false;

        string leaf = Path.GetFileName(step.ProcessPath).ToLowerInvariant();
        string args = (step.Arguments ?? "").ToLowerInvariant();
        string name = (step.Name ?? "").ToLowerInvariant();

        if (leaf.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
            return true;
        if (name.Contains("uninstall") || args.Contains("uninstall"))
            return true;

        // InstallScript Run Process is Steam's own Admin/prereq list. Do not leave
        // publisher installers to nextGPU-steam; UAC deny blocks them.
        return false;
    }

    private static string GuessUniversalRedistArgs(string path)
    {
        string leaf = Path.GetFileName(path).ToLowerInvariant();
        if (leaf.Contains("dxsetup") || leaf.StartsWith("dxwebsetup"))
            return "/silent";
        if (leaf.Contains("vcredist") || leaf.Contains("vc_redist") || leaf.EndsWith(".msi"))
            return "/quiet /norestart";
        if (leaf.Contains("dotnet"))
            return "/q /norestart";
        if (leaf.Contains("oalinst") || leaf.Contains("openal"))
            return "/s";
        // EAC / unknown universal: no invented flags — installer decides.
        return "";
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
            // Prefer first occurrence (InstallScript is parsed before trusted fallbacks).
            // Key by normalized exe path only for RunProcess so script args win over guessed /quiet.
            string key = s.Kind switch
            {
                GamePrereqKind.CopyFiles => "copy:" + s.Name,
                GamePrereqKind.Registry => "registry:" + s.Name,
                _ => "run:" + NormalizePath(s.ProcessPath)
            };
            if (seen.Add(key))
                result.Add(s);
        }
        return result;
    }
}
