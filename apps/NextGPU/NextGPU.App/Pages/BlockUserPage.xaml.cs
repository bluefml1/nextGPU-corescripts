using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NextGPU.Core;

namespace NextGPU.App.Pages;

public partial class BlockUserPage : Page
{
    private const string BlockScript = @"scripts\desktop\Set-NextGpuRentalUserBlock.ps1";

    public BlockUserPage()
    {
        InitializeComponent();
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        ToolsPanel.Children.Clear();
        ActionPageTools.AddOpenExplorerButton(
            ToolsPanel,
            "Open ProgramData\\nextGPU",
            RentalUserBlockStore.ProgramDataDirectory,
            helpText: "Flag file and rental-user-block.log live here.");
        ActionPageTools.AddOpenExplorerButton(
            ToolsPanel,
            "Open block logs folder",
            Path.Combine(RentalUserBlockStore.ProgramDataDirectory, "logs"),
            helpText: "C:\\ProgramData\\nextGPU\\logs\\rental-user-block.log");
        RefreshStatus();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshStatus();

    private void RefreshStatus()
    {
        var status = RentalUserBlockStore.GetStatus();
        if (status.IsBlocked)
        {
            StatusTitle.Text = "BLOCKED";
            StatusTitle.Foreground = (Brush)FindResource("ErrBrush");
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(status.BlockedAtUtc))
                parts.Add($"Since {status.BlockedAtUtc} (UTC)");
            if (!string.IsNullOrWhiteSpace(status.Reason))
                parts.Add($"Reason: {status.Reason}");
            parts.Add($"Flag: {status.FlagPath}");
            StatusDetail.Text = string.Join("  ·  ", parts);
            ActionHint.Text = "cmd / PowerShell / Task Manager / Win+R and C: create/delete are locked. Playnite/games still work.";
            BlockBtn.IsEnabled = false;
            UnblockBtn.IsEnabled = true;
        }
        else
        {
            StatusTitle.Text = "UNBLOCKED";
            StatusTitle.Foreground = (Brush)FindResource("OkBrush");
            StatusDetail.Text = $"No rental restriction flag. Flag path: {status.FlagPath}";
            ActionHint.Text = "Block to lock shells, Task Manager, Win+R, and C: create/delete without stopping games.";
            BlockBtn.IsEnabled = true;
            UnblockBtn.IsEnabled = false;
        }
    }

    private void Block_Click(object sender, RoutedEventArgs e)
    {
        if (App.Session.Scripts is null)
        {
            MessageBox.Show("Repo not configured.", "NextGPU");
            return;
        }

        var confirm = MessageBox.Show(
            "Restrict the nextGPU rental user?\n\n" +
            "• cmd / PowerShell / script hosts will be disallowed\n" +
            "• Task Manager and Win+R (Run) will be disabled\n" +
            "• create/delete on C:\\ outside the profile will be denied\n" +
            "• Playnite and games stay launchable\n\n" +
            "Continue?",
            "NextGPU — Block Renter Surface",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
            return;

        var reason = string.IsNullOrWhiteSpace(ReasonBox.Text) ? "operator" : ReasonBox.Text.Trim();
        // Escape for PowerShell single-quoted string
        var safeReason = reason.Replace("'", "''");
        var args = $"-Block -Reason '{safeReason}'";
        var result = App.Session.Scripts.RunPowerShellRelative(BlockScript, args, elevated: true, keepConsoleOpen: false);
        if (!result.Success)
        {
            MessageBox.Show(result.Message, "NextGPU — error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else
        {
            // Ensure flag exists even if elevated script UI was cancelled after partial work
            if (!RentalUserBlockStore.IsBlocked())
                RentalUserBlockStore.SetBlocked(reason);
            MessageBox.Show(
                "Rental user restricted.\ncmd / PowerShell / Task Manager / Win+R and C: create/delete are locked.\nPlaynite and games can still launch.",
                "NextGPU",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        RefreshStatus();
    }

    private void Unblock_Click(object sender, RoutedEventArgs e)
    {
        if (App.Session.Scripts is null)
        {
            MessageBox.Show("Repo not configured.", "NextGPU");
            return;
        }

        var confirm = MessageBox.Show(
            "Unblock the nextGPU rental user and restore launches / shells?",
            "NextGPU — Unblock User",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
            return;

        var result = App.Session.Scripts.RunPowerShellRelative(BlockScript, "-Unblock", elevated: true, keepConsoleOpen: false);
        if (!result.Success)
        {
            MessageBox.Show(result.Message, "NextGPU — error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else
        {
            RentalUserBlockStore.ClearBlocked();
            MessageBox.Show("Rental user unblocked.", "NextGPU", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        RefreshStatus();
    }
}
