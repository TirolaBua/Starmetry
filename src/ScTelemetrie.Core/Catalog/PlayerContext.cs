namespace ScTelemetrie.Core.Catalog;

/// <summary>Where the player is right now – decides which tiles the Live page shows.</summary>
public enum PlayerContext
{
    /// <summary>No data yet.</summary>
    Unknown,
    OnFoot,
    Eva,
    /// <summary>Seated in a vehicle (the vehicle part is in the frame).</summary>
    Ship,
}

/// <summary>
/// Derives the mode from the frame and smooths changes.
///
/// [verified: recording] The vehicle part is missing exactly when the player is not seated.
/// ENTER_SEAT/LEAVE_SEAT are unreliable and therefore not used.
/// [verified: recording] On the Liberator the vehicle part only arrived 6.6 s after sitting down.
/// So SEATED without a vehicle counts as "ship, waiting for data" for a while.
/// [assumption] If SEATED without a vehicle lasts longer (chair, bed …), the player is not in a ship.
/// </summary>
public sealed class PlayerContextTracker
{
    /// <summary>How long a new mode must persist before switching (against flicker).</summary>
    public static readonly TimeSpan SwitchDelay = TimeSpan.FromSeconds(0.75); // halved on request

    /// <summary>How long "seated, but no vehicle" counts as a ship without data.</summary>
    public static readonly TimeSpan SeatedWithoutVehicle = TimeSpan.FromSeconds(15);

    private PlayerContext _candidate = PlayerContext.Unknown;
    private DateTime _candidateSince;
    private DateTime? _seatedSince;

    public PlayerContext Current { get; private set; } = PlayerContext.Unknown;

    /// <summary>true = ship mode, but the vehicle part is still missing.</summary>
    public bool WaitingForVehicle { get; private set; }

    /// <summary>Raw classification of a single frame, without smoothing.</summary>
    public static PlayerContext Classify(bool vehiclePresent, string? locomotion, bool seatedTooLong = false)
    {
        if (vehiclePresent) return PlayerContext.Ship;
        var loco = locomotion ?? "";
        if (loco.EndsWith("_SEATED", StringComparison.Ordinal)) return seatedTooLong ? PlayerContext.OnFoot : PlayerContext.Ship;
        if (loco.EndsWith("_EVA", StringComparison.Ordinal)) return PlayerContext.Eva;
        return PlayerContext.OnFoot;
    }

    /// <summary>Takes a new frame into account. Returns true if Current or WaitingForVehicle changed.</summary>
    public bool Update(DateTime nowUtc, bool vehiclePresent, string? locomotion)
    {
        var seated = !vehiclePresent && (locomotion ?? "").EndsWith("_SEATED", StringComparison.Ordinal);
        if (seated) _seatedSince ??= nowUtc;
        else _seatedSince = null;
        var seatedTooLong = seated && nowUtc - _seatedSince >= SeatedWithoutVehicle;

        var raw = Classify(vehiclePresent, locomotion, seatedTooLong);
        var waiting = raw == PlayerContext.Ship && !vehiclePresent;

        var before = (Current, WaitingForVehicle);
        if (raw != _candidate)
        {
            _candidate = raw;
            _candidateSince = nowUtc;
        }

        // Take the first frame right away, later ones only after SwitchDelay.
        // Switch to ship right away once the vehicle part is there – that is unambiguous.
        if (Current == PlayerContext.Unknown
            || (raw == PlayerContext.Ship && vehiclePresent)
            || nowUtc - _candidateSince >= SwitchDelay)
        {
            Current = raw;
        }
        WaitingForVehicle = Current == PlayerContext.Ship && waiting;
        return before != (Current, WaitingForVehicle);
    }

    public void Reset()
    {
        Current = PlayerContext.Unknown;
        _candidate = PlayerContext.Unknown;
        _seatedSince = null;
        WaitingForVehicle = false;
    }
}
