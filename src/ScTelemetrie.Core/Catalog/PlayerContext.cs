namespace ScTelemetrie.Core.Catalog;

/// <summary>Where the player is right now – decides which tiles the Live page shows.</summary>
public enum PlayerContext
{
    /// <summary>No data yet.</summary>
    Unknown,
    OnFoot,
    Eva,
    /// <summary>Seated in a ship or ground vehicle (vehicle part or crew role in the frame).</summary>
    Ship,
}

/// <summary>
/// Derives the mode from the frame and smooths changes.
///
/// [verified: recording] The vehicle part is never there when the player is not seated.
/// [verified: recording 20261222-182029-LIVE] A ground vehicle (Anvil Spartan) never sends the vehicle part,
/// not even in the driver seat. actor.state.crew_role is there instead (PILOT), about 5 s after sitting down.
/// So a crew role while SEATED counts as "in the vehicle" without a time limit.
/// ENTER_SEAT/LEAVE_SEAT are unreliable and therefore not used.
/// [verified: recording] On the Liberator the vehicle part only arrived 6.6 s after sitting down.
/// So SEATED without a vehicle counts as "ship, waiting for data" for a while.
/// [assumption] If SEATED without a vehicle and without a crew role lasts longer (chair, bed …), the player is not in a ship.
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

    /// <summary>true = ship mode, but neither the vehicle part nor a crew role is there yet.</summary>
    public bool WaitingForVehicle { get; private set; }

    /// <summary>Raw classification of a single frame, without smoothing.</summary>
    public static PlayerContext Classify(bool vehiclePresent, string? locomotion, bool seatedTooLong = false, bool hasCrewRole = false)
    {
        if (vehiclePresent) return PlayerContext.Ship;
        var loco = locomotion ?? "";
        if (loco.EndsWith("_SEATED", StringComparison.Ordinal)) return seatedTooLong && !hasCrewRole ? PlayerContext.OnFoot : PlayerContext.Ship;
        if (loco.EndsWith("_EVA", StringComparison.Ordinal)) return PlayerContext.Eva;
        return PlayerContext.OnFoot;
    }

    /// <summary>Takes a new frame into account. Returns true if Current or WaitingForVehicle changed.</summary>
    public bool Update(DateTime nowUtc, bool vehiclePresent, string? locomotion, bool hasCrewRole = false)
    {
        var isSeated = (locomotion ?? "").EndsWith("_SEATED", StringComparison.Ordinal);
        var aboard = vehiclePresent || (isSeated && hasCrewRole);
        var seated = !aboard && isSeated; // seated, but nothing says yet that it is a vehicle
        if (seated) _seatedSince ??= nowUtc;
        else _seatedSince = null;
        var seatedTooLong = seated && nowUtc - _seatedSince >= SeatedWithoutVehicle;

        var raw = Classify(vehiclePresent, locomotion, seatedTooLong, hasCrewRole);
        var waiting = raw == PlayerContext.Ship && !aboard;

        var before = (Current, WaitingForVehicle);
        if (raw != _candidate)
        {
            _candidate = raw;
            _candidateSince = nowUtc;
        }

        // Take the first frame right away, later ones only after SwitchDelay.
        // Switch to ship right away once the vehicle part or a crew role is there – that is unambiguous.
        if (Current == PlayerContext.Unknown
            || (raw == PlayerContext.Ship && aboard)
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
