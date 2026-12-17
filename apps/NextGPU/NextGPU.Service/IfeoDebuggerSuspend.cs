using System.IO;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace NextGPU.Service;

/// <summary>
/// Temporarily clears NextGPU IFEO Debugger for a target image so Admin
/// CreateProcessWithLogonW does not recurse into Launcher --play-elevated.
/// SYSTEM / Admin only. Restores on Dispose.
/// </summary>
internal sealed class IfeoDebuggerSuspend : IDisposable
{
    private static readonly object Gate = new();
    private readonly ILogger _log;
    private readonly string _imageName;
    private readonly string? _savedDebugger;
    private readonly bool _hadKey;
    private bool _disposed;

    private IfeoDebuggerSuspend(ILogger log, string imageName, string? savedDebugger, bool hadKey)
    {
        _log = log;
        _imageName = imageName;
        _savedDebugger = savedDebugger;
        _hadKey = hadKey;
    }

    public static IfeoDebuggerSuspend? TrySuspend(ILogger log, string targetExe)
    {
        if (string.IsNullOrWhiteSpace(targetExe))
            return null;

        string imageName = Path.GetFileName(targetExe.Trim().Trim('"'));
        if (string.IsNullOrWhiteSpace(imageName))
            return null;

        lock (Gate)
        {
            try
            {
                using RegistryKey? ifeoRoot = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options",
                    writable: true);
                if (ifeoRoot == null)
                    return null;

                using RegistryKey? key = ifeoRoot.OpenSubKey(imageName, writable: true);
                if (key == null)
                    return null;

                object? raw = key.GetValue("Debugger");
                string? debugger = raw as string;
                if (string.IsNullOrWhiteSpace(debugger))
                    return null;

                if (debugger.IndexOf("NextGPU.Launcher", StringComparison.OrdinalIgnoreCase) < 0
                    && debugger.IndexOf("--play-elevated", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    return null;
                }

                key.DeleteValue("Debugger", throwOnMissingValue: false);
                log.LogInformation(
                    "IFEO Debugger suspended for {Image} (was {Debugger})",
                    imageName, debugger);
                return new IfeoDebuggerSuspend(log, imageName, debugger, hadKey: true);
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Failed to suspend IFEO Debugger for {Image}", imageName);
                return null;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (!_hadKey || string.IsNullOrEmpty(_savedDebugger))
            return;

        lock (Gate)
        {
            try
            {
                using RegistryKey? ifeoRoot = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options",
                    writable: true);
                if (ifeoRoot == null)
                    return;

                using RegistryKey key = ifeoRoot.CreateSubKey(_imageName, writable: true)
                    ?? throw new InvalidOperationException("CreateSubKey returned null");
                key.SetValue("Debugger", _savedDebugger, RegistryValueKind.String);
                _log.LogInformation("IFEO Debugger restored for {Image}", _imageName);
            }
            catch (Exception ex)
            {
                _log.LogError(
                    ex,
                    "Failed to restore IFEO Debugger for {Image}; re-run Sync-NextGpuGameIfeoFromAllowlist",
                    _imageName);
            }
        }
    }
}
