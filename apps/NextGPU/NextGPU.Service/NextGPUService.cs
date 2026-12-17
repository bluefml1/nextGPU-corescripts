using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace NextGPU.Service;

public sealed class NextGPUService : BackgroundService
{
    private readonly ILogger<NextGPUService> _log;
    private readonly LaunchPipeServer _pipeServer;
    private readonly PlayPrivilegeHandoff _playHandoff;

    public NextGPUService(
        ILogger<NextGPUService> log,
        LaunchPipeServer pipeServer,
        PlayPrivilegeHandoff playHandoff)
    {
        _log = log;
        _pipeServer = pipeServer;
        _playHandoff = playHandoff;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LaunchInterop.EnsureInitialized();
        _log.LogInformation("NextGPUService starting...");
        if (InterventionPolicy.Enabled)
        {
            SteamServiceIfeo.EnsureRegistered(_log);
            _playHandoff.Start();
        }
        else
        {
            SteamServiceIfeo.Unregister(_log);
            AdminHelperIfeo.UnregisterAll(_log);
            _log.LogInformation("Steam intervention disabled: IFEO and privilege handoff are off");
        }

        SteamClientServiceEnsurer.EnsureReady(_log);

        try
        {
            await _pipeServer.RunAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _log.LogInformation("NextGPUService shutting down");
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "NextGPUService encountered an error");
        }
    }

    public override void Dispose()
    {
        _pipeServer.Dispose();
        _playHandoff.Dispose();
        base.Dispose();
    }
}
