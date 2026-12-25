namespace ScTelemetrie.Core.Catalog;

/// <summary>
/// Hit warning of the ship: vehicle.state.annunciators.hit (enum AnnunciatorState).
/// [verified: recording 20261225-211358-LIVE, Starlancer TAC] MAJOR_FLASHING = under fire. The game holds it:
/// it stays for 0.3–1 s after the last damage, so it is a state and not a single hit. Otherwise NOMINAL; on foot it is missing.
/// [assumption] The other MINOR_* and MAJOR_* values mean a hit too – not seen yet.
/// </summary>
public static class HitAlert
{
    public const string Path = "vehicle.state.annunciators.hit";

    /// <summary>true = this frame reports a hit (value null = field missing).</summary>
    public static bool IsSet(object? value) =>
        value?.ToString() is { } s
        && (s.Contains("_STATE_MINOR_", StringComparison.Ordinal) || s.Contains("_STATE_MAJOR_", StringComparison.Ordinal));
}
