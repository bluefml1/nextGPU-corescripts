using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace NextGPU.Service;

/// <summary>
/// Admin-owned allowlist for elevated launches that are not in Sunshine resolved-appids
/// (e.g. Playnite Desktop at logon). Config: %ProgramData%\nextGPU\elevated-helpers.json
///
///   { "helpers": [ { "exe": "...", "args": "...", "workingDir": "...", "runAsAdmin": true } ] }
///
/// Ignored unless only SYSTEM / Administrators / TrustedInstaller own and can write the file.
/// </summary>
public sealed class ElevatedHelpersService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly ILogger<ElevatedHelpersService> _log;
    private readonly string _configPath;

    public ElevatedHelpersService(ILogger<ElevatedHelpersService> log)
    {
        _log = log;
        _configPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "nextGPU", "elevated-helpers.json");
    }

    public ResolvedApp? TryMap(string exe, string? args)
    {
        if (!File.Exists(_configPath))
            return null;

        if (!LaunchCompanionService.IsConfigTrusted(_configPath, out string reason))
        {
            _log.LogWarning(
                "Ignoring {Path}: {Reason}. Re-register Playnite logon (admin) so elevated-helpers.json has an admin-only ACL.",
                _configPath, reason);
            return null;
        }

        ElevatedHelpersConfig? config;
        try
        {
            config = JsonSerializer.Deserialize<ElevatedHelpersConfig>(
                File.ReadAllText(_configPath), JsonOptions);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Failed to parse {Path}", _configPath);
            return null;
        }

        if (config?.Helpers == null || config.Helpers.Count == 0)
            return null;

        string normExe = LaunchPathUtil.NormalizePath(exe);
        string normArgs = LaunchPathUtil.NormalizeArgs(args);

        foreach (var helper in config.Helpers)
        {
            if (string.IsNullOrWhiteSpace(helper.Exe))
                continue;

            if (!LaunchPathUtil.PathsEqual(normExe, LaunchPathUtil.NormalizePath(helper.Exe)))
                continue;

            if (!string.Equals(normArgs, LaunchPathUtil.NormalizeArgs(helper.Args), StringComparison.OrdinalIgnoreCase))
                continue;

            string workingDir = string.IsNullOrWhiteSpace(helper.WorkingDir)
                ? (Path.GetDirectoryName(LaunchPathUtil.NormalizePath(helper.Exe)) ?? "")
                : helper.WorkingDir.Trim();

            _log.LogInformation(
                "Matched elevated helper exe={Exe} args={Args}",
                helper.Exe, helper.Args ?? "");

            return new ResolvedApp
            {
                Exe = helper.Exe.Trim().Trim('"'),
                Args = helper.Args ?? "",
                WorkingDir = workingDir,
                RunAsAdmin = helper.RunAsAdmin
            };
        }

        return null;
    }

    private sealed class ElevatedHelpersConfig
    {
        public List<ElevatedHelperEntry>? Helpers { get; set; }
    }

    private sealed class ElevatedHelperEntry
    {
        public string? Exe { get; set; }
        public string? Args { get; set; }
        public string? WorkingDir { get; set; }
        public bool RunAsAdmin { get; set; } = true;
    }
}
