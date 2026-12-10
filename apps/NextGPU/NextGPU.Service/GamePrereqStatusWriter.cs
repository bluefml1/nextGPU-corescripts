using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace NextGPU.Service;

internal sealed class GamePrereqStatusWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly ILogger _log;
    private readonly string _statusPath;
    private readonly string _logPath;
    private readonly object _lock = new();

    public GamePrereqStatusWriter(ILogger log)
    {
        _log = log;
        string root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "nextGPU");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "logs"));
        _statusPath = Path.Combine(root, "prereq-status.json");
        _logPath = Path.Combine(root, "logs", "game-prereqs.log");
        TryLockAdminOnly(root);
        TryLockAdminOnly(Path.Combine(root, "logs"));
    }

    public string StatusPath => _statusPath;

    public void Write(GamePrereqStatusDto dto)
    {
        lock (_lock)
        {
            try
            {
                string json = JsonSerializer.Serialize(dto, JsonOptions);
                File.WriteAllText(_statusPath, json, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Failed to write prereq-status.json");
            }
        }
    }

    public void Log(string level, string message)
    {
        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}";
        _log.LogInformation("{Message}", line);
        lock (_lock)
        {
            try
            {
                File.AppendAllText(_logPath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {
                // ignore log IO
            }
        }
    }

    private static void TryLockAdminOnly(string path)
    {
        try
        {
            if (!Directory.Exists(path) && !File.Exists(path))
                return;

            var di = new DirectoryInfo(path);
            DirectorySecurity sec = di.GetAccessControl();
            sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            sec.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            di.SetAccessControl(sec);
        }
        catch
        {
            // best-effort ACL
        }
    }
}
