using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NextGPU.Launcher;

/// <summary>
/// IFEO helper for Steam\bin\SteamService.exe. Asks NextGPUService to repair
/// Steam Client Service as LocalSystem, then exits 0 so Steam does not retry
/// the Admin-manifest installer as nextGPU-steam.
/// </summary>
internal static class EnsureSteamClientServiceClient
{
    private const string PipeName = "NextGPUControl";
    private const int TimeoutMs = 46 * 60 * 1000;

    private static readonly string LogDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "nextGPU", "logs");
    private static readonly string LogPath = Path.Combine(LogDir, "launcher.log");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static int Run(string[] ifeoArgs)
    {
        string original = ifeoArgs.Length > 0 ? string.Join(" ", ifeoArgs) : "";
        WriteLog("INFO",
            $"--ensure-steam-client-service user={Environment.UserName} ifeoArgs={original}");

        bool installScript = original.IndexOf("/installscript", StringComparison.OrdinalIgnoreCase) >= 0
            || original.IndexOf("-installscript", StringComparison.OrdinalIgnoreCase) >= 0;

        try
        {
            PipeResponse resp = SendPipe(new PipeRequest
            {
                Version = 1,
                Op = "ensure-steam-client-service",
                Args = QuoteArgs(ifeoArgs)
            }, TimeoutMs);
            WriteLog("INFO",
                $"ensure-steam-client-service ok={resp.Ok} exit={resp.ExitCode} err={resp.Error}");
            if (installScript)
                return resp.ExitCode ?? (resp.Ok ? 0 : 1);
        }
        catch (Exception ex)
        {
            WriteLog("WARN", $"ensure-steam-client-service failed: {ex.Message}");
            if (installScript)
                return 1;
        }

        // Non-installscript calls stay fail-open so Steam does not retry the blocked launch.
        return 0;
    }

    private static string QuoteArgs(string[] args)
    {
        if (args.Length == 0)
            return "";
        var parts = new string[args.Length];
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i] ?? "";
            if (a.Length == 0 || a.IndexOfAny([' ', '\t', '"']) >= 0)
                parts[i] = "\"" + a.Replace("\"", "\\\"") + "\"";
            else
                parts[i] = a;
        }
        return string.Join(" ", parts);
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
        public string? Args { get; set; }
    }

    private sealed class PipeResponse
    {
        public bool Ok { get; set; }
        public uint Pid { get; set; }
        public int? ExitCode { get; set; }
        public string? Error { get; set; }
    }
}
