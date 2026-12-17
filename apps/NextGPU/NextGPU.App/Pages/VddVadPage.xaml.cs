using System;
using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NextGPU.App.Pages;

public partial class VddVadPage : Page
{
    public VddVadPage()
    {
        InitializeComponent();
        Loaded += (_, _) => BuildButtons();
    }

    private void BuildButtons()
    {
        VddActionsPanel.Children.Clear();
        VadActionsPanel.Children.Clear();
        MicActionsPanel.Children.Clear();

        ActionPageTools.AddBatchButton(VddActionsPanel, "Install VDD/VAD", @"scripts\drivers\InstallVDD-VAD.bat",
            helpText: "Installs Virtual Display Driver and Virtual Audio Driver (primary path).");
        ActionPageTools.AddCaptureButton(VddActionsPanel, "List Display IDs", @"scripts\provisioning\Get-DisplayDeviceId.ps1", "-ListAll -IncludeInactive");
        ActionPageTools.AddBatchButton(VddActionsPanel, "Install ViGEmBus", @"scripts\drivers\ViGEmBus.bat");
        ActionPageTools.AddOpenLogsButton(VddActionsPanel, "Open VDD-VAD.log", "VDD-VAD.log");

        ActionPageTools.AddBatchButton(VadActionsPanel, "Install VDD/VAD", @"scripts\drivers\InstallVDD-VAD.bat");
        ActionPageTools.AddPowerShellButton(VadActionsPanel, "Install VAD Fallback", @"scripts\drivers\Install-VAD-Fallback.ps1", keepConsoleOpen: true,
            tooltip: "Signed VB-CABLE when primary VirtualAudioDriver fails (e.g. Code 52).",
            helpText: "Use when VAD verify shows needsFallback / Code 52.");
        ActionPageTools.AddCaptureButton(VadActionsPanel, "WMI Support Check", @"scripts\provisioning\Ensure-WmiSupport.ps1");
        ActionPageTools.AddOpenLogsButton(VadActionsPanel, "Open VDD-VAD.log", "VDD-VAD.log");

        ActionPageTools.AddPrimaryPowerShellButton(MicActionsPanel, "Install Steam Streaming Mic",
            @"scripts\drivers\Install-SteamStreamingMic.ps1", keepConsoleOpen: true,
            tooltip: "Install Steam audio drivers and verify Microphone (Steam Streaming Microphone).",
            helpText: "Requires SteamStreamingMicrophone.inf (+ Speakers) from the Steam client folder on any drive. Does not change Sunshine game-audio sink.");
        ActionPageTools.AddPowerShellButton(MicActionsPanel, "Set Default Recording → Steam Mic",
            @"scripts\drivers\Set-ClientMicDefaultRecording.ps1", keepConsoleOpen: true,
            helpText: "Steam VAC only (not VB-Cable). Also sets 2ch/32-bit/48kHz shared format.");
        ActionPageTools.AddPowerShellButton(MicActionsPanel, "Set Steam VAC Format 48kHz/32-bit",
            @"scripts\drivers\Set-SteamVacAudioFormat.ps1", "-SetAsDefaultRecording", keepConsoleOpen: true,
            helpText: "VAC only: Speakers/Microphone (Steam Streaming Microphone) → 2 ch / 32-bit / 48000 Hz. Does not touch VB-Cable.");
        ActionPageTools.AddPowerShellButton(MicActionsPanel, "Restore Previous Recording Default",
            @"scripts\drivers\Set-ClientMicDefaultRecording.ps1", "-Restore", keepConsoleOpen: true);
        ActionPageTools.AddPowerShellButton(MicActionsPanel, "Register Client Mic logon task",
            @"scripts\tasks\Register-ClientMicLogonTask.ps1", keepConsoleOpen: true,
            helpText: "Registers nextGPU-ClientMicLogon. At nextGPU logon it sets Steam Streaming Microphone as the default recording device and 2 ch / 32-bit / 48000 Hz. Register all tasks also creates this task.");
        AddOpenSoundSettingsButton(MicActionsPanel);
    }

    private static void AddOpenSoundSettingsButton(Panel panel)
    {
        var btn = ActionPageTools.MakeButton("Open Sound settings (mmsys.cpl)",
            "Open Windows Sound control panel — check Recording → Microphone (Steam Streaming Microphone)",
            (_, _) =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "mmsys.cpl",
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, "NextGPU");
                }
            });
        if (panel is StackPanel stack)
            UiLayoutHelper.AddStretchedActionWithHelp(stack, btn,
                "Confirm level meters on Microphone (Steam Streaming Microphone) while a renter speaks.");
        else
            panel.Children.Add(btn);
    }

    private void VerifyVdd_Click(object sender, RoutedEventArgs e) =>
        RunVerify(@"scripts\drivers\Test-VddVadHostStatus.ps1", "-Scope Vdd", VddStatusBadge, VddVerifySummary, VddVerifyChecksPanel);

    private void VerifyVad_Click(object sender, RoutedEventArgs e) =>
        RunVerify(@"scripts\drivers\Test-VddVadHostStatus.ps1", "-Scope Vad", VadStatusBadge, VadVerifySummary, VadVerifyChecksPanel);

    private void VerifyMic_Click(object sender, RoutedEventArgs e) =>
        RunVerify(@"scripts\drivers\Test-SteamStreamingMic.ps1", "", MicStatusBadge, MicVerifySummary, MicVerifyChecksPanel);

    private void RunVerify(string script, string args, TextBlock badge, TextBlock summary, Panel checksPanel)
    {
        if (App.Session.Scripts is null)
        {
            MessageBox.Show("Repo not configured.", "NextGPU");
            return;
        }

        var r = App.Session.Scripts.RunPowerShellCapture(script, args);
        if (!r.Success && string.IsNullOrWhiteSpace(r.Message))
        {
            MessageBox.Show("Verify script failed.", "NextGPU");
            return;
        }

        RenderVerifyResults(r.Message, badge, summary, checksPanel);
    }

    private static string ExtractVerifyJson(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return raw;
        var start = raw.IndexOf('{');
        var end = raw.LastIndexOf('}');
        if (start >= 0 && end > start)
            return raw[start..(end + 1)];
        return raw.Trim();
    }

    private void RenderVerifyResults(string json, TextBlock badge, TextBlock summary, Panel checksPanel)
    {
        checksPanel.Children.Clear();
        try
        {
            using var doc = JsonDocument.Parse(ExtractVerifyJson(json));
            var root = doc.RootElement;
            var overall = root.TryGetProperty("overall", out var o) ? o.GetString() ?? "fail" : "fail";
            var summaryText = root.TryGetProperty("summary", out var s) ? s.GetString() : overall;

            badge.Text = overall switch
            {
                "pass" => "Status: Pass",
                "warn" => "Status: Warn",
                _ => "Status: Fail"
            };
            badge.Foreground = overall switch
            {
                "pass" => (Brush)FindResource("OkBrush"),
                "warn" => (Brush)FindResource("WarnBrush"),
                _ => (Brush)FindResource("ErrBrush")
            };
            summary.Text = summaryText ?? "";

            if (root.TryGetProperty("needsFallback", out var nf) && nf.ValueKind == JsonValueKind.True)
            {
                checksPanel.Children.Add(new TextBlock
                {
                    Text = "Recommendation: run Install VAD Fallback (VB-CABLE).",
                    Foreground = (Brush)FindResource("WarnBrush"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 8)
                });
            }

            if (!root.TryGetProperty("checks", out var checks))
                return;

            foreach (var check in checks.EnumerateArray())
            {
                var id = check.TryGetProperty("id", out var idEl) ? idEl.GetString() : "";
                var name = check.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : "";
                var ok = check.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
                var detail = check.TryGetProperty("detail", out var detEl) ? detEl.GetString() : "";
                var fixAction = check.TryGetProperty("fixAction", out var faEl) ? faEl.GetString() : "";

                var status = ok ? "Pass" : "Fail";
                var line = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 6),
                    Foreground = ok ? (Brush)FindResource("OkBrush") : (Brush)FindResource("ErrBrush"),
                    Text = $"[{status.ToUpperInvariant()}] {id} {name} — {detail}"
                };
                checksPanel.Children.Add(line);

                if (!ok && !string.IsNullOrWhiteSpace(fixAction))
                {
                    var action = fixAction!;
                    var link = new Button
                    {
                        Content = $"→ Fix: {action}",
                        Style = (Style)FindResource("GhostButton"),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Padding = new Thickness(8, 2, 8, 2),
                        Margin = new Thickness(12, 0, 0, 8),
                        Foreground = (Brush)FindResource("LinkAccentBrush")
                    };
                    link.Click += (_, _) => ExecuteFixAction(action);
                    checksPanel.Children.Add(link);
                }
            }
        }
        catch (Exception ex)
        {
            summary.Text = "Could not parse verify results.";
            checksPanel.Children.Add(new TextBlock { Text = ex.Message, TextWrapping = TextWrapping.Wrap });
        }
    }

    private void ExecuteFixAction(string fixAction)
    {
        if (App.Session.Scripts is null)
            return;

        switch (fixAction)
        {
            case "InstallVddVad":
                App.Session.Scripts.RunBatchRelative(@"scripts\drivers\InstallVDD-VAD.bat", elevated: true, keepConsoleOpen: true);
                break;
            case "InstallVadFallback":
                App.Session.Scripts.RunPowerShellRelative(@"scripts\drivers\Install-VAD-Fallback.ps1", "", elevated: true, keepConsoleOpen: true);
                break;
            case "Install-SteamStreamingMic":
            case "InstallSteamStreamingMic":
                App.Session.Scripts.RunPowerShellRelative(@"scripts\drivers\Install-SteamStreamingMic.ps1", "", elevated: true, keepConsoleOpen: true);
                break;
            case "SetDefaultRecording":
                App.Session.Scripts.RunPowerShellRelative(@"scripts\drivers\Set-ClientMicDefaultRecording.ps1", "", elevated: true, keepConsoleOpen: true);
                break;
            default:
                MessageBox.Show($"Unknown fix action: {fixAction}", "NextGPU");
                break;
        }
    }
}
