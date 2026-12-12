using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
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
    private const string SetupGuideRelativePath = @"docs\SECURITY-SETUP-GUIDE.md";

    public SecurityPage()
    {
        InitializeComponent();
        AttachSetupGuides();
        BuildStatus();
        BuildAccounts();
        BuildService();
        BuildHost();
        BuildSteam();
        BuildAppControl();
        BuildVerify();
        BlockRenterSurfaceFrame.Navigate(new BlockUserPage());
        RefreshChips();
    }

    private void AttachSetupGuides()
    {
        try
        {
            var full = LoadSetupGuideText();
            AttachGuide(StatusGuideHost, "Setup guide — Status", ExtractGuideSection(full, "status"), expanded: false);
            AttachGuide(HostGuideHost, "Setup guide — 1. Host (P0)", ExtractGuideSection(full, "host"), expanded: true);
            AttachGuide(SteamGuideHost, "Setup guide — 2. Steam & session", ExtractGuideSection(full, "steam"), expanded: true);
            AttachGuide(AppControlGuideHost, "Setup guide — 3. App control", ExtractGuideSection(full, "appcontrol"), expanded: true);
            AttachGuide(VerifyGuideHost, "Setup guide — 4. Verify", ExtractGuideSection(full, "verify"), expanded: true);
        }
        catch (Exception ex)
        {
            // Keep the Security page usable even if guide chrome fails to build.
            System.Diagnostics.Debug.WriteLine($"AttachSetupGuides failed: {ex}");
        }
    }

    private void AttachGuide(Panel host, string header, string body, bool expanded)
    {
        var expander = new Expander
        {
            Header = header,
            IsExpanded = expanded,
            Foreground = UiLayoutHelper.GetBrush("TextBrush")
        };

        var box = new TextBox
        {
            Text = string.IsNullOrWhiteSpace(body) ? "(Guide section missing — open SECURITY-SETUP-GUIDE.md.)" : body.Trim(),
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 260,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = UiLayoutHelper.GetBrush("SecondaryTextBrush"),
            FontSize = 12,
            Padding = new Thickness(0)
        };

        var openBtn = new Button
        {
            Content = "Open this guide in Notepad",
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 10, 0, 0)
        };
        var secondaryStyle = UiLayoutHelper.GetStyle("SecondaryButton");
        if (secondaryStyle is not null)
            openBtn.Style = secondaryStyle;
        openBtn.Click += (_, _) => OpenSetupGuideFile();

        var inner = new StackPanel();
        inner.Children.Add(box);
        inner.Children.Add(openBtn);

        var border = new Border
        {
            Background = UiLayoutHelper.GetBrush("CardAltBrush"),
            BorderBrush = UiLayoutHelper.GetBrush("BorderSubtleBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 8, 0, 0),
            Child = inner
        };

        expander.Content = border;
        host.Children.Add(expander);
    }

    private static string? ResolveSetupGuidePath()
    {
        var repo = App.Session.RepoRoot;
        if (string.IsNullOrWhiteSpace(repo))
            return null;
        var path = Path.Combine(repo, SetupGuideRelativePath);
        return File.Exists(path) ? path : null;
    }

    private static string LoadSetupGuideText()
    {
        var path = ResolveSetupGuidePath();
        if (path is null)
            return string.Empty;
        try
        {
            return File.ReadAllText(path, Encoding.UTF8);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ExtractGuideSection(string fullMarkdown, string sectionId)
    {
        if (string.IsNullOrEmpty(fullMarkdown))
            return string.Empty;

        var start = $"<!-- SECTION:{sectionId} -->";
        var end = $"<!-- /SECTION:{sectionId} -->";
        var i = fullMarkdown.IndexOf(start, StringComparison.Ordinal);
        if (i < 0)
            return string.Empty;
        i += start.Length;
        var j = fullMarkdown.IndexOf(end, i, StringComparison.Ordinal);
        if (j < 0)
            j = fullMarkdown.Length;

        var slice = fullMarkdown[i..j].Trim();
        // Light cleanup so the in-app reader is plain text friendly.
        slice = Regex.Replace(slice, @"^#+\s*", "", RegexOptions.Multiline);
        slice = Regex.Replace(slice, @"\|[^\r\n]*\|", m =>
        {
            var cells = m.Value.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (cells.Length == 0) return string.Empty;
            if (cells.All(c => c.All(ch => ch is '-' or ':' or ' '))) return string.Empty;
            return string.Join(" — ", cells);
        });
        slice = Regex.Replace(slice, @"\*\*([^*]+)\*\*", "$1");
        slice = Regex.Replace(slice, @"^\|[-: |]+\|\s*$", "", RegexOptions.Multiline);
        slice = Regex.Replace(slice, @"\n{3,}", "\n\n");
        return slice.Trim();
    }

    private void OpenFullGuideButton_OnClick(object sender, RoutedEventArgs e) => OpenSetupGuideFile();

    private static void OpenSetupGuideFile()
    {
        var path = ResolveSetupGuidePath();
        if (path is null)
        {
            MessageBox.Show(
                $"Could not find {SetupGuideRelativePath}. Configure the repo root on the Dashboard.",
                "NextGPU", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "NextGPU", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BuildStatus()
    {
        ActionPageTools.AddPowerShellButton(StatusPanel, "Refresh status",
            @"scripts\runtime\Invoke-PreSessionVerify.ps1", "-StatusOnly", keepConsoleOpen: true,
            helpText: "Runs pre-session checks and writes last-result.json.");
        ActionPageTools.AddOpenLogsButton(StatusPanel, "Open security logs", "security-service-paths.log");
        AddAction(StatusPanel, "Update chips", "Read Sunshine / UAC / verify status from local files.",
            (_, _) => RefreshChips());

        AddConfirmed(StatusPanel, "Backup — arm always-on security rollback",
            @"scripts\runtime\Register-NextGpuSecurityRollbackTask.ps1", "-Action Register -DelayMinutes 5 -RepeatMinutes 30",
            "Arm ALWAYS-ON break-glass task nextGPU-SecurityRollbackBoot as NT AUTHORITY\\SYSTEM?\n\n" +
            "While registered it keeps running:\n" +
            "- Every boot, after 5 minutes\n" +
            "- Every 30 minutes\n" +
            "- Restart up to 5 times if a run fails\n\n" +
            "Each run rolls back ALL Security-tab harden:\n" +
            "Host: RDP, deny-logon, Sunshine/service path ACL, UAC\n" +
            "Steam: session AppID, library/profile ACL\n" +
            "App control: AppLocker, CLM, NextGPU IFEO\n" +
            "Verify: EndSession pending + verify last-result\n" +
            "(Keeps accounts, NextGPUService, rotated passwords.)\n\n" +
            "SYSTEM is not Admin / not your RDP user. Arm BEFORE harden; Unregister when OK.",
            "SYSTEM always-on rollback covering Security tabs 1-4. Scripts in ProgramData.");
        ActionPageTools.AddPowerShellButton(StatusPanel, "Backup — status",
            @"scripts\runtime\Register-NextGpuSecurityRollbackTask.ps1", "-Action Status", keepConsoleOpen: true,
            helpText: "Show Enabled state, SYSTEM principal, last/next run, triggers.");
        AddConfirmed(StatusPanel, "Backup — unregister (stop always-on)",
            @"scripts\runtime\Register-NextGpuSecurityRollbackTask.ps1", "-Action Unregister",
            "Remove nextGPU-SecurityRollbackBoot so rollback NO LONGER runs on boot/interval?",
            "Stops the always-on break-glass schedule after harden is stable and RDP still works.");
        AddConfirmed(StatusPanel, "Backup — run rollback now (as SYSTEM)",
            @"scripts\runtime\Register-NextGpuSecurityRollbackTask.ps1", "-Action RunNow",
            "Start nextGPU-SecurityRollbackBoot now as SYSTEM?\n\n" +
            "Re-enables the task if it was Disabled, then Start-ScheduledTask (machine account — not your RDP user).\n" +
            "Arm Backup first if the task is missing.",
            "Demand-start the SYSTEM task; does not run under the interactive Admin token.");
        ActionPageTools.AddOpenLogsButton(StatusPanel, "Open rollback log", "security-rollback.log");
    }

    private void BuildAccounts()
    {
        AddAction(AccountsPanel, "1.1 Setup NextGPU-Admin",
            "Create the local Admin account and store admincred.dat (password dialog).",
            (_, _) =>
            {
                NextGpuAdminSetupDialog.Show(Window.GetWindow(this));
                RefreshChips();
            });
        ActionPageTools.AddPowerShellButton(AccountsPanel, "1.2 Create nextGPU-steam",
            @"scripts\runtime\Install-NextGpuSteamUser.ps1", "", keepConsoleOpen: true,
            helpText: "Local non-admin Steam identity; password stored in steam-user.cred.");
        ActionPageTools.AddPowerShellButton(AccountsPanel, "1.3 Create / repair nextGPU (renter)",
            @"scripts\provisioning\Ensure-NextGpuRestrictedGroup.ps1", "", keepConsoleOpen: true,
            helpText: "Create nextGPU if missing (no password), add to Users + NextGPURestricted.");
    }

    private void BuildService()
    {
        RefreshServiceStatus();
        ActionPageTools.AddPrimaryPowerShellButton(ServicePanel, "1.4 Install / re-register NextGPUService",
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
        ActionPageTools.AddPowerShellButton(HostPanel, "1.5 Lock Sunshine (ACL)",
            @"scripts\runtime\Lock-SunshineSecurity.ps1", "-AclOnly", keepConsoleOpen: true,
            helpText: "Admin+SYSTEM only on Sunshine config and install roots.");
        AddConfirmed(HostPanel, "1.6 Rotate Sunshine Web UI password",
            @"scripts\runtime\Lock-SunshineSecurity.ps1", "-RotateCredentials",
            "Generate a new unique Sunshine Web UI password on this host?",
            "Stores the new Web UI secret under ProgramData (DPAPI).");
        ActionPageTools.AddPowerShellButton(HostPanel, "1.7 Lock service paths",
            @"scripts\runtime\Lock-NextGpuServicePaths.ps1", "", keepConsoleOpen: true,
            helpText: "Users get Read+Execute on NextGPU and Sunshine folders, not Modify.");
        ActionPageTools.AddPowerShellButton(HostPanel, "1.8 Apply rental UAC policy",
            @"scripts\runtime\Set-NextGpuRentalUacPolicy.ps1", "-Action Apply", keepConsoleOpen: true,
            helpText: "ConsentPromptBehaviorUser=0 so the renter cannot drive an Admin UAC prompt.");
        AddConfirmed(HostPanel, "1.9 Rotate per-host Admin secret",
            @"scripts\runtime\New-NextGpuPerHostAdminSecret.ps1", "-Rotate",
            "Replace the NextGPU-Admin password on this machine? Steam/service elevate will use the new secret.",
            "Writes admincred.dat (DPAPI LocalMachine) and updates the local Admin account if present.");
        ActionPageTools.AddPowerShellButton(HostPanel, "1.10 Check secret locations",
            @"scripts\runtime\Test-NextGpuSecretLocations.ps1", "", keepConsoleOpen: true,
            helpText: "Fails if admincred is missing or secrets sit under user-writable folders.");
        ActionPageTools.AddPowerShellButton(HostPanel, "1.10b Set repo-root.txt (Sunshine/steam runtime)",
            @"scripts\runtime\Set-NextGpuRepoRoot.ps1", "", keepConsoleOpen: true,
            helpText: "Writes %ProgramData%\\nextGPU\\repo-root.txt so launchGame can find Start-NextGpuSteamClient.ps1.");
        AddConfirmed(HostPanel, "1.11 Hide NextGPU-Admin & nextGPU-steam on lock screen",
            @"scripts\runtime\Set-NextGpuDenyInteractiveLogon.ps1", "-Apply",
            "Hide NextGPU-Admin, nextGPU-steam, and NextGPU-Authority from the lock/sign-in screen?\n\nRemoves SeDenyInteractiveLogonRight and SeDenyRemoteInteractiveLogonRight on NextGPU-Admin so service elevate / prereqs (CreateProcessWithLogonW) keep working and RDP as NextGPU-Admin stays allowed.\nRequires another Administrators account (e.g. NextGPU-Authority).",
            "SpecialAccounts\\UserList=0 for NextGPU-Admin, nextGPU-steam, and NextGPU-Authority. NextGPU-Admin is not denied interactive logon or RDP.");
        ActionPageTools.AddPowerShellButton(HostPanel, "1.11b Clear RDP deny & unhide lock-screen users (recovery)",
            @"scripts\runtime\Set-NextGpuDenyInteractiveLogon.ps1", "-Clear", keepConsoleOpen: true,
            helpText: "Clears deny-interactive/deny-RDP lists, unhides SpecialAccounts\\UserList, and restores Administrators + Remote Desktop Users RDP allow.");
        ActionPageTools.AddPowerShellButton(HostPanel, "1.11c Show lock-screen / RDP / shutdown status",
            @"scripts\runtime\Set-NextGpuDenyInteractiveLogon.ps1", "-StatusOnly", keepConsoleOpen: true,
            helpText: "Prints USER_RIGHTS, SpecialAccounts\\UserList hidden users, and ShutdownWithoutLogon lock-screen power policy.");
    }

    private void BuildSteam()
    {
        ActionPageTools.AddPowerShellButton(SteamPanel, "2.1 Create nextGPU-steam",
            @"scripts\runtime\Install-NextGpuSteamUser.ps1", "", keepConsoleOpen: true,
            helpText: "Local non-admin Steam identity; password stored in steam-user.cred.");
        ActionPageTools.AddPowerShellButton(SteamPanel, "2.2 Grant Steam library ACL & deny nextGPU on all disks",
            @"scripts\runtime\Grant-SteamLibrarySteamUserAcl.ps1", "-IncludeAdmin", keepConsoleOpen: true,
            helpText: "Same Steam library ACL previously used for NextGPU-Admin, applied to the NextGPUSteam group that nextGPU-steam belongs to: Modify on the Steam client and steamapps, Full Control on each game folder, deny create on common, deny write on libraryfolders.vdf. The group SID stays the same when nextGPU-steam is recreated. Also deny nextGPU full access on all non-system disks, other user profiles, and custom C:\\ folders (keeps C:\\Users\\nextGPU and OS paths).");
        ActionPageTools.AddPowerShellButton(SteamPanel, "2.3 Update ACL for new games",
            @"scripts\runtime\Grant-SteamLibrarySteamUserAcl.ps1", "-IncludeAdmin -UpdateNewGames", keepConsoleOpen: true,
            helpText: "Ops only. After installing a new Steam title, re-apply the NextGPUSteam library ACL so each current game folder gets Full Control. Does not change the nextGPU disk deny from 2.2. Safe to run again.");
        ActionPageTools.AddPowerShellButton(SteamPanel, "2.4 Start Steam as nextGPU-steam",
            @"scripts\runtime\Start-NextGpuSteamClient.ps1", "", keepConsoleOpen: true,
            helpText: "Uses the DPAPI steam-user secret. Does not elevate Steam.");
        ActionPageTools.AddPowerShellButton(SteamPanel, "2.5 Show session AppID",
            @"scripts\runtime\Set-NextGpuSessionAppId.ps1", "-Status", keepConsoleOpen: true,
            helpText: "Reads %ProgramData%\\nextGPU\\session-appid.txt.");
        ActionPageTools.AddPowerShellButton(SteamPanel, "2.6 Clear session AppID",
            @"scripts\runtime\Set-NextGpuSessionAppId.ps1", "-Clear", keepConsoleOpen: true,
            helpText: "Unbinds the rental AppID gate.");
        ActionPageTools.AddPowerShellButton(SteamPanel, "2.7 Ensure Steam game prereqs (Admin)",
            @"scripts\runtime\Ensure-NextGpuGamePrereqs.ps1", "", keepConsoleOpen: true,
            helpText: "Pipe ensure-game-prereqs for -AppId / -InstallDirectory before Steam Play. Sets HasRunKey; skips Firewall. Log: %ProgramData%\\nextGPU\\logs\\game-prereqs.log");
        AddConfirmed(SteamPanel, "2.8 Register IFEO from allowlist (non-Steam @ADMIN)",
            @"scripts\runtime\Sync-NextGpuGameIfeoFromAllowlist.ps1", "-Apply",
            "Register HKLM IFEO for non-Steam @ADMIN game EXEs only?\n\nSteam titles are skipped (early ensure-game-prereqs + normal nextGPU-steam Play).\nStale Steam IFEO keys are cleared.\nAnti-cheat may reject Debugger — test per title.\nOps only (Authority).",
            "Syncs IFEO from resolved-appids.txt non-Steam @ADMIN EXEs. Skips Steam / steam.exe -applaunch.");
        ActionPageTools.AddPowerShellButton(SteamPanel, "2.8b Show IFEO + allowlist status",
            @"scripts\runtime\Sync-NextGpuGameIfeoFromAllowlist.ps1", "-Status", keepConsoleOpen: true,
            helpText: "Lists non-Steam @ADMIN candidates and current NextGPU IFEO Debugger keys.");
        AddConfirmed(SteamPanel, "2.8c Clear all NextGPU IFEO entries",
            @"scripts\runtime\Sync-NextGpuGameIfeoFromAllowlist.ps1", "-Clear",
            "Remove all HKLM IFEO Debugger entries that point at NextGPU.Launcher / --play-elevated?",
            "Break-glass / anti-cheat exception cleanup. Same family as Security rollback IFEO wipe.");
    }

    private void BuildAppControl()
    {
        ActionPageTools.AddPowerShellButton(AppControlPanel, "3.1 Enable AppID services",
            @"scripts\appcontrol\Enable-NextGpuAppControlServices.ps1", "", keepConsoleOpen: true,
            helpText: "Starts Application Identity for AppLocker / Managed Installer.");
        ActionPageTools.AddPowerShellButton(AppControlPanel, "3.2 AppLocker paths (Audit)",
            @"scripts\appcontrol\Apply-NextGpuAppControl.ps1", "-Profile UserPaths -Enforcement Audit", keepConsoleOpen: true,
            helpText: "Deny exact nextGPU. Allow=* for all Administrators; NextGPU-Admin excluded from ops shells.");
        ActionPageTools.AddPowerShellButton(AppControlPanel, "3.3 LOLBin deny (Audit)",
            @"scripts\appcontrol\Apply-NextGpuAppControl.ps1", "-Profile LolBin -Enforcement Audit", keepConsoleOpen: true,
            helpText: "LOLBin Deny for exact user nextGPU only.");
        AddConfirmed(AppControlPanel, "3.4 Shell deny cmd/powershell (Audit)",
            @"scripts\appcontrol\Apply-NextGpuAppControl.ps1", "-Profile Shell -Enforcement Audit",
            "Audit shell deny for nextGPU + exclude NextGPU-Admin shells? Other Administrators stay allowed.",
            "Allow=all Administrators; Deny shells for nextGPU and NextGPU-Admin only.");
        ActionPageTools.AddPowerShellButton(AppControlPanel, "3.5 Enable PowerShell CLM for nextGPU",
            @"scripts\appcontrol\Enable-NextGpuConstrainedLanguage.ps1", "", keepConsoleOpen: true,
            helpText: "CLM for nextGPU hive only. Refuses Authority/Admin.");
        AddConfirmed(AppControlPanel, "3.6 AppLocker paths (Enforce)",
            @"scripts\appcontrol\Apply-NextGpuAppControl.ps1", "-Profile UserPaths -Enforcement Enforce",
            "Enforce path execute-deny for nextGPU? All Administrators (e.g. renamed Authority) keep Allow=* except NextGPU-Admin shells.",
            "Allow=Administrators group; Deny=nextGPU; NextGPU-Admin shell tools Denied.");
        AddConfirmed(AppControlPanel, "3.7 Shell deny (Enforce)",
            @"scripts\appcontrol\Apply-NextGpuAppControl.ps1", "-Profile Shell -Enforcement Enforce",
            "ENFORCE shell deny? Log on as any Administrator except NextGPU-Admin (e.g. Authority), then confirm powershell still opens.",
            "Test Audit first. NextGPU-Admin has no interactive logon and shell Deny.");
        ActionPageTools.AddPowerShellButton(AppControlPanel, "Clear AppLocker (emergency)",
            @"scripts\appcontrol\Clear-NextGpuAppControl.ps1", "", keepConsoleOpen: true,
            helpText: "Set Exe/Script AppLocker to NotConfigured. Use if Enforce locked a session.");
    }

    private void BuildVerify()
    {
        ActionPageTools.AddPowerShellButton(VerifyPanel, "4.1 Run pre-session verify",
            @"scripts\runtime\Invoke-PreSessionVerify.ps1", "", keepConsoleOpen: true,
            helpText: "Fail means do not admit the rental.");
        ActionPageTools.AddPowerShellButton(VerifyPanel, "4.2 Refresh verify baseline",
            @"scripts\runtime\Invoke-PreSessionVerify.ps1", "-RefreshBaseline", keepConsoleOpen: true,
            helpText: "After a known Steam update, rewrite baseline fingerprints.");
        AddConfirmed(VerifyPanel, "4.3 Queue EndSession recreate (3 users)",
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
