namespace ScTelemetrie.Core.Catalog;

/// <summary>How a value is displayed.</summary>
public enum TileKind
{
    Number,
    Gauge,     // path points to a gauge message (current/max)
    Flag,      // bool
    Enum,      // enum name, prefix is shortened
    Text,
    Availability, // Availability message (enabled/active)
    Percent,      // value 0..1 → percent
    GaugePercent, // gauge current/max → percent
    Distance,     // metres: < 1000 m in m, otherwise km up to 99,999 km, above that empty
}

/// <summary>In which mode a tile appears on the Live page.</summary>
/// <summary>
/// Button with an optional state (bool field). Action: state on → OffAction, off → OnAction,
/// otherwise (or state unknown) ToggleAction. Without any action it is display only.
/// TrueClass/FalseClass: on = green, off = dark grey, alert = reddish.
/// </summary>
public sealed record ToggleDef(
    string Label,
    string? StatePath,
    string? ToggleAction = null,
    string? OnAction = null,
    string? OffAction = null,
    string TrueClass = "on",
    string FalseClass = "off",
    string TrueText = "on",
    string FalseText = "off",
    // invert the field value (state = !field)
    bool Invert = false,
    // enum field instead of bool: state = value ends with one of these suffixes; field missing = unknown
    string[]? TrueEnumSuffixes = null,
    // icon before the label (PowerIcon.razor), null = none
    string? Icon = null,
    // icon used instead of Icon when the state is on, e.g. a broken chain for Decoupled
    string? IconTrue = null,
    // label shown when the state is on/off instead of Label, e.g. "Decoupled"/"Coupled"; Label stays the key
    string? LabelTrue = null,
    string? LabelFalse = null)
{
    public string LabelFor(bool? state) => state switch
    {
        true => LabelTrue ?? Label,
        false => LabelFalse ?? Label,
        _ => Label,
    };

    public string? ActionFor(bool? state) => state switch
    {
        true when OffAction is not null => OffAction,
        false when OnAction is not null => OnAction,
        _ => ToggleAction ?? (state == true ? OffAction : OnAction),
    };

    public IEnumerable<string> AllActions() =>
        new[] { ToggleAction, OnAction, OffAction }.OfType<string>();
}

/// <summary>Landing gear state.</summary>
public enum GearState
{
    Up,
    Deploying,
    Down,
    Retracting,
}

/// <summary>Emote group for on foot/EVA.</summary>
public sealed record EmoteGroup(string Label, IReadOnlyList<string> Actions);

/// <summary>Group action with an optional state. "Active" = value equals ActiveValue (enum name ends with it).</summary>
public sealed record DoorDef(string Label, string Action, string? StatePath, string? ActiveValue, string ActiveText, string InactiveText);

public enum TileScope
{
    /// <summary>Frame on the left, always visible.</summary>
    Always,
    /// <summary>On foot and EVA.</summary>
    OnFoot,
    /// <summary>In a ship, vertical frame next to the vitals.</summary>
    ShipPanel,
    /// <summary>In a vehicle.</summary>
    Ship,
}

public sealed record TileDef(
    string Id,
    string Group,
    string Label,
    string Path,
    TileKind Kind,
    string Unit = "",
    string Format = "0.#",
    double Scale = 1.0,
    bool Wide = false,
    TileScope Scope = TileScope.Ship,
    // Availability/Flag: "on" is yellow instead of green (e.g. decoupled – should stand out)
    bool WarnWhenOn = false,
    // text shown when the field is missing from the frame (e.g. "not sent by game"); null = show 0/OFF
    string? MissingText = null,
    // hide the tile while this field is "no value" (FLT_MAX)
    string? HideWhenNoValue = null,
    // Flag: text instead of ON/OFF; FlagOffAlert = red frame when off
    string? FlagOnText = null,
    string? FlagOffText = null,
    bool FlagOffAlert = false,
    // round down (Math.Floor) before formatting, to as many decimals as Format has –
    // e.g. "0" 22.9 → 22, "0.0" 36.97 → 36.9
    bool Floor = false)
{
    /// <summary>The value as it is formatted (rounded down if Floor).</summary>
    public double Shown(double v)
    {
        if (!Floor) return v;
        var dot = Format.IndexOf('.');
        var digits = dot < 0 ? 0 : Format[(dot + 1)..].Count(ch => ch is '0' or '#');
        var f = Math.Pow(10, digits);
        // small epsilon: 36.9 is 36.8999… in binary, × 10 must not round down to 368
        return Math.Floor(v * f + 1e-9) / f;
    }
}

/// <summary>
/// UI catalogue, based on the newest PTU (5.0, build 13248297).
/// Every tile is bound to a field path; if the loaded build lacks the path,
/// the tile is greyed out or hidden (set per element).
/// Units are [assumption] – not documented by the game, check against the real stream.
/// </summary>
public static class UiCatalog
{
    public static readonly IReadOnlyList<TileDef> Tiles =
    [
        // Always visible: frame on the left (icon + %)
        new("actor.health", "Vitals", "Health", "actor.vitals.health", TileKind.GaugePercent, Scope: TileScope.Always),
        new("actor.oxygen", "Vitals", "Oxygen", "actor.vitals.oxygen", TileKind.GaugePercent, Scope: TileScope.Always),
        new("actor.hunger", "Vitals", "Hunger", "actor.vitals.hunger", TileKind.GaugePercent, Scope: TileScope.Always),
        new("actor.thirst", "Vitals", "Thirst", "actor.vitals.thirst", TileKind.GaugePercent, Scope: TileScope.Always),

        // In a ship: frame next to the vitals
        new("veh.health", "Ship", "Hull", "vehicle.state.health", TileKind.Percent, Scope: TileScope.ShipPanel),
        new("veh.shields", "Ship", "Shields", "vehicle.state.shields.level", TileKind.Percent, Scope: TileScope.ShipPanel),
        new("veh.h2", "Ship", "H2", "vehicle.state.flight.instruments.hydrogen_fuel", TileKind.Percent, Scope: TileScope.ShipPanel),
        // [verified, recording] quantum_fuel never arrives (0 of 9,895 vehicle frames)
        new("veh.qt", "Ship", "QT", "vehicle.state.flight.instruments.quantum_fuel", TileKind.Percent,
            MissingText: "not sent by game", Scope: TileScope.ShipPanel),

        // On foot / EVA – one row
        new("actor.breathable", "Environment", "Breathable", "actor.environment.breathable_atmosphere", TileKind.Flag, Scope: TileScope.OnFoot,
            FlagOnText: "air\nbreathable", FlagOffText: "air NOT\nbreathable", FlagOffAlert: true),
        new("actor.heartrate", "Player", "Heart rate", "actor.vitals.heart_rate", TileKind.Number, "bpm", "0", Scope: TileScope.OnFoot),
        new("actor.radiation", "Environment", "Radiation", "actor.environment.ambient_radiation_rate", TileKind.Number, "", "0.###", Scope: TileScope.OnFoot),
        new("actor.bodytemp", "Player", "Body temp.", "actor.vitals.body_temperature.current", TileKind.Number, "°C", "0.0", Scope: TileScope.OnFoot, Floor: true), // one decimal, rounded down
        new("actor.exttemp", "Environment", "Outside temp.", "actor.environment.external_temperature", TileKind.Number, "°C", "0", Scope: TileScope.OnFoot, Floor: true), // whole degrees, rounded down
        new("actor.uec", "Player", "aUEC", "actor.state.uec_balance", TileKind.Number, "", "#,0", Scope: TileScope.OnFoot),

        // In a ship: more tiles below power and doors
        new("veh.name", "Ship", "Ship", "vehicle.state.name", TileKind.Text, Wide: true),
        new("actor.role", "Ship", "Role", "actor.state.crew_role", TileKind.Enum),
        new("veh.mastermode", "Ship", "Master mode", "vehicle.state.master_mode.mode", TileKind.Enum),
        new("veh.spooled", "Ship", "Spooled", "vehicle.state.master_mode.spooled", TileKind.Flag),
        new("veh.landed", "Flight", "Landed", "vehicle.state.flight.state.is_landed", TileKind.Flag),
        new("veh.gear", "Flight", "Landing gear", "vehicle.state.flight.state.gear", TileKind.Enum),
        new("veh.speed", "Flight", "Speed", "vehicle.state.flight.instruments.speed", TileKind.Number, "m/s", "0"),
        new("veh.altitude", "Flight", "Altitude", "vehicle.state.flight.instruments.altitude", TileKind.Distance),
        new("veh.radalt", "Flight", "Radar alt.", "vehicle.state.flight.instruments.radar_altitude", TileKind.Distance),
        new("veh.vsi", "Flight", "Vertical speed", "vehicle.state.flight.instruments.vertical_speed_indicator", TileKind.Number, "m/s", "0.#"),
        // [assumption, recording] the heading only applies near a planet; hide it in space (altitude = FLT_MAX)
        new("veh.heading", "Flight", "Heading", "vehicle.state.flight.instruments.heading", TileKind.Number, "°", "0",
            HideWhenNoValue: "vehicle.state.flight.instruments.altitude"),
        new("veh.gmeter", "Flight", "G", "vehicle.state.flight.instruments.g_meter", TileKind.Gauge),
        new("veh.boost", "Flight", "Boost reserve", "vehicle.state.flight.instruments.boost.reserves", TileKind.Percent),
        // [verified in game] ifcs_coupled.active = true means "coupled"
        new("veh.coupled", "IFCS", "Coupled", "vehicle.state.flight.settings.ifcs_coupled", TileKind.Availability),
        new("veh.prox", "IFCS", "Prox. assist", "vehicle.state.flight.settings.ifcs_proximity_assist", TileKind.Availability),

        // Weapons
        new("wpn.preset", "Weapons", "Preset", "weapons.preset_name", TileKind.Text),
    ];

    /// <summary>
    /// Power switches in a ship. [verified: the game's action list in a recording]
    /// State from vehicle.state.power.*; [assumption] shields = shield_generators.
    /// Power off uses v_power_set_off and therefore needs a confirmation.
    /// </summary>
    public static readonly IReadOnlyList<ToggleDef> PowerSwitches =
    [
        new("Power", "vehicle.state.power.powerplants", "v_power_toggle", "v_power_set_on", "v_power_set_off", Icon: "power"),
        // Order: Power, Weapons, Engines, Shields, Quantum, Life support, Sensors, Coolers
        new("Weapons", "vehicle.state.power.weapons", "v_power_toggle_weapons", "v_power_set_weapons_on", "v_power_set_weapons_off", Icon: "weapons"),
        new("Engines", "vehicle.state.power.engines", "v_power_toggle_thrusters", "v_power_set_thrusters_on", "v_power_set_thrusters_off", Icon: "engines"),
        new("Shields", "vehicle.state.power.shield_generators", "v_power_toggle_shields", "v_power_set_shields_on", "v_power_set_shields_off", Icon: "shields"),
    ];

    /// <summary>
    /// More power groups, display only: [verified: action list PTU 13248297] there are no actions for them.
    /// If the field is missing from the frame the button shows "off" (proto3 omits false) – also on ships without the component.
    /// </summary>
    public static readonly IReadOnlyList<ToggleDef> PowerIndicators =
    [
        // [verified: VehiclePowerState in LIVE 13220821 and PTU 13248297] no field for the quantum drive → state always unknown (dashed)
        new("Quantum", null, Icon: "quantum"),
        new("Life support", "vehicle.state.power.life_support", TrueText: "on · view only", FalseText: "off · view only", Icon: "lifesupport"),
        new("Sensors", "vehicle.state.power.sensors", TrueText: "on · view only", FalseText: "off · view only", Icon: "sensors"),
        // [verified: recording 20261127-191302-LIVE, Liberator with 2 coolers] one field for all coolers
        new("Coolers", "vehicle.state.power.coolers", TrueText: "on · view only", FalseText: "off · view only", Icon: "coolers"),
        // Shield emitters removed – no function yet
    ];

    /// <summary>Turns everything on, has no state of its own. [verified: action list] v_flightready.</summary>
    public const string FlightReadyAction = "v_flightready";

    /// <summary>
    /// Flight assists and other ship toggles.
    /// [verified: action list PTU 13248297] there is no action for gimbal lock (or cruise, removed) – display only.
    /// </summary>
    public static readonly IReadOnlyList<ToggleDef> AssistToggles =
    [
        // G-Safe and ESP removed
        // locked = dark grey, unlocked = green
        new("Gimbal lock", "weapons.settings.gimbals_locked",
            TrueClass: "off", FalseClass: "on", TrueText: "view only", FalseText: "view only", Icon: "crosshair"),
        // [verified on the tablet] the display was inverted: ifcs_coupled.active = true means "coupled" here.
        // This contradicts an earlier reading of a recording – the observation in game wins.
        // [verified on /actions] toggle and on/off both switch in game. With on/off the Live button stayed
        // on "switching" → [guess] on/off are named the other way round. Hence only the toggle.
        new("Decoupled", "vehicle.state.flight.settings.ifcs_coupled.active", "v_ifcs_vector_decoupling_toggle",
            TrueClass: "blue", Invert: true, Icon: "chain", IconTrue: "chain-broken",
            LabelTrue: "Decoupled", LabelFalse: "Coupled"),
        // [verified: action list + schema] vtol is VehicleComponentDeploymentState; deploying/deployed = on
        new("VTOL", "vehicle.state.flight.state.vtol", "v_vtol_toggle", "v_vtol_on", "v_vtol_off",
            TrueEnumSuffixes: ["_DEPLOYED", "_DEPLOYING"]),
    ];

    /// <summary>Gimbal lock: its own frame below Turret 1–3.</summary>
    public static ToggleDef GimbalLock => Assist("Gimbal lock");

    /// <summary>Decoupled and VTOL: at the top of the frame with Gear/Lights.</summary>
    public static ToggleDef Decoupled => Assist("Decoupled");
    public static ToggleDef Vtol => Assist("VTOL");

    private static ToggleDef Assist(string label) => AssistToggles.Single(t => t.Label == label);

    /// <summary>
    /// Emotes on foot/EVA, in groups. [verified: action list PTU 13248297, 34 emote_*]
    /// The grouping is a proposal.
    /// </summary>
    // Order adjusted: Salute↔Bow, Come↔Point, Bored↔Failure
    public static readonly IReadOnlyList<EmoteGroup> EmoteGroups =
    [
        new("Greet", ["emote_wave", "emote_greet", "emote_bow", "emote_salute", "emote_attention", "emote_atease"]),
        new("Communicate", ["emote_agree", "emote_disagree", "emote_point", "emote_come", "emote_wait"]),
        new("Celebrate", ["emote_cheer", "emote_clap", "emote_laugh", "emote_flex", "emote_gloat", "emote_dance", "emote_whistle", "emote_launch"]),
        new("Mood", ["emote_angry", "emote_failure", "emote_cry", "emote_gasp", "emote_bored", "emote_blah"]),
        new("Banter", ["emote_taunt", "emote_rude", "emote_threaten", "emote_chicken", "emote_flirt", "emote_burp", "emote_smell"]),
        new("Rest", ["emote_sit", "emote_sleep"]),
    ];

    /// <summary>"emote_atease" → "At ease", "v_lights" → "Lights".</summary>
    public static string ActionLabel(string action)
    {
        var name = action.StartsWith("emote_", StringComparison.Ordinal) ? action[6..]
            : action.StartsWith("v_", StringComparison.Ordinal) ? action[2..] : action;
        if (name == "atease") return "At ease";
        name = name.Replace('_', ' ');
        return name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..];
    }

    /// <summary>
    /// Doors and ports: one button per direction instead of a toggle (toggles did not work in a test).
    /// [verified: action list PTU 13248297] v_open/close_all_doors, v_lock/unlock_all_doors, v_lock/unlock_all_ports.
    /// State: vehicle.state.doors.lock_state or .open_state (one value for the whole ship).
    /// [verified, recording] in 10 min with a Fury/Liberator, doors never arrived – then "unknown".
    /// The game sends no state for ports.
    /// </summary>
    public static readonly IReadOnlyList<DoorDef> DoorActions =
    [
        new("Open doors", "v_open_all_doors", "vehicle.state.doors.open_state", "DOOR_OPEN_STATE_OPENED", "now open", "now closed"),
        new("Close doors", "v_close_all_doors", "vehicle.state.doors.open_state", "DOOR_OPEN_STATE_OPENED", "now open", "now closed"),
        new("Lock doors", "v_lock_all_doors", "vehicle.state.doors.lock_state", "DOOR_LOCK_STATE_LOCKED", "now locked", "now unlocked"),
        new("Unlock doors", "v_unlock_all_doors", "vehicle.state.doors.lock_state", "DOOR_LOCK_STATE_LOCKED", "now locked", "now unlocked"),
        new("Lock ports", "v_lock_all_ports", null, null, "", ""),
        new("Unlock ports", "v_unlock_all_ports", null, null, "", ""),
    ];

    /// <summary>
    /// Landing gear: one toggle. [verified: action list] v_toggle_landing_system;
    /// [verified: recording] gear arrives as RETRACTED/DEPLOYING/DEPLOYED/RETRACTING.
    /// </summary>
    public const string GearPath = "vehicle.state.flight.state.gear";
    public const string GearToggleAction = "v_toggle_landing_system";

    /// <summary>Button label: "Gear down"/"Gear up", just "Gear" while moving or unknown.</summary>
    public static string GearLabel(GearState? g) => g switch
    {
        GearState.Down => "Gear down",
        GearState.Up => "Gear up",
        _ => "Gear",
    };

    /// <summary>Landing gear state from the enum value. null = unknown.</summary>
    public static GearState? ParseGear(string? value) => value switch
    {
        null or "" => null,
        _ when value.EndsWith("_DEPLOYED", StringComparison.Ordinal) => GearState.Down,
        _ when value.EndsWith("_DEPLOYING", StringComparison.Ordinal) => GearState.Deploying,
        _ when value.EndsWith("_RETRACTING", StringComparison.Ordinal) => GearState.Retracting,
        _ when value.EndsWith("_RETRACTED", StringComparison.Ordinal) => GearState.Up,
        _ => null,
    };

    /// <summary>
    /// Lights: toggle only, until it is clear whether lights_enabled arrives at all.
    /// [assumption] the field was always missing in the recording – either the lights were off (proto3 omits false) or it is not sent.
    /// </summary>
    public static readonly ToggleDef Lights = new("Lights", "vehicle.state.lights_enabled", "v_lights", TrueClass: "blue", Icon: "bulb"); // on = blue

    /// <summary>Docking request: no state in the schema, flashes green 3× after triggering. [verified: action list]</summary>
    public const string DockingRequestAction = "v_toggle_docking_request";

    /// <summary>ATC request: no state, flashes like Docking request. [verified: action list] v_atc_request.</summary>
    public const string AtcRequestAction = "v_atc_request";

    // ---- Fields from PTU 13273298 on [verified: schema ptu-13273298 … ptu-13329268] ----

    /// <summary>Server frame rate. Shown on the left in the ship and on foot.</summary>
    public const string ServerFpsPath = "game.debug.server.fps";

    /// <summary>Quantum travel: state (enum QuantumTravelState) and ETA in seconds (optional).</summary>
    public const string QuantumStatePath = "vehicle.state.quantum_travel.state";
    public const string QuantumEtaPath = "vehicle.state.quantum_travel.eta_seconds";

    /// <summary>Operator mode of the player (enum ActorOperatorMode, optional).</summary>
    public const string OperatorModePath = "actor.state.operator_mode";

    /// <summary>"QUANTUM_TRAVEL_STATE_TRAVELING" → "Traveling"; unknown/unspecified → null.</summary>
    public static string? QuantumStateText(string? value) => EnumWords(value, "QuantumTravelState");

    /// <summary>"ACTOR_OPERATOR_MODE_QUANTUM_NAVIGATION" → "Quantum nav"; unknown/unspecified → null.</summary>
    public static string? OperatorModeText(string? value) =>
        EnumWords(value, "ActorOperatorMode") is { } t ? (t == "Quantum navigation" ? "Quantum nav" : t) : null;

    /// <summary>
    /// ETA in whole minutes, rounded up: 61 s → "2 min", 59 s → "&lt; 1 min".
    /// null for no value (missing, negative, FLT_MAX).
    /// </summary>
    public static string? FormatEtaMinutes(double? seconds)
    {
        if (seconds is not { } s || IsNoValue(s) || s < 0) return null;
        if (s < 60) return "< 1 min";
        return ((long)Math.Ceiling(s / 60 - 1e-9)).ToString(System.Globalization.CultureInfo.InvariantCulture) + " min";
    }

    /// <summary>Enum value without its prefix, as words: "FRONT_END" → "Front end".</summary>
    private static string? EnumWords(string? value, string enumTypeName)
    {
        if (string.IsNullOrEmpty(value) || value.EndsWith("_UNSPECIFIED", StringComparison.Ordinal)) return null;
        var s = ShortEnum(value, enumTypeName).Replace('_', ' ').ToLowerInvariant();
        return s.Length == 0 ? null : char.ToUpperInvariant(s[0]) + s[1..];
    }

    /// <summary>Remote turrets 1–3. [verified: action list] Which turret is active is still open (check seat_name).</summary>
    public static readonly IReadOnlyList<string> RemoteTurretActions =
        ["v_enter_remote_turret_1", "v_enter_remote_turret_2", "v_enter_remote_turret_3"];

    /// <summary>
    /// Money: above 100,000 in k, rounded down; dot as thousands separator.
    /// 12,107,604 → "12.107k", 99,999 → "99.999".
    /// </summary>
    public static string FormatUec(long value)
    {
        var nf = new System.Globalization.NumberFormatInfo { NumberGroupSeparator = ".", NumberGroupSizes = [3], NegativeSign = "-" };
        return value > 100_000
            ? (value / 1000).ToString("#,0", nf) + "k"
            : value.ToString("#,0", nf);
    }

    /// <summary>
    /// Actions that are only triggered after a confirmation. The check happens on the server.
    /// Matched exactly or as a prefix (e.g. v_power_set_off_*).
    /// </summary>
    public static readonly IReadOnlyList<string> DangerousActions =
    [
        "v_self_destruct",
        "v_eject",
        "v_emergency_exit",
        "v_power_set_off",
    ];

    public static bool IsDangerous(string actionName) =>
        DangerousActions.Any(d => actionName.Equals(d, StringComparison.OrdinalIgnoreCase)
                                  || actionName.StartsWith(d + "_", StringComparison.OrdinalIgnoreCase));

    /// <summary>Tiles shown in the given mode (without the fixed bar).</summary>
    public static IEnumerable<TileDef> ForContext(PlayerContext context) => context switch
    {
        PlayerContext.Ship => Tiles.Where(t => t.Scope == TileScope.Ship),
        // ShipPanel is shown separately as a frame
        PlayerContext.OnFoot or PlayerContext.Eva => Tiles.Where(t => t.Scope == TileScope.OnFoot),
        _ => [],
    };

    /// <summary>
    /// [verified, recording] FLT_MAX (3.4·10³⁸) in altitude/radar_altitude means "no value".
    /// The limit is a bit lower because float→double can differ slightly.
    /// </summary>
    public static bool IsNoValue(double v) => double.IsNaN(v) || double.IsInfinity(v) || Math.Abs(v) >= 3.0e38;

    /// <summary>
    /// Altitude/distance in metres: below 1000 m in m, otherwise in km (below 100 km with one decimal),
    /// above 99,999 km no value (null).
    /// </summary>
    public static (string Value, string Unit)? FormatDistance(double meters, IFormatProvider culture)
    {
        if (IsNoValue(meters)) return null;
        var abs = Math.Abs(meters);
        if (abs < 1000) return (NoNegativeZero(meters.ToString("0", culture)), "m");
        var km = meters / 1000.0;
        if (Math.Abs(km) > 99_999) return null;
        return (NoNegativeZero(km.ToString(Math.Abs(km) < 100 ? "#,0.0" : "#,0", culture)), "km");
    }

    /// <summary>
    /// "-0", "-0,0" etc. → without the minus. Happens when small negative values (e.g. -0.03)
    /// are rounded to 0, and would otherwise make the display flicker between "0" and "-0".
    /// </summary>
    public static string NoNegativeZero(string formatted)
    {
        if (formatted.Length < 2 || formatted[0] != '-') return formatted;
        foreach (var c in formatted.AsSpan(1))
            if (char.IsDigit(c) && c != '0') return formatted;
        return formatted[1..];
    }

    /// <summary>Shortens enum names: "VEHICLE_MASTER_MODE_SCM" → "SCM".</summary>
    public static string ShortEnum(string value, string? enumTypeName = null)
    {
        if (string.IsNullOrEmpty(value)) return value;
        if (enumTypeName is not null)
        {
            var prefix = ToScreamingSnake(enumTypeName) + "_";
            if (value.StartsWith(prefix, StringComparison.Ordinal)) return value[prefix.Length..];
        }
        return value;
    }

    private static string ToScreamingSnake(string pascal)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < pascal.Length; i++)
        {
            var c = pascal[i];
            if (char.IsUpper(c) && i > 0) sb.Append('_');
            sb.Append(char.ToUpperInvariant(c));
        }
        return sb.ToString();
    }
}
