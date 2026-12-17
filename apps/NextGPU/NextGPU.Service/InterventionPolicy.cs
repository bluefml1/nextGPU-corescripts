namespace NextGPU.Service;

/// <summary>
/// When true, NextGPU registers SteamService and admin-helper IFEO, intercepts
/// Steam installscript, and runs privilege handoff. Steam still launches as
/// nextGPU-steam. Steam Client Service is kept running either way.
/// </summary>
internal static class InterventionPolicy
{
    internal const bool Enabled = true;
}
