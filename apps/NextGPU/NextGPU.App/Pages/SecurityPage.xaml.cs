using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NextGPU.Core.Models;

namespace NextGPU.App.Pages;

public partial class SecurityPage : Page
{
    private const string NextGpuServiceName = "NextGPUService";
    private const string NextGpuServiceInstallScript = @"apps\NextGPU\NextGPU.Service\Install-NextGPUService.ps1";
    private const string NextGpuServiceUninstallScript = @"apps\NextGPU\NextGPU.Service\Uninstall-NextGPUService.ps1";

    public SecurityPage()
    {
        InitializeComponent();
        BuildStatus();
        BuildAccounts();
        BuildService();
        BuildHost();
        BuildSteam();
        BuildAppControl();
        BuildVerify();
        RefreshChips();
    }

    private void BuildStatus()
    {
        ActionPageTools.AddPowerShellButton(StatusPanel, "Refresh status",
            @"scripts\runtime\Invoke-PreSessionVerify.ps1", "-StatusOnly", keepConsoleOpen: true,
            helpText: "Runs pre-session checks and writes last-result.json.");
        ActionPageTools.AddOpenLogsButton(StatusPanel, "Open security logs", "security-service-paths.log");
        AddAction(StatusPanel, "Update chips", "Read Sunshine / UAC / verify status from local files.",
            (_, _) => RefreshChips());
    }

    private void BuildAccounts()
    {
        AddAction(AccountsPanel, "Setup NextGPU-Admin",
            "Create the local Admin account and store admincred.dat (password dialog).",
            (_, _) =>
            {
                NextGpuAdminSetupDialog.Show(Window.GetWindow(this));
                RefreshChips();
            });
        ActionPageTools.AddPowerShellButton(AccountsPanel, "Create nextGPU-steam",
            @"scripts\runtime\Install-NextGpuSteamUser.ps1", "", keepConsoleOpen: true,
            helpText: "Local non-admin Steam identity; password stored in steam-user.cred.");
        ActionPageTools.AddPowerShellButton(AccountsPanel, "Create / repair nextGPU (renter)",
            @"scripts\provisioning\Ensure-NextGpuRestrictedGroup.ps1", "", keepConsoleOpen: true,
            helpText: "Ensure the rental nextGPU account is in NextGPURestricted (does not set a password).");
    }

    private void BuildService()
    {
        RefreshServiceStatus();
        ActionPageTools.AddPrimaryPowerShellButton(ServicePanel, "Install / re-register NextGPUService",
            NextGpuServiceInstallScript, keepConsoleOpen: true,
            helpText: "Install or repair the Windows service (pipe elevate / Steam launch).");
        AddAction(ServicePanel, "Start service", "Start NextGPUService.",
            (_, _) => RunServiceControl("Start"));
        AddAction(ServicePanel, "Stop service", "Stop NextGPUService.",
            (_, _) => RunServiceControl("Stop"));
        AddAction(ServicePanel, "Restart service", "Restart NextGPUService.",
            (_, _) => RunServiceControl("Restart"));
        AddConfirmed(ServicePanel, "Uninstall NextGPUService",
            NextGpuServiceUninstallScript, "",
            "Uninstall NextGPUService? Game launches via pipe will fail until reinstall.",
            "Stops and removes the Windows service.");
        ActionPageTools.AddNavigateButton(ServicePanel, "Open NextGPU Service page",
            "Full service status, smoke test, and launch companions.",
            () =>
            {
                if (Application.Current.MainWindow is MainWindow mw)
                    mw.NavigateTo(new NextGPUServicePage());
            });
        AddAction(ServicePanel, "Refresh service status", "Re-query sc.exe for NextGPUService.",
            (_, _) => RefreshServiceStatus());
    }

    private void RefreshServiceStatus()
    {
        var state = QueryServiceState(NextGpuServiceName);
        var (text, brush) = state switch
        {
            ServiceRunState.Running => ("Status: Running", (Brush)FindResource("OkBrush")),
            ServiceRunState.Stopped => ("Status: Stopped", (Brush)FindResource("WarnBrush")),
            ServiceRunState.NotInstalled => ("Status: Not installed", (Brush)FindResource("ErrBrush")),
            _ => ("Status: Unknown", (Brush)FindResource("MutedBrush"))
        };
        ServiceStatusText.Text = text;
        ServiceStatusText.Foreground = brush;
    }

    private static ServiceRunState QueryServiceState(string serviceName)
    {
        try
        {
            var psi = new ProcessStartInfo("sc.exe", $"query \"{serviceName}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null) return ServiceRunState.Unknown;
            var stdout = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            if (stdout.Contains("does not exist", StringComparison.OrdinalIgnoreCase) ||
                stdout.Contains("1060", StringComparison.OrdinalIgnoreCase))
                return ServiceRunState.NotInstalled;
            if (stdout.Contains("RUNNING", StringComparison.OrdinalIgnoreCase))
                return ServiceRunState.Running;
            if (stdout.Contains("STOPPED", StringComparison.OrdinalIgnoreCase))
                return ServiceRunState.Stopped;
            return ServiceRunState.Unknown;
        }
        catch
        {
            return ServiceRunState.Unknown;
        }
    }

    private void RunServiceControl(string action)
    {
        if (App.Session.Services is null)
        {
            MessageBox.Show("Repo not configured.", "NextGPU");
            return;
        }

        (bool Success, string Message) r = action switch
        {
            "Start" => App.Session.Services.Start(NextGpuServiceName, elevated: true),
            "Stop" => App.Session.Services.Stop(NextGpuServiceName, elevated: true),
            "Restart" => App.Session.Services.Restart(NextGpuServiceName, elevated: true),
            _ => (false, $"Unknown action: {action}")
        };
        if (!r.Success)
            MessageBox.Show(r.Message, "NextGPU Service", MessageBoxButton.OK, MessageBoxImage.Warning);
        RefreshServiceStatus();
    }

    private void BuildHost()
    {
        ActionPageTools.AddPowerShellButton(HostPanel, "Lock Sunshine (ACL)",
            @"scripts\runtime\Lock-SunshineSecurity.ps1", "-AclOnly", keepConsoleOpen: true,
            helpText: "Admin+SYSTEM only on Sunshine config and install roots.");
        AddConfirmed(HostPanel, "Rotate Sunshine Web UI password",
            @"scripts\runtime\Lock-SunshineSecurity.ps1", "-RotateCredentials",
            "Generate a new unique Sunshine Web UI password on this host?",
            "Stores the new Web UI secret under ProgramData (DPAPI).");
        ActionPageTools.AddPowerShellButton(HostPanel, "Lock service paths",
            @"scripts\runtime\Lock-NextGpuServicePaths.ps1", "", keepConsoleOpen: true,
            helpText: "Users get Read+Execute on NextGPU and Sunshine folders, not Modify.");
        ActionPageTools.AddPowerShellButton(HostPanel, "Apply rental UAC policy",
            @"scripts\runtime\Set-NextGpuRentalUacPolicy.ps1", "-Action Apply", keepConsoleOpen: true,
            helpText: "ConsentPromptBehaviorUser=0 so the renter cannot drive an Admin UAC prompt.");
        AddConfirmed(HostPanel, "Rotate per-host Admin secret",
            @"scripts\runtime\New-NextGpuPerHostAdminSecret.ps1", "-Rotate",
            "Replace the NextGPU-Admin password on this machine? Steam/service elevate will use the new secret.",
            "Writes admincred.dat (DPAPI LocalMachine) and updates the local Admin account if present.");
        ActionPageTools.AddPowerShellButton(HostPanel, "Check secret locations",
            @"scripts\runtime\Test-NextGpuSecretLocations.ps1", "", keepConsoleOpen: true,
            helpText: "Fails if admincred is missing or secrets sit under user-writable folders.");
    }

    private void BuildSteam()
    {
        ActionPageTools.AddPowerShellButton(SteamPanel, "Create nextGPU-steam",
            @"scripts\runtime\Install-NextGpuSteamUser.ps1", "", keepConsoleOpen: true,
            helpText: "Local non-admin Steam identity; password stored in steam-user.cred.");
        ActionPageTools.AddPowerShellButton(SteamPanel, "Grant Steam library ACL (steam user)",
            @"scripts\runtime\Grant-SteamLibrarySteamUserAcl.ps1", "-IncludeAdmin", keepConsoleOpen: true,
            helpText: "Modify for nextGPU-steam on games and staging; deny write for nextGPU; deny new folders on common.");
        ActionPageTools.AddPowerShellButton(SteamPanel, "Isolate profiles",
            @"scripts\runtime\Set-NextGpuProfileIsolation.ps1", "", keepConsoleOpen: true,
            helpText: "Deny nextGPU-steam on C:\\Users\\nextGPU and nextGPU on the steam profile.");
        AddConfirmed(SteamPanel, "Deny interactive Admin logon",
            @"scripts\runtime\Set-NextGpuDenyInteractiveLogon.ps1", "",
            "Deny console/RDP logon for NextGPU-Admin only? NextGPU-Authority (ops RDP) stays allowed.",
            "Blocks interactive logon for NextGPU-Admin only. Does not touch NextGPU-Authority — keep using Authority for RDP setup.");
        ActionPageTools.AddPowerShellButton(SteamPanel, "Start Steam as nextGPU-steam",
            @"scripts\runtime\Start-NextGpuSteamClient.ps1", "", keepConsoleOpen: true,
            helpText: "Uses the DPAPI steam-user secret. Does not elevate Steam.");
        ActionPageTools.AddPowerShellButton(SteamPanel, "Show session AppID",
            @"scripts\runtime\Set-NextGpuSessionAppId.ps1", "-Status", keepConsoleOpen: true,
            helpText: "Reads %ProgramData%\\nextGPU\\session-appid.txt.");
        ActionPageTools.AddPowerShellButton(SteamPanel, "Clear session AppID",
            @"scripts\runtime\Set-NextGpuSessionAppId.ps1", "-Clear", keepConsoleOpen: true,
            helpText: "Unbinds the rental AppID gate.");
    }

    private void BuildAppControl()
    {
        ActionPageTools.AddPowerShellButton(AppControlPanel, "AppLocker paths (Audit)",
            @"scripts\appcontrol\Apply-NextGpuAppControl.ps1", "-Profile UserPaths -Enforcement Audit", keepConsoleOpen: true,
            helpText: "Deny exact nextGPU. Allow=* for all Administrators; NextGPU-Admin excluded from ops shells.");
        AddConfirmed(AppControlPanel, "AppLocker paths (Enforce)",
            @"scripts\appcontrol\Apply-NextGpuAppControl.ps1", "-Profile UserPaths -Enforcement Enforce",
            "Enforce path execute-deny for nextGPU? All Administrators (e.g. renamed Authority) keep Allow=* except NextGPU-Admin shells.",
            "Allow=Administrators group; Deny=nextGPU; NextGPU-Admin shell tools Denied.");
        ActionPageTools.AddPowerShellButton(AppControlPanel, "LOLBin deny (Audit)",
            @"scripts\appcontrol\Apply-NextGpuAppControl.ps1", "-Profile LolBin -Enforcement Audit", keepConsoleOpen: true,
            helpText: "LOLBin Deny for exact user nextGPU only.");
        AddConfirmed(AppControlPanel, "Shell deny cmd/powershell (Audit)",
            @"scripts\appcontrol\Apply-NextGpuAppControl.ps1", "-Profile Shell -Enforcement Audit",
            "Audit shell deny for nextGPU + exclude NextGPU-Admin shells? Other Administrators stay allowed.",
            "Allow=all Administrators; Deny shells for nextGPU and NextGPU-Admin only.");
        AddConfirmed(AppControlPanel, "Shell deny (Enforce)",
            @"scripts\appcontrol\Apply-NextGpuAppControl.ps1", "-Profile Shell -Enforcement Enforce",
            "ENFORCE shell deny? Log on as any Administrator except NextGPU-Admin (e.g. Authority), then confirm powershell still opens.",
            "Test Audit first. NextGPU-Admin has no interactive logon and shell Deny.");
        ActionPageTools.AddPowerShellButton(AppControlPanel, "Clear AppLocker (emergency)",
            @"scripts\appcontrol\Clear-NextGpuAppControl.ps1", "", keepConsoleOpen: true,
            helpText: "Set Exe/Script AppLocker to NotConfigured. Use if Enforce locked a session.");
        ActionPageTools.AddPowerShellButton(AppControlPanel, "Enable PowerShell CLM for nextGPU",
            @"scripts\appcontrol\Enable-NextGpuConstrainedLanguage.ps1", "", keepConsoleOpen: true,
            helpText: "CLM for nextGPU hive only. Refuses Authority/Admin.");
        ActionPageTools.AddPowerShellButton(AppControlPanel, "Enable AppID services",
            @"scripts\appcontrol\Enable-NextGpuAppControlServices.ps1", "", keepConsoleOpen: true,
            helpText: "Starts Application Identity for AppLocker / Managed Installer.");
    }

    private void BuildVerify()
    {
        ActionPageTools.AddPowerShellButton(VerifyPanel, "Run pre-session verify",
            @"scripts\runtime\Invoke-PreSessionVerify.ps1", "", keepConsoleOpen: true,
            helpText: "Fail means do not admit the rental.");
        ActionPageTools.AddPowerShellButton(VerifyPanel, "Refresh verify baseline",
            @"scripts\runtime\Invoke-PreSessionVerify.ps1", "-RefreshBaseline", keepConsoleOpen: true,
            helpText: "After a known Steam update, rewrite baseline fingerprints.");
        AddConfirmed(VerifyPanel, "Queue EndSession recreate (3 users)",
            @"scripts\runtime\Request-NextGpuEndSessionReset.ps1", "",
            "Queue recreate of nextGPU, nextGPU-steam, and NextGPU-Admin at next startup recovery?",
            "Sets endsession-reset-pending for the boot recovery task.");
        ActionPageTools.AddOpenLogsButton(VerifyPanel, "Open verify log", "security-verify.log");
    }

    private static void AddAction(Panel panel, string label, string helpText, RoutedEventHandler onClick)
    {
        var btn = ActionPageTools.MakeButton(label, helpText, onClick);
        if (panel is StackPanel stack)
            UiLayoutHelper.AddStretchedActionWithHelp(stack, btn, helpText);
        else
            panel.Children.Add(btn);
    }

    private static void AddConfirmed(Panel panel, string label, string script, string args, string confirm, string helpText)
    {
        var btn = ActionPageTools.MakeButton(label, $"Runs {script}", (_, _) =>
        {
            if (MessageBox.Show(confirm, "NextGPU", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            if (App.Session.Scripts is null)
            {
                MessageBox.Show("Repo not configured.", "NextGPU");
                return;
            }
            var r = App.Session.Scripts.RunPowerShellRelative(script, args, elevated: true, keepConsoleOpen: true);
            MessageBox.Show(r.Message, r.Success ? "NextGPU" : "Error",
                MessageBoxButton.OK, r.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        });
        if (panel is StackPanel stack)
            UiLayoutHelper.AddStretchedActionWithHelp(stack, btn, helpText);
        else
            panel.Children.Add(btn);
    }

    private void RefreshChips()
    {
        SetChip(ChipSunshine, File.Exists(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "nextGPU", "sunshine-webui.cred")));
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System");
            var v = key?.GetValue("ConsentPromptBehaviorUser");
            SetChip(ChipUac, v is int i && i == 0);
        }
        catch
        {
            SetChipUnknown(ChipUac);
        }

        var result = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "nextGPU", "verify", "last-result.json");
        if (!File.Exists(result))
        {
            SetChipUnknown(ChipVerify);
            return;
        }
        var text = File.ReadAllText(result);
        SetChip(ChipVerify, text.Contains("\"ok\":true", StringComparison.OrdinalIgnoreCase)
                            || text.Contains("\"ok\": true", StringComparison.OrdinalIgnoreCase));
    }

    private void SetChip(TextBlock chip, bool pass)
    {
        chip.Text = pass ? "Pass" : "Fail";
        chip.Foreground = pass
            ? (Brush)FindResource("OkBrush")
            : (Brush)FindResource("ErrBrush");
    }

    private void SetChipUnknown(TextBlock chip)
    {
        chip.Text = "Unknown";
        chip.Foreground = (Brush)FindResource("MutedBrush");
    }
}
