namespace NextGPU.Service;

internal static class LaunchPathUtil
{
    public static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";

        string trimmed = path.Trim().Trim('"');
        try
        {
            return Path.GetFullPath(trimmed);
        }
        catch
        {
            return trimmed.Replace('/', '\\');
        }
    }

    public static string NormalizeArgs(string? args)
    {
        if (string.IsNullOrWhiteSpace(args))
            return "";

        string trimmed = args.Trim();
        while (trimmed.Contains("  ", StringComparison.Ordinal))
            trimmed = trimmed.Replace("  ", " ", StringComparison.Ordinal);
        return trimmed;
    }

    public static bool PathsEqual(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when <paramref name="path"/> is the directory itself or a file/subdir under it.
    /// </summary>
    public static bool IsUnderDirectory(string path, string directory)
    {
        string normPath = NormalizePath(path);
        string normDir = NormalizePath(directory);
        if (string.IsNullOrEmpty(normPath) || string.IsNullOrEmpty(normDir))
            return false;

        string prefix = normDir.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return normPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
               || PathsEqual(normPath, normDir);
    }

    /// <summary>
    /// True if <paramref name="path"/> points to or resolves (through symlinks/junctions)
    /// into a renter-controlled path: any \Users\nextGPU* profile, \Users\Public, or U:\ tenant drive.
    /// </summary>
    public static bool IsRenterPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        string normalized = StripDevicePrefix(NormalizePath(path));
        if (MatchesRenterPathRaw(normalized))
            return true;

        // Walk up to the deepest existing file/directory and resolve any symlink/junction target.
        string? resolved = TryResolveFinalTarget(normalized);
        if (!string.IsNullOrEmpty(resolved) && MatchesRenterPathRaw(StripDevicePrefix(resolved)))
            return true;

        return false;
    }

    /// <summary>
    /// True if an argument string or command line references a renter-controlled path.
    /// </summary>
    public static bool ContainsRenterPathReference(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        string s = text.Replace('/', '\\');
        string renterPrefix = "\\users\\" + LaunchInterop.StreamingUserName;
        int idx = s.IndexOf(renterPrefix, StringComparison.OrdinalIgnoreCase);
        while (idx >= 0)
        {
            int after = idx + renterPrefix.Length;
            if (after >= s.Length || s[after] == '\\' || s[after] == '.' || s[after] == '"' || char.IsWhiteSpace(s[after]))
                return true;
            idx = s.IndexOf(renterPrefix, after, StringComparison.OrdinalIgnoreCase);
        }

        if (s.IndexOf("\\users\\public\\", StringComparison.OrdinalIgnoreCase) >= 0)
            return true;

        // Tenant storage drive U:\
        for (int i = 0; i < s.Length - 2; i++)
        {
            if ((s[i] == 'u' || s[i] == 'U') && s[i + 1] == ':' && s[i + 2] == '\\')
            {
                if (i == 0 || !char.IsLetterOrDigit(s[i - 1]))
                    return true;
            }
        }

        return false;
    }

    private static string StripDevicePrefix(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            return @"\\" + path[8..];
        if (path.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(@"\??\", StringComparison.OrdinalIgnoreCase))
            return path[4..];
        return path;
    }

    private static bool MatchesRenterPathRaw(string normalized)
    {
        if (string.IsNullOrWhiteSpace(normalized))
            return false;

        string p = normalized.Replace('/', '\\').TrimEnd('\\');

        // Tenant storage drive U:
        if (p.Length >= 2 && (p[0] == 'u' || p[0] == 'U') && p[1] == ':')
            return true;

        // Any drive's \Users\nextGPU or \Users\nextGPU.* (including .COMPUTER.000 orphans)
        string usersMarker = "\\users\\";
        int uIdx = p.IndexOf(usersMarker, StringComparison.OrdinalIgnoreCase);
        if (uIdx >= 0)
        {
            string afterUsers = p[(uIdx + usersMarker.Length)..];
            int slash = afterUsers.IndexOf('\\');
            string profileName = slash >= 0 ? afterUsers[..slash] : afterUsers;

            if (profileName.Equals(LaunchInterop.StreamingUserName, StringComparison.OrdinalIgnoreCase) ||
                profileName.StartsWith(LaunchInterop.StreamingUserName + ".", StringComparison.OrdinalIgnoreCase) ||
                profileName.Equals("Public", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static string? ResolveFinalTarget(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        return TryResolveFinalTarget(NormalizePath(path));
    }

    private static string? TryResolveFinalTarget(string fullPath)
    {
        try
        {
            string? current = fullPath;
            while (!string.IsNullOrEmpty(current))
            {
                if (File.Exists(current))
                {
                    var fi = new FileInfo(current);
                    var target = fi.ResolveLinkTarget(returnFinalTarget: true);
                    if (target != null)
                        return target.FullName;
                    return fi.FullName;
                }
                if (Directory.Exists(current))
                {
                    var di = new DirectoryInfo(current);
                    var target = di.ResolveLinkTarget(returnFinalTarget: true);
                    if (target != null)
                        return target.FullName;
                    return di.FullName;
                }
                string? parent = Path.GetDirectoryName(current);
                if (string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                    break;
                current = parent;
            }
        }
        catch
        {
            // Best-effort symlink resolution.
        }
        return null;
    }
}
