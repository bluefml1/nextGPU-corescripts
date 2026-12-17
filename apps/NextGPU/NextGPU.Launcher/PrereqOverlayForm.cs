using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;

namespace NextGPU.Launcher;

/// <summary>
/// Topmost host-desktop overlay while the service reruns an installer the game could not start.
/// Visible to the renter through Sunshine/Moonlight.
/// </summary>
internal sealed class PrereqOverlayForm : Form
{
    private readonly Label _title;
    private readonly Label _detail;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly string _statusPath;
    private readonly CancellationTokenSource _cts = new();

    public PrereqOverlayForm()
    {
        _statusPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "nextGPU", "prereq-status.json");

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Color.FromArgb(24, 28, 36);
        Size = new Size(520, 140);
        Opacity = 0.94;

        _title = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Top,
            Height = 48,
            Text = "Installing…",
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 14f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter,
            Padding = new Padding(12, 12, 12, 0)
        };

        _detail = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            Text = "The game could not install this itself.\nNextGPU is installing it now.",
            ForeColor = Color.FromArgb(200, 210, 220),
            Font = new Font("Segoe UI", 10f, FontStyle.Regular),
            TextAlign = ContentAlignment.TopCenter,
            Padding = new Padding(16, 8, 16, 16)
        };

        Controls.Add(_detail);
        Controls.Add(_title);

        _timer = new System.Windows.Forms.Timer { Interval = 500 };
        _timer.Tick += (_, _) => RefreshStatus();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _timer.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Stop();
        _cts.Cancel();
        base.OnFormClosed(e);
    }

    public void SetDetail(string text)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => _detail.Text = text);
            return;
        }
        _detail.Text = text;
    }

    private void RefreshStatus()
    {
        try
        {
            if (!File.Exists(_statusPath))
                return;
            string json = File.ReadAllText(_statusPath);
            using var doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            string phase = root.TryGetProperty("phase", out var p) ? p.GetString() ?? "" : "";
            string? current = root.TryGetProperty("current", out var c) ? c.GetString() : null;
            int index = root.TryGetProperty("index", out var i) && i.TryGetInt32(out int iv) ? iv : 0;
            int total = root.TryGetProperty("total", out var t) && t.TryGetInt32(out int tv) ? tv : 0;
            string? message = root.TryGetProperty("message", out var m) ? m.GetString() : null;

            if (phase.Equals("done", StringComparison.OrdinalIgnoreCase) ||
                phase.Equals("error", StringComparison.OrdinalIgnoreCase))
            {
                BeginInvoke(Close);
                return;
            }

            string line = phase switch
            {
                "done" => "Done.",
                "error" => "Install did not finish.",
                _ when total > 0 && !string.IsNullOrEmpty(current)
                    => $"Step {index}/{total}: {current}",
                _ when !string.IsNullOrEmpty(message) => message!,
                _ => "Working…"
            };
            _detail.Text = line;
        }
        catch
        {
            // ignore poll errors
        }
    }
}
