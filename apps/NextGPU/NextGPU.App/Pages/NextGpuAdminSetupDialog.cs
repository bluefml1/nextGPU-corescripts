using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NextGPU.App.Pages;

/// <summary>
/// Shared "Setup NextGPU-Admin" password dialog (create local Admin + store admincred.dat).
/// </summary>
internal static class NextGpuAdminSetupDialog
{
    public static bool? Show(Window? owner)
    {
        var dlg = new Window
        {
            Title = "Setup NextGPU-Admin",
            Width = 420,
            Height = 620,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            ResizeMode = ResizeMode.NoResize,
            Background = (Brush)Application.Current.FindResource("CardBrush"),
            Foreground = (Brush)Application.Current.FindResource("TextBrush")
        };

        var panel = new StackPanel { Margin = new Thickness(20) };

        var userStatusValue = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var credStatusValue = new TextBlock { VerticalAlignment = VerticalAlignment.Center };

        bool userExists = false;
        bool userIsAdmin = false;
        bool credExists = false;

        if (App.Session.Scripts is not null)
        {
            var statusR = App.Session.Scripts.RunPowerShellCapture(
                @"scripts\provisioning\Store-NextGpuAdminCredential.ps1",
                @"-StatusOnly");

            if (statusR.Success && TryParseStatus(statusR.Message, out userExists, out userIsAdmin, out credExists))
            {
            }
            else if (statusR.Success)
            {
                credExists = statusR.Message.Contains("\"CredExists\":true", StringComparison.Ordinal);
            }
        }

        if (!userExists)
        {
            userStatusValue.Text = "Not Found (will be created)";
            userStatusValue.Foreground = (Brush)Application.Current.FindResource("WarnBrush");
        }
        else if (!userIsAdmin)
        {
            userStatusValue.Text = "Not Admin (will be added)";
            userStatusValue.Foreground = (Brush)Application.Current.FindResource("WarnBrush");
        }
        else
        {
            userStatusValue.Text = "Ready";
            userStatusValue.Foreground = (Brush)Application.Current.FindResource("OkBrush");
        }

        credStatusValue.Text = credExists ? "Stored" : "Not Stored";
        credStatusValue.Foreground = credExists
            ? (Brush)Application.Current.FindResource("OkBrush")
            : (Brush)Application.Current.FindResource("WarnBrush");

        panel.Children.Add(MakeStatusRow("User Account:", userStatusValue));
        panel.Children.Add(MakeStatusRow("Credential:", credStatusValue, bottom: 16));

        panel.Children.Add(new TextBlock
        {
            Text = "Enter a password for the NextGPU-Admin account.\nThis will create the Windows user if needed and add to Administrators.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 16),
            Foreground = (Brush)Application.Current.FindResource("SecondaryTextBrush")
        });

        var passBox = new PasswordBox { Margin = new Thickness(0, 0, 0, 16) };
        var confirmBox = new PasswordBox { Margin = new Thickness(0, 0, 0, 16) };
        panel.Children.Add(new TextBlock { Text = "Password:", Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(passBox);
        panel.Children.Add(new TextBlock { Text = "Confirm Password:", Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(confirmBox);

        var errorText = new TextBlock
        {
            Foreground = (Brush)Application.Current.FindResource("ErrBrush"),
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 0, 0, 8),
            TextWrapping = TextWrapping.Wrap
        };
        panel.Children.Add(errorText);

        var buttonPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var okBtn = new Button
        {
            Content = "Create & Store",
            Style = (Style)Application.Current.FindResource("PrimaryButton"),
            Padding = new Thickness(16, 8, 16, 8),
            Margin = new Thickness(0, 0, 8, 0)
        };
        var cancelBtn = new Button
        {
            Content = "Cancel",
            Style = (Style)Application.Current.FindResource("SecondaryButton"),
            Padding = new Thickness(16, 8, 16, 8)
        };

        okBtn.Click += (_, _) =>
        {
            errorText.Visibility = Visibility.Collapsed;
            var password = passBox.Password;
            var confirm = confirmBox.Password;

            if (string.IsNullOrWhiteSpace(password))
            {
                errorText.Text = "Password cannot be empty.";
                errorText.Visibility = Visibility.Visible;
                return;
            }

            if (password.Length < 12)
            {
                errorText.Text = "Password must be at least 12 characters.";
                errorText.Visibility = Visibility.Visible;
                return;
            }

            if (password != confirm)
            {
                errorText.Text = "Passwords do not match.";
                errorText.Visibility = Visibility.Visible;
                return;
            }

            if (App.Session.Scripts is null)
            {
                MessageBox.Show("Repo not configured.", "NextGPU");
                return;
            }

            try
            {
                var encrypted = EncryptWithDpapi(password);
                var r = App.Session.Scripts.RunPowerShellCapture(
                    @"scripts\provisioning\Store-NextGpuAdminCredential.ps1",
                    $"-EncryptedPassword \"{encrypted}\" -CreateUser");

                var verifyR = App.Session.Scripts.RunPowerShellCapture(
                    @"scripts\provisioning\Store-NextGpuAdminCredential.ps1",
                    @"-StatusOnly");
                var userReady = false;
                var adminReady = false;
                var credStored = false;
                var verified = verifyR.Success
                    && TryParseStatus(verifyR.Message, out userReady, out adminReady, out credStored)
                    && credStored;

                if (r.Success && verified)
                {
                    userStatusValue.Text = userReady && adminReady
                        ? "Ready"
                        : userReady ? "Not Admin (will be added)" : "Not Found (will be created)";
                    userStatusValue.Foreground = userReady && adminReady
                        ? (Brush)Application.Current.FindResource("OkBrush")
                        : (Brush)Application.Current.FindResource("WarnBrush");
                    credStatusValue.Text = "Stored";
                    credStatusValue.Foreground = (Brush)Application.Current.FindResource("OkBrush");
                    MessageBox.Show(
                        "NextGPU-Admin user account created/configured and password stored successfully.\n\nCredential file: %ProgramData%\\nextGPU\\admincred.dat",
                        "NextGPU", MessageBoxButton.OK, MessageBoxImage.Information);
                    dlg.DialogResult = true;
                }
                else if (r.Success && !verified)
                {
                    errorText.Text = "User may be created but credential file not found. Check PowerShell permissions.";
                    errorText.Visibility = Visibility.Visible;
                }
                else
                {
                    MessageBox.Show($"Failed to setup NextGPU-Admin:\n{r.Message}", "NextGPU",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to setup NextGPU-Admin: {ex.Message}", "NextGPU",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        };

        cancelBtn.Click += (_, _) => dlg.DialogResult = false;
        buttonPanel.Children.Add(okBtn);
        buttonPanel.Children.Add(cancelBtn);
        panel.Children.Add(buttonPanel);

        dlg.Content = panel;
        return dlg.ShowDialog();
    }

    private static StackPanel MakeStatusRow(string label, TextBlock value, double bottom = 8)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, bottom)
        };
        row.Children.Add(new TextBlock
        {
            Text = label,
            Margin = new Thickness(0, 0, 8, 0),
            FontWeight = FontWeights.Bold
        });
        row.Children.Add(value);
        return row;
    }

    private static bool TryParseStatus(string? message, out bool userExists, out bool userIsAdmin, out bool credExists)
    {
        userExists = userIsAdmin = credExists = false;
        if (string.IsNullOrWhiteSpace(message) || !message.Contains("UserExists", StringComparison.Ordinal))
            return false;

        userExists = message.Contains("\"UserExists\":true", StringComparison.Ordinal)
            || message.Contains("\"Name\":\"NextGPU-Admin\"", StringComparison.Ordinal);
        userIsAdmin = message.Contains("\"IsAdmin\":true", StringComparison.Ordinal);
        credExists = message.Contains("\"CredExists\":true", StringComparison.Ordinal);
        return true;
    }

    private static string EncryptWithDpapi(string plainText)
    {
        var bytes = Encoding.UTF8.GetBytes(plainText);
        var protectedBytes = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(protectedBytes);
    }
}
