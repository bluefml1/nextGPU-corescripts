using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NextGPU.App;

namespace NextGPU.App.Pages;

public partial class GetStartedPage : Page
{
    private sealed record StepItem(
        string Number,
        string Title,
        string Description,
        string PrimaryLabel,
        Action PrimaryAction,
        string? SecondaryLabel = null,
        Action? SecondaryAction = null,
        IReadOnlyList<(string Label, Action Action)>? NumberedActions = null);
    private sealed record TroubleItem(
        string Problem,
        string Fix,
        string ActionLabel,
        Action Action);

    public GetStartedPage()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            BuildSteps();
            BuildTroubleshooting();
        };
    }

    private void BuildSteps()
    {
        StepsPanel.Children.Clear();
        foreach (var step in CreateSteps())
        {
            StepsPanel.Children.Add(CreateStepCard(step));
        }
    }

    private IEnumerable<StepItem> CreateSteps()
    {
        return new[]
        {
            new StepItem(
                "01",
                "Validate Environment",
                "Confirm repo layout and required scripts before provisioning.",
                "Run Layout Test",
                () => RunCapture(@"scripts\maintenance\Test-NextGpuLayout.ps1", ""),
                "Open Settings",
                () => NavigateTo(new SettingsPage())),
            new StepItem(
                "02",
                "Disk Prep",
                "Run CHKDSK repair, then shrink a drive and extend existing Z: (or create a new data volume) before sync.",
                "Open Disk Management",
                () => NavigateTo(new DiskManagementPage()),
                "Run CHKDSK Repair",
                () => RunPowerShell(@"scripts\maintenance\Run-ChkDsk-Repair.ps1", "", keepConsoleOpen: true)),
            new StepItem(
                "03",
                "Sync Official Game Data",
                "Install rclone dependencies, verify remote access, then fetch official S3 data with logs/speed/ETA.",
                "Sync Game/Apps",
                () => RunBatch(@"scripts\maintenance\sync-games-apps-official.bat", keepConsoleOpen: true),
                "Open User Experience",
                () => NavigateTo(new UserExperiencePage())),
            new StepItem(
                "04",
                "Provision Full Host",
                "Run the complete NextGPU provisioning flow (services, tasks, Sunshine/Moonlight/tunnel integration).",
                "Run RegisterMachine",
                () => RegisterMachineLauncher.RunWithForm(Window.GetWindow(this), keepConsoleOpen: true),
                "Open Provisioning Logs",
                () => NavigateLogs("sunshine-bind.log")),
            new StepItem(
                "05",
                "Per-User S3 Storage (U:)",
                "After RegisterMachine. One-click setup installs rclone/WinFsp and registers logon auto-mount (U: ~22s after nextGPU sign-in). Open User Storage page for Sync after script updates or nextGPU recreate.",
                "One-Click S3 Setup",
                () => RunBatch(@"scripts\runtime\User-Storage.bat", keepConsoleOpen: true, arguments: "Setup"),
                "Open User Storage Page",
                () => NavigateTo(new UserStoragePage())),
            new StepItem(
                "06",
                "Implement PlayNite",
                "Run after RegisterMachine (Sunshine must exist). Requires 7-Zip or WinRAR, Steam/Epic games on disk, and optional Everything + config\\playnite\\desktop-apps.allowlist.json. Installs portable PlayNite, imports libraries, exports to Sunshine, installs PlayNiteWatcher, and pushes Moonlight games to AWS from domain.txt.",
                "Open PlayNite Tab",
                () => NavigateTo(new PlaynitePage()),
                NumberedActions: new List<(string Label, Action Action)>
                {
                    ("1. Run Playnite Setup", (Action)(() => RunBatch(@"PlayNiteWatcher\Setup-PlayniteSteam.bat", keepConsoleOpen: true))),
                    ("2. Setup Games & Apps", (Action)(() => NavigateTo(new SetupGamesAppsPage()))),
                    ("3. Host admin / Clean Session", (Action)(() => NavigateTo(new BypassPage()))),
                    ("4. NextGPU Service / Companions", (Action)(() => NavigateTo(new NextGPUServicePage())))
                }),
            new StepItem(
                "07",
                "Verify Host Is Ready",
                "Run a full production readiness check across: (1) machine identity & status, (2) cloudflared / moonlight-web / NextGPUService / Sunshine, (3) Sunshine + Moonlight pairing credentials, (4) VDD / VAD / Client Mic drivers, (5) Sunshine scripts & scheduled tasks, (6) rental accounts, (7) Sunshine apps.json & wallpaper.",
                "Verify Machine Ready for Prod",
                () => RunCapture(@"scripts\runtime\Test-HostProdReadiness.ps1", "", "Production Readiness Verification"),
                "Open Logs Page",
                () => NavigateTo(new LogsPage()))
        };
    }

    private void BuildTroubleshooting()
    {
        TroubleshootingPanel.Children.Clear();
        foreach (var item in CreateTroubleshootingItems())
        {
            TroubleshootingPanel.Children.Add(CreateTroubleshootingCard(item));
        }
    }

    private IEnumerable<TroubleItem> CreateTroubleshootingItems()
    {
        return new[]
        {
            new TroubleItem(
                "Black screen in Moonlight/session stream",
                "Usually display stack is not fully ready yet. Start Sunshine in user session, then run API restart/display refresh, and re-apply wallpaper after display ready.",
                "Open Sunshine Page",
                () => NavigateTo(new SunshinePage())),
            new TroubleItem(
                "VDD virtual display not detected",
                "Reinstall VDD driver, then run display device probe and verify Sunshine output binding matches detected display device ID.",
                "Open VDD-VAD Page",
                () => NavigateTo(new VddVadPage())),
            new TroubleItem(
                "VAD virtual audio not detected / no stream audio",
                "Reinstall VAD package and validate Windows playback device selection. Re-run full host provisioning if audio services are incomplete.",
                "Install VDD/VAD",
                () => RunBatch(@"scripts\drivers\InstallVDD-VAD.bat")),
            new TroubleItem(
                "rclone/WinFsp install shows warning even after success",
                "winget can return non-zero exit while package is already installed. Continue if tools are detected, then rerun sync.",
                "Run Sync Again",
                () => RunBatch(@"scripts\maintenance\sync-games-apps-official.bat", keepConsoleOpen: true)),
            new TroubleItem(
                "Remote preflight fails but S3 items are listed",
                "This is now treated as warning when output is present. Verify credentials and bucket name if listing is empty.",
                "Open Sync Logs",
                () => NavigateTo(new LogsPage())),
            new TroubleItem(
                "Wallpaper is cropped or desktop icons still visible",
                "Re-apply wallpaper policy and run verification. For Moonlight/VDD cases, start Sunshine in-session so delayed wallpaper apply can run.",
                "Run Wallpaper Verification",
                () => RunCapture(@"scripts\desktop\Test-WallpaperPolicy.ps1", "", "Wallpaper Verification")),
            new TroubleItem(
                "Sunshine API restart/TLS error",
                "Use the in-session launcher and API restart helper; self-signed localhost TLS can cause false failures in raw curl calls.",
                "Start Sunshine In-Session",
                () => RunPowerShell(@"scripts\provisioning\Start-Sunshine-InSession.ps1", "", keepConsoleOpen: true)),
            new TroubleItem(
                "Cannot shrink partition during disk prep",
                "Disable hibernation/pagefile/restore points, reboot, and retry partition creation from Disk Management page.",
                "Open Disk Management",
                () => NavigateTo(new DiskManagementPage())),
            new TroubleItem(
                "PlayNite desktop import added 0",
                "Everything IPC failed, drive not indexed, or allowlist missing. Start Everything, use PlayNite tab allowlist tools, then Import Desktop Apps or re-run setup.",
                "Open PlayNite Tab",
                () => NavigateTo(new PlaynitePage())),
            new TroubleItem(
                "PlayNite Sunshine export empty",
                "library\\games.db may be empty or stale. Run library update after Steam/Epic games are on disk, then Export to Sunshine from the PlayNite tab.",
                "Open PlayNite Tab",
                () => NavigateTo(new PlaynitePage())),
            new TroubleItem(
                "Moonlight stream does not auto-close after game exit",
                "PlayNiteWatcher prep-cmd or eventLogs.ps1 may be missing. Use Verify PlayNite Status on the PlayNite tab, then Install PlayNiteWatcher.",
                "Open PlayNite Tab",
                () => NavigateTo(new PlaynitePage())),
            new TroubleItem(
                "U: tenant storage missing (Admin RDP + Moonlight)",
                "Open User Storage page: Diagnose & fix (ACL + WinFsp + checkDomain), then Mount U: for Moonlight. If WinFsp missing, run Setup User Storage again (installs without reboot).",
                "User Storage Tools",
                () => NavigateTo(new UserStoragePage())),
            new TroubleItem(
                "checkDomain API failed in troubleshoot",
                "API needs GET+JSON body (fixed in latest UserStorageCommon.ps1). Test with curl or Diagnose button on User Storage page.",
                "Diagnose & fix",
                () => NavigateTo(new UserStoragePage()))
        };
    }

    private UIElement CreateStepCard(StepItem step)
    {
        var border = new Border
        {
            Style = (Style)FindResource("CardBorder"),
            Margin = new Thickness(0, 0, 12, 12),
            MinHeight = 200
        };

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = $"STEP {step.Number}",
            Foreground = (Brush)FindResource("LinkAccentBrush"),
            FontWeight = FontWeights.Bold,
            FontSize = 11
        });
        stack.Children.Add(new TextBlock
        {
            Text = step.Title,
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 6),
            TextWrapping = TextWrapping.Wrap
        });
        stack.Children.Add(new TextBlock
        {
            Text = step.Description,
            Foreground = (Brush)FindResource("SecondaryTextBrush"),
            Margin = new Thickness(0, 0, 0, 12),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 20
        });

        var buttonRow = new StackPanel();

        if (step.NumberedActions is not null)
        {
            for (var i = 0; i < step.NumberedActions.Count; i++)
            {
                var (label, action) = step.NumberedActions[i];
                var numBtn = new Button
                {
                    Content = label,
                    Style = (Style)FindResource(i == 0 ? "PrimaryButton" : "SecondaryButton"),
                    Margin = new Thickness(0, 0, 0, 8)
                };
                numBtn.Click += (_, _) => action();
                UiLayoutHelper.AddStretchedAction(buttonRow, numBtn);
            }
        }
        else
        {
            var primary = new Button
            {
                Content = step.PrimaryLabel,
                Style = (Style)FindResource("PrimaryButton")
            };
            primary.Click += (_, _) => step.PrimaryAction();
            UiLayoutHelper.AddStretchedAction(buttonRow, primary);

            if (step.SecondaryLabel is not null && step.SecondaryAction is not null)
            {
                var sec = new Button
                {
                    Content = step.SecondaryLabel,
                    Style = (Style)FindResource("SecondaryButton")
                };
                sec.Click += (_, _) => step.SecondaryAction();
                UiLayoutHelper.AddStretchedAction(buttonRow, sec);
            }
        }

        stack.Children.Add(buttonRow);
        border.Child = stack;
        return border;
    }

    private UIElement CreateTroubleshootingCard(TroubleItem item)
    {
        var border = new Border
        {
            Style = (Style)FindResource("CardBorder"),
            Margin = new Thickness(0, 0, 0, 12)
        };

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = item.Problem,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        stack.Children.Add(new TextBlock
        {
            Text = item.Fix,
            Foreground = (Brush)FindResource("SecondaryTextBrush"),
            Margin = new Thickness(0, 6, 0, 10),
            TextWrapping = TextWrapping.Wrap
        });

        var actionButton = new Button
        {
            Content = item.ActionLabel,
            Style = (Style)FindResource("SecondaryButton"),
            HorizontalAlignment = HorizontalAlignment.Left,
            MinWidth = 200
        };
        actionButton.Click += (_, _) => item.Action();
        stack.Children.Add(actionButton);

        border.Child = stack;
        return border;
    }

    private void NavigateTo(Page page)
    {
        if (Application.Current.MainWindow is MainWindow mw)
            mw.NavigateTo(page);
    }

    private void NavigateLogs(string? preferred = null)
    {
        if (Application.Current.MainWindow is MainWindow mw)
            mw.NavigateToLogs(preferred);
    }

    private void OpenPlayNiteWatcherFolder()
    {
        if (string.IsNullOrWhiteSpace(App.Session.RepoRoot))
        {
            MessageBox.Show("Repo not configured.", "NextGPU");
            return;
        }

        var folder = Path.Combine(App.Session.RepoRoot, "PlayNiteWatcher");
        if (!Directory.Exists(folder))
        {
            MessageBox.Show($"Folder not found:\n{folder}", "NextGPU", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        OpenFolderInExplorer(folder);
    }

    private static void OpenUserStorageLogsFolder()
    {
        var folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "nextGPU", "logs");
        if (!Directory.Exists(folder))
        {
            try
            {
                Directory.CreateDirectory(folder);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open storage logs folder:\n{folder}\n{ex.Message}",
                    "NextGPU", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        OpenFolderInExplorer(folder);
    }

    private static void OpenFolderInExplorer(string folder)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = folder,
            UseShellExecute = true
        });
    }

    private void RunBatch(string relativePath, bool keepConsoleOpen = false, string? arguments = null)
    {
        if (App.Session.Scripts is null)
        {
            MessageBox.Show("Repo not configured.", "NextGPU");
            return;
        }
        var r = App.Session.Scripts.RunBatchRelative(relativePath, elevated: true, arguments: arguments, keepConsoleOpen: keepConsoleOpen);
        ShowResult(r);
    }

    private void RunPowerShell(string relativePath, string args, bool keepConsoleOpen = false)
    {
        if (App.Session.Scripts is null)
        {
            MessageBox.Show("Repo not configured.", "NextGPU");
            return;
        }
        var r = App.Session.Scripts.RunPowerShellRelative(relativePath, args, elevated: true, keepConsoleOpen: keepConsoleOpen);
        ShowResult(r);
    }

    private async void RunCapture(string relativePath, string args, string title = "Verification Results")
    {
        if (App.Session.Scripts is null)
        {
            MessageBox.Show("Repo not configured.", "NextGPU");
            return;
        }

        var scripts = App.Session.Scripts;
        var prevCursor = Mouse.OverrideCursor;
        Mouse.OverrideCursor = Cursors.Wait;
        (bool Success, string Message) result;
        try
        {
            result = await Task.Run(() => scripts.RunPowerShellCapture(relativePath, args));
        }
        finally
        {
            Mouse.OverrideCursor = prevCursor;
        }

        ShowCaptureResultsDialog(title, result.Success, result.Message);
    }

    private void ShowCaptureResultsDialog(string title, bool success, string output)
    {
        var text = string.IsNullOrWhiteSpace(output) ? "(no output)" : output;
        var lines = text.Replace("\r\n", "\n").Split('\n');

        int okCount = 0, warnCount = 0, failCount = 0;
        var outputPanel = new StackPanel { Margin = new Thickness(12) };

        var okBrush = (Brush)FindResource("OkBrush");
        var warnBrush = (Brush)FindResource("WarnBrush");
        var errBrush = (Brush)FindResource("ErrBrush");
        var accentBrush = (Brush)FindResource("AccentBrush");
        var defaultBrush = new SolidColorBrush(Color.FromRgb(220, 224, 232));

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.TrimStart();
            Brush lineBrush = defaultBrush;
            FontWeight weight = FontWeights.Normal;
            var margin = new Thickness(0, 1, 0, 1);

            if (trimmed.StartsWith("[OK]", StringComparison.OrdinalIgnoreCase))
            {
                okCount++;
                lineBrush = okBrush;
            }
            else if (trimmed.StartsWith("[WARN]", StringComparison.OrdinalIgnoreCase))
            {
                warnCount++;
                lineBrush = warnBrush;
            }
            else if (trimmed.StartsWith("[FAIL]", StringComparison.OrdinalIgnoreCase))
            {
                failCount++;
                lineBrush = errBrush;
                weight = FontWeights.SemiBold;
            }
            else if (trimmed.StartsWith("===", StringComparison.Ordinal))
            {
                lineBrush = accentBrush;
                weight = FontWeights.SemiBold;
                margin = new Thickness(0, 8, 0, 2);
            }

            outputPanel.Children.Add(new TextBlock
            {
                Text = rawLine,
                Foreground = lineBrush,
                FontWeight = weight,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = margin
            });
        }

        string statusText;
        Brush statusBrush;
        if (failCount > 0 || !success)
        {
            statusText = $"Issues found — {okCount} OK, {warnCount} Warn, {failCount} Fail";
            statusBrush = errBrush;
        }
        else if (warnCount > 0)
        {
            statusText = $"Passed with warnings — {okCount} OK, {warnCount} Warn";
            statusBrush = warnBrush;
        }
        else
        {
            statusText = okCount > 0 ? $"All checks passed — {okCount} OK" : "Completed";
            statusBrush = okBrush;
        }

        var dlg = new Window
        {
            Title = title,
            Width = 760,
            Height = 520,
            MinWidth = 480,
            MinHeight = 320,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            Background = (Brush)FindResource("BgBrush")
        };

        var root = new Grid { Margin = new Thickness(16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White
        });
        header.Children.Add(new TextBlock
        {
            Text = statusText,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = statusBrush,
            Margin = new Thickness(0, 4, 0, 0)
        });
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var scrollBorder = new Border
        {
            Background = (Brush)FindResource("CardBrush"),
            CornerRadius = new CornerRadius(6),
            Child = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = outputPanel
            }
        };
        Grid.SetRow(scrollBorder, 1);
        root.Children.Add(scrollBorder);

        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };

        var copyBtn = new Button
        {
            Content = "Copy Output",
            Style = (Style)FindResource("GhostButton"),
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 8, 0)
        };
        copyBtn.Click += async (_, _) =>
        {
            try
            {
                Clipboard.SetText(text);
                copyBtn.Content = "Copied!";
                await Task.Delay(1500);
                copyBtn.Content = "Copy Output";
            }
            catch { }
        };

        var closeBtn = new Button
        {
            Content = "Close",
            Style = (Style)FindResource("PrimaryButton"),
            Padding = new Thickness(18, 6, 18, 6),
            IsDefault = true,
            IsCancel = true
        };
        closeBtn.Click += (_, _) => dlg.Close();

        buttonRow.Children.Add(copyBtn);
        buttonRow.Children.Add(closeBtn);
        Grid.SetRow(buttonRow, 2);
        root.Children.Add(buttonRow);

        dlg.Content = root;
        dlg.ShowDialog();
    }

    private static void ShowResult((bool Success, string Message) result)
    {
        MessageBox.Show(result.Message, "NextGPU", MessageBoxButton.OK,
            result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }
}
