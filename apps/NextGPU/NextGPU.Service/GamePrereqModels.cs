namespace NextGPU.Service;

internal enum GamePrereqKind
{
    RunProcess,
    CopyFiles,
    Registry
}

internal sealed class GamePrereqStep
{
    public GamePrereqKind Kind { get; init; }
    public string Name { get; init; } = "";
    public string ProcessPath { get; init; } = "";
    public string Arguments { get; init; } = "";
    public string? HasRunKey { get; init; }
    public string? HasRunStringKey { get; init; }
    public string? HasRunStringValue { get; init; }
    public List<(string Src, string Dst)> CopyPairs { get; init; } = new();
    public List<(string KeyPath, string ValueName, string ValueData, bool IsDword)> RegistryEntries { get; init; } = new();
}

internal sealed class GamePrereqStatusDto
{
    public string Phase { get; set; } = "idle";
    public string? Current { get; set; }
    public int Index { get; set; }
    public int Total { get; set; }
    public int? AppId { get; set; }
    public string? InstallDir { get; set; }
    public string? Message { get; set; }
}
