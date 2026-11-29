namespace NextGPU.Core;

public static class PnpProbe
{
    private const string VddCommand =
        "$d=Get-PnpDevice -EA 0|?{$_.InstanceId -like 'DISPLAY\\MTT1337*' -and $_.Status -eq 'OK'}|select -First 1;if($d){'OK:'+$d.InstanceId;exit 0};'WARN:No VDD';exit 1";

    private const string VadCommand =
        "$d=Get-PnpDevice -EA 0|?{$_.InstanceId -like 'ROOT\\VirtualAudioDriver*'}|select -First 1;if($d -and $d.Status -eq 'OK'){'OK:'+$d.InstanceId;exit 0};if($d){'WARN:'+$d.Status;exit 1};'WARN:Not installed';exit 1";

    public static (bool Ready, string Detail) ProbeVdd() => RunProbe(VddCommand);

    public static (bool Ready, string Detail) ProbeVad() => RunProbe(VadCommand);

    /// <summary>
    /// Detect Steam Streaming Microphone VAC via MMDevices registry.
    /// Matches FriendlyName OR DeviceDesc (RDP often shows FriendlyName as just "Microphone").
    /// Treats non-DISABLED endpoints as ready under RDP even when UNPLUGGED in that session.
    /// </summary>
    public static (bool Ready, string Detail) ProbeSteamStreamingMic()
    {
        const string cmd =
            "$rdp=($env:SESSIONNAME -like 'RDP-*');" +
            "$root='HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\MMDevices\\Audio\\Capture';" +
            "if(-not(Test-Path $root)){'WARN:No Capture key';exit 1};" +
            "$found=$false;$name='';$active=$false;" +
            "Get-ChildItem $root -EA 0|%{" +
            " $st=[int](Get-ItemProperty $_.PsPath -Name DeviceState -EA 0).DeviceState;" +
            " if(($st -band 2) -ne 0){return};" +
            " $p=Join-Path $_.PsPath 'Properties'; $gp=Get-ItemProperty $p -EA 0;" +
            " $fn=[string]$gp.'{a45c254e-df1c-4efd-8020-67d146a850e0},14';" +
            " $dd=[string]$gp.'{a45c254e-df1c-4efd-8020-67d146a850e0},2';" +
            " $blob=$fn+' '+$dd;" +
            " if($blob -notlike '*Steam Streaming Microphone*'){return};" +
            " $found=$true;$name=($(if($fn){$fn}else{$dd}));" +
            " if(($st -band 1) -ne 0){$active=$true}" +
            "};" +
            "if($found -and ($active -or $rdp)){'OK:'+$name+$(if($rdp -and -not $active){' (rdp)'});exit 0};" +
            "if($found){'WARN:Steam VAC present but not ACTIVE: '+$name;exit 1};" +
            "'WARN:Steam Streaming Microphone not found';exit 1";
        return RunProbe(cmd);
    }

    private static (bool Ready, string Detail) RunProbe(string command)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe",
                $"-NoLogo -NoProfile -ExecutionPolicy Bypass -Command \"{command}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p is null)
                return (false, "PowerShell failed to start");
            var output = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(30000);
            var ready = p.ExitCode == 0 && output.StartsWith("OK:", StringComparison.Ordinal);
            return (ready, string.IsNullOrWhiteSpace(output) ? $"Exit {p.ExitCode}" : output);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
