using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NextGPU.Core;

namespace NextGPU.App.Pages;

public partial class BlockUserPage : Page
{
    private const string BlockScript = @"scripts\desktop\Set-NextGpuRentalUserBlock.ps1";
    private const string PlayniteAclScript = @"PlayNiteWatcher\Apply-PlayniteSteamUserAcl.ps1";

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
        RefreshPlayniteAcl();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshStatus();

    private void RefreshPlayniteAcl_Click(object sender, RoutedEventArgs e) => RefreshPlayniteAcl();

    private void ApplyPlayniteAcl_Click(object sender, RoutedEventArgs e)
    {
        if (App.Session.Scripts is null)
        {
            MessageBox.Show("Repo not configured.", "NextGPU");
            return;
        }

        var confirm = MessageBox.Show(
            "Apply the Playnite ACL?\n\n" +
            "• nextGPU-steam gets Modify on the Playnite folder\n" +
            "• Users stay read and execute\n" +
            "• nextGPU stays blocked from writing or deleting there\n\n" +
            "nextGPU-steam must already exist. Continue?",
            "NextGPU — Playnite ACL",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
            return;

        var result = App.Session.Scripts.RunPowerShellRelative(PlayniteAclScript, "", elevated: true, keepConsoleOpen: true);
        if (!result.Success)
        {
            MessageBox.Show(result.Message, "NextGPU — error", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else
        {
            MessageBox.Show(
                "Playnite ACL apply started.\nAfter the elevated window finishes, click Refresh ACL.",
                "NextGPU",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        RefreshPlayniteAcl();
    }

    private void RefreshPlayniteAcl()
    {
        var dir = ResolvePlayniteInstallDir();
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            PlayniteAclTitle.Text = "NOT FOUND";
            PlayniteAclTitle.Foreground = (Brush)FindResource("ErrBrush");
            PlayniteAclPath.Text = "Playnite folder was not found. Run Playnite setup first.";
            PlayniteAclDetail.Text = "";
            PlayniteAclHint.Text = "The ACL is applied to the folder in PlayNiteWatcher\\PlayniteInstall.path, or C:\\Playnite.";
            return;
        }

        PlayniteAclPath.Text = dir;
        try
        {
            var info = new DirectoryInfo(dir);
            var acl = info.GetAccessControl();
            var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier));
            var lines = new List<string>();
            var steamModify = false;
            var restrictedDenyWrite = false;

            foreach (FileSystemAccessRule rule in rules)
            {
                var name = rule.IdentityReference.Value;
                try
                {
                    name = rule.IdentityReference.Translate(typeof(NTAccount)).Value;
                }
                catch (IdentityNotMappedException)
                {
                    // Keep the raw SID when the account no longer exists.
                }
                var kind = rule.AccessControlType == AccessControlType.Deny ? "DENY" : "ALLOW";
                lines.Add($"{name}  {kind}  {rule.FileSystemRights}");

                if (rule.AccessControlType == AccessControlType.Allow
                    && (name.EndsWith(@"\nextGPU-steam", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith(@"\NextGPUSteam", StringComparison.OrdinalIgnoreCase))
                    && rule.FileSystemRights.HasFlag(FileSystemRights.Modify))
                {
                    steamModify = true;
                }

                if (rule.AccessControlType == AccessControlType.Deny
                    && name.EndsWith(@"\NextGPURestricted", StringComparison.OrdinalIgnoreCase)
                    && (rule.FileSystemRights.HasFlag(FileSystemRights.Write)
                        || rule.FileSystemRights.HasFlag(FileSystemRights.Delete)))
                {
                    restrictedDenyWrite = true;
                }
            }

            PlayniteAclDetail.Text = lines.Count == 0 ? "(no ACL entries)" : string.Join(Environment.NewLine, lines);
            if (steamModify && restrictedDenyWrite)
            {
                PlayniteAclTitle.Text = "APPLIED";
                PlayniteAclTitle.Foreground = (Brush)FindResource("OkBrush");
                PlayniteAclHint.Text = "nextGPU-steam can modify Playnite. nextGPU cannot write or delete there.";
            }
            else
            {
                PlayniteAclTitle.Text = "NOT APPLIED";
                PlayniteAclTitle.Foreground = (Brush)FindResource("ErrBrush");
                PlayniteAclHint.Text = "Apply Playnite ACL after nextGPU-steam exists. Create it with Security 1.2 if it is missing.";
            }
        }
        catch (Exception ex)
        {
            PlayniteAclTitle.Text = "UNREADABLE";
            PlayniteAclTitle.Foreground = (Brush)FindResource("ErrBrush");
            PlayniteAclDetail.Text = ex.Message;
            PlayniteAclHint.Text = "Run NextGPU as Administrator to read this ACL.";
        }
    }

    private static string? ResolvePlayniteInstallDir()
    {
        var repo = App.Session.RepoRoot;
        if (!string.IsNullOrWhiteSpace(repo))
        {
            var marker = Path.Combine(repo, "PlayNiteWatcher", "PlayniteInstall.path");
            if (File.Exists(marker))
            {
                var saved = File.ReadAllText(marker).Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(saved))
                {
                    if (File.Exists(Path.Combine(saved, "Playnite.DesktopApp.exe")))
                        return saved;
                    var nested = Path.Combine(saved, "Playnite");
                    if (File.Exists(Path.Combine(nested, "Playnite.DesktopApp.exe")))
                        return nested;
                    if (Directory.Exists(saved))
                        return saved;
                }
            }
        }

        if (File.Exists(@"C:\Playnite\Playnite.DesktopApp.exe") || Directory.Exists(@"C:\Playnite"))
            return @"C:\Playnite";

        return null;
    }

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
