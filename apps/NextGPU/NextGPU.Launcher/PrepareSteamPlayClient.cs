using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Forms;

namespace NextGPU.Launcher;

/// <summary>
/// Case 1/2: short ensure-game-prereqs → launch-as-steam-user (steam -applaunch). No play overlay.
/// </summary>
internal static class PrepareSteamPlayClient
{
    private const string PipeName = "NextGPUControl";
    private const int EnsureTimeoutMs = 45 * 60 * 1000;
    private const int LaunchTimeoutMs = 60_000;

    private static readonly string LogDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "nextGPU", "logs");
    private static readonly string LogPath = Path.Combine(LogDir, "prepare-steam-play.log");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static int Run(string[] args)
    {
        if (!TryParse(
                args,
                out string steamExe,
                out string steamArgs,
                out string steamCwd,
                out string installDir,
                out int appId,
                out bool showOverlay,
                out string? error))
        {
            WriteLog("ERROR", error ?? "usage");
            return 1;
        }

        WriteLog("INFO",
            $"prepare-steam-play steam={steamExe} args={steamArgs} installDir={installDir} appId={appId} overlay={showOverlay}");

        PrereqOverlayForm? overlay = null;
        Thread? uiThread = null;
        ApplicationContext? ctx = null;

        if (showOverlay)
        {
            var ready = new ManualResetEventSlim(false);
            uiThread = new Thread(() =>
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                overlay = new PrereqOverlayForm();
                ctx = new ApplicationContext(overlay);
                ready.Set();
                Application.Run(ctx);
            });
            uiThread.SetApartmentState(ApartmentState.STA);
            uiThread.IsBackground = true;
            uiThread.Start();
            ready.Wait(5000);
        }

        try
        {
            overlay?.SetDetail("Contacting NextGPU Service…");
            PipeResponse ensureResp = SendPipe(new PipeRequest
            {
                Version = 1,
                Op = "ensure-game-prereqs",
                AppID = appId == 0 ? null : appId,
                InstallDir = installDir,
                WorkingDir = installDir
            }, EnsureTimeoutMs);

            WriteLog("INFO", $"ensure-game-prereqs ok={ensureResp.Ok} err={ensureResp.Error}");
            // Fail-open: continue to Steam even when ensure reports error (Service also fail-opens).
        }
        catch (Exception ex)
        {
            WriteLog("WARN", $"ensure-game-prereqs failed (continue): {ex.Message}");
        }

        try
        {
            if (ctx != null && overlay != null && !overlay.IsDisposed)
            {
                overlay.BeginInvoke(() =>
                {
                    try { overlay.Close(); }
                    catch { /* ignore */ }
                });
                ctx.ExitThread();
            }
        }
        catch { /* ignore */ }

        if (string.IsNullOrWhiteSpace(steamCwd))
            steamCwd = Path.GetDirectoryName(steamExe) ?? "";

        try
        {
            PipeResponse launchResp = SendPipe(new PipeRequest
            {
                Version = 1,
                Op = "launch-as-steam-user",
                AppID = appId == 0 ? null : appId,
                Exe = steamExe,
                Args = steamArgs,
                WorkingDir = steamCwd
            }, LaunchTimeoutMs);

            WriteLog("INFO", $"launch-as-steam-user ok={launchResp.Ok} pid={launchResp.Pid} err={launchResp.Error}");
            // When Playnite starts us directly, stdout JSON is unused; still print for tooling.
            Console.WriteLine(JsonSerializer.Serialize(new { ok = launchResp.Ok, pid = launchResp.Pid, error = launchResp.Error }, JsonOptions));
            if (!launchResp.Ok)
                return 1;
            return 0;
        }
        catch (Exception ex)
        {
            WriteLog("ERROR", $"launch-as-steam-user failed: {ex.Message}");
            Console.WriteLine(JsonSerializer.Serialize(new { ok = false, pid = 0, error = ex.Message }, JsonOptions));
            return 1;
        }
        finally
        {
            try
            {
                if (uiThread != null && uiThread.IsAlive)
                    uiThread.Join(2000);
            }
            catch { /* ignore */ }
        }
    }

    private static bool TryParse(
        string[] args,
        out string steamExe,
        out string steamArgs,
        out string steamCwd,
        out string installDir,
        out int appId,
        out bool showOverlay,
        out string? error)
    {
        steamExe = "";
        steamArgs = "";
        steamCwd = "";
        installDir = "";
        appId = 0;
        showOverlay = false;
        error = null;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (IsFlag(a, "--exe", "-exe") && i + 1 < args.Length)
            {
                steamExe = args[++i].Trim().Trim('"');
                continue;
            }
            if (IsFlag(a, "--args", "-args") && i + 1 < args.Length)
            {
                steamArgs = args[++i];
                continue;
            }
            if (IsFlag(a, "--cwd", "-workingdir", "--workingdir") && i + 1 < args.Length)
            {
                steamCwd = args[++i].Trim().Trim('"');
                continue;
            }
            if (IsFlag(a, "--install-dir", "--installdir", "-installdir") && i + 1 < args.Length)
            {
                installDir = args[++i].Trim().Trim('"');
                continue;
            }
            if (IsFlag(a, "--app-id", "--appid", "-appid") && i + 1 < args.Length)
            {
                _ = int.TryParse(args[++i], out appId);
                continue;
            }
            if (IsFlag(a, "--no-overlay"))
            {
                showOverlay = false;
                continue;
            }
        }

        if (string.IsNullOrWhiteSpace(steamExe))
        {
            error = "Usage: NextGPU.Launcher --prepare-steam-play --exe <steam.exe> --args \"-applaunch N\" --install-dir <gameDir> [--app-id N]";
            return false;
        }

        if (!File.Exists(steamExe))
        {
            // Missing visibility for this account must not block the service call.
            WriteLog("WARN", $"steam exe not visible to {Environment.UserName}: {steamExe}; forwarding to service");
        }

        if (string.IsNullOrWhiteSpace(installDir))
        {
            error = "--install-dir is required for ensure-game-prereqs";
            return false;
        }

        if (appId == 0 && steamArgs.IndexOf("-applaunch", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            var m = System.Text.RegularExpressions.Regex.Match(steamArgs, @"(?i)-applaunch\s+(\d+)");
            if (m.Success)
                _ = int.TryParse(m.Groups[1].Value, out appId);
        }

        return true;
    }

    private static bool IsFlag(string value, params string[] names)
    {
        foreach (string n in names)
        {
            if (string.Equals(value, n, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static PipeResponse SendPipe(PipeRequest request, int timeoutMs)
    {
        byte[] requestBytes = JsonSerializer.SerializeToUtf8Bytes(request, JsonOptions);
        var deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(timeoutMs, 1));
        Exception? last = null;
        while (DateTime.UtcNow < deadline)
        {
            var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                int remainingMs = Math.Max(1, (int)(deadline - DateTime.UtcNow).TotalMilliseconds);
                pipe.Connect(Math.Min(5000, remainingMs));
                return Exchange(pipe, requestBytes);
            }
            catch (Exception ex)
            {
                last = ex;
                try { pipe.Dispose(); } catch { }
                Thread.Sleep(500);
            }
        }

        throw new IOException($"Pipe connection to {PipeName} failed: {last?.Message}");
    }

    private static PipeResponse Exchange(NamedPipeClientStream pipe, byte[] requestBytes)
    {
        using (pipe)
        {
            pipe.Write(BitConverter.GetBytes(requestBytes.Length), 0, 4);
            pipe.Write(requestBytes, 0, requestBytes.Length);
            pipe.WaitForPipeDrain();

            // Ensure can take a long time — read with no short timeout on the stream.
            byte[] lenBuf = new byte[4];
            if (ReadExact(pipe, lenBuf, 4) < 4)
                throw new IOException("Server returned short length header");

            uint len = BitConverter.ToUInt32(lenBuf, 0);
            if (len > 1_000_000)
                throw new IOException($"Server returned implausible length: {len}");

            byte[] respBuf = new byte[len];
            int total = ReadExact(pipe, respBuf, (int)len);
            string json = Encoding.UTF8.GetString(respBuf, 0, total);
            return JsonSerializer.Deserialize<PipeResponse>(json, JsonOptions)
                   ?? new PipeResponse { Ok = false, Error = "empty pipe response" };
        }
    }

    private static int ReadExact(Stream stream, byte[] buffer, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = stream.Read(buffer, total, count - total);
            if (n == 0)
                break;
            total += n;
        }
        return total;
    }

    private static void WriteLog(string level, string message)
    {
        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}";
        try
        {
            Directory.CreateDirectory(LogDir);
            File.AppendAllText(LogPath, line + Environment.NewLine, Encoding.UTF8);
        }
        catch { /* ignore */ }
    }

    private sealed class PipeRequest
    {
        public int Version { get; set; }
        public string Op { get; set; } = "";
        public int? AppID { get; set; }
        public string? Exe { get; set; }
        public string? Args { get; set; }
        public string? WorkingDir { get; set; }
        public string? InstallDir { get; set; }
    }

    private sealed class PipeResponse
    {
        public bool Ok { get; set; }
        public uint Pid { get; set; }
        public string? Error { get; set; }
    }
}
