namespace NextGPU.Core;

/// <summary>
/// Host-local restriction for the shared rental account (<c>nextGPU</c>).
/// Presence of the flag means shells/scripts, Task Manager, Win+R, and C: create/delete are locked.
/// Playnite and game launches stay allowed.
/// </summary>
public static class RentalUserBlockStore
{
    public const string FlagFileName = "rental-user-blocked.flag";
    public const string DefaultRentalUserName = "nextGPU";

    public static string ProgramDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "nextGPU");

    public static string FlagPath => Path.Combine(ProgramDataDirectory, FlagFileName);

    public static bool IsBlocked()
    {
        try
        {
            return File.Exists(FlagPath);
        }
        catch
        {
            return false;
        }
    }

    public static RentalUserBlockStatus GetStatus()
    {
        var path = FlagPath;
        if (!File.Exists(path))
            return new RentalUserBlockStatus(false, null, null, path);

        try
        {
            var lines = File.ReadAllLines(path)
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .ToArray();
            string? blockedAt = null;
            string? reason = null;
            foreach (var line in lines)
            {
                var idx = line.IndexOf('=');
                if (idx <= 0)
                {
                    reason ??= line;
                    continue;
                }

                var key = line[..idx].Trim();
                var value = line[(idx + 1)..].Trim();
                if (key.Equals("BLOCKED_AT", StringComparison.OrdinalIgnoreCase))
                    blockedAt = value;
                else if (key.Equals("REASON", StringComparison.OrdinalIgnoreCase))
                    reason = value;
            }

            return new RentalUserBlockStatus(true, blockedAt, reason, path);
        }
        catch (Exception ex)
        {
            return new RentalUserBlockStatus(true, null, $"flag present (read failed: {ex.Message})", path);
        }
    }

    public static void SetBlocked(string? reason = null)
    {
        Directory.CreateDirectory(ProgramDataDirectory);
        var lines = new[]
        {
            $"BLOCKED_AT={DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}",
            $"REASON={(string.IsNullOrWhiteSpace(reason) ? "operator" : reason.Trim())}",
            $"USER={DefaultRentalUserName}"
        };
        var temp = FlagPath + ".tmp";
        File.WriteAllLines(temp, lines);
        File.Copy(temp, FlagPath, overwrite: true);
        try { File.Delete(temp); } catch { /* ignore */ }
    }

    public static void ClearBlocked()
    {
        try
        {
            if (File.Exists(FlagPath))
                File.Delete(FlagPath);
        }
        catch (DirectoryNotFoundException)
        {
            // already clear
        }
    }
}

public sealed record RentalUserBlockStatus(
    bool IsBlocked,
    string? BlockedAtUtc,
    string? Reason,
    string FlagPath);
