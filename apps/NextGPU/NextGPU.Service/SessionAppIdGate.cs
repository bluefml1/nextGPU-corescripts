using System.IO;

namespace NextGPU.Service;

/// <summary>
/// Rental session may launch only the bound Sunshine AppID (or helpers).
/// File: %ProgramData%\nextGPU\session-appid.txt — empty/missing = unbound (allow all, interim).
/// Line "0" or "off" = unbound. Otherwise integer AppID.
/// Helpers (appId 0) stay allowed so Playnite logon elevated-helpers still work.
/// </summary>
internal static class SessionAppIdGate
{
    public static bool Allows(int appId, out string? error)
    {
        error = null;
        string path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "nextGPU", "session-appid.txt");
        if (!File.Exists(path))
            return true;

        string raw;
        try
        {
            raw = File.ReadAllText(path).Trim();
        }
        catch
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(raw) || raw == "0" ||
            raw.Equals("off", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!int.TryParse(raw, out int allowed) || allowed == 0)
            return true;

        // Helpers / exact exe matches have appId 0 — system exceptions.
        if (appId == 0)
            return true;

        if (appId != allowed)
        {
            error = $"session allows only AppID {allowed} (denied {appId})";
            return false;
        }

        return true;
    }
}
