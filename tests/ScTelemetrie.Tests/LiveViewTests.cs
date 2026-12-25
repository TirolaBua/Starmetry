using System.Net;
using System.Security.Cryptography.X509Certificates;
using ScTelemetrie.Core.Catalog;
using ScTelemetrie.Core.Security;

namespace ScTelemetrie.Tests;

public class PlayerContextTests
{
    private const string OnFoot = "ACTOR_LOCOMOTION_STATE_ON_FOOT";
    private const string Eva = "ACTOR_LOCOMOTION_STATE_EVA";
    private const string Seated = "ACTOR_LOCOMOTION_STATE_SEATED";
    private static readonly DateTime T0 = new(2026, 11, 22, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(true, OnFoot, PlayerContext.Ship)]
    [InlineData(false, OnFoot, PlayerContext.OnFoot)]
    [InlineData(false, Eva, PlayerContext.Eva)]
    [InlineData(false, Seated, PlayerContext.Ship)]
    [InlineData(false, null, PlayerContext.OnFoot)]
    public void Classify(bool vehicle, string? loco, PlayerContext expected) =>
        Assert.Equal(expected, PlayerContextTracker.Classify(vehicle, loco));

    [Fact]
    public void FirstFrameImmediately()
    {
        var t = new PlayerContextTracker();
        t.Update(T0, false, OnFoot);
        Assert.Equal(PlayerContext.OnFoot, t.Current);
    }

    [Fact]
    public void IntoShipAsSoonAsVehicleArrives()
    {
        var t = new PlayerContextTracker();
        t.Update(T0, false, OnFoot);
        t.Update(T0.AddMilliseconds(50), true, Seated);
        Assert.Equal(PlayerContext.Ship, t.Current);
        Assert.False(t.WaitingForVehicle);
    }

    [Fact]
    public void LeavingOnlyAfterDelay()
    {
        var t = new PlayerContextTracker();
        t.Update(T0, true, Seated);
        t.Update(T0.AddSeconds(1), false, OnFoot);
        Assert.Equal(PlayerContext.Ship, t.Current);
        t.Update(T0.AddSeconds(1) + PlayerContextTracker.SwitchDelay, false, OnFoot);
        Assert.Equal(PlayerContext.OnFoot, t.Current);
    }

    [Fact]
    public void ShortFlickerIsIgnored()
    {
        var t = new PlayerContextTracker();
        t.Update(T0, false, OnFoot);
        t.Update(T0.AddSeconds(1), false, Eva);
        t.Update(T0.AddSeconds(1.5), false, OnFoot);
        t.Update(T0.AddSeconds(5), false, OnFoot);
        Assert.Equal(PlayerContext.OnFoot, t.Current);
    }

    [Fact]
    public void LiberatorCaseSeatedVehicleArrivesLater()
    {
        // [verified, recording] pilot seat at 2:45, vehicle part 6.6 s later
        var t = new PlayerContextTracker();
        t.Update(T0, false, OnFoot);
        t.Update(T0.AddSeconds(1), false, Seated);
        t.Update(T0.AddSeconds(3), false, Seated);
        Assert.Equal(PlayerContext.Ship, t.Current);
        Assert.True(t.WaitingForVehicle);
        t.Update(T0.AddSeconds(7.6), true, Seated);
        Assert.Equal(PlayerContext.Ship, t.Current);
        Assert.False(t.WaitingForVehicle);
    }

    [Fact]
    public void SeatedWithoutVehicleForLongMeansOnFoot()
    {
        var t = new PlayerContextTracker();
        t.Update(T0, false, OnFoot);
        for (var s = 1; s <= 20; s++) t.Update(T0.AddSeconds(s), false, Seated);
        Assert.Equal(PlayerContext.OnFoot, t.Current);
        Assert.False(t.WaitingForVehicle);
    }

    [Fact]
    public void GroundVehicleWithoutVehiclePartStaysInShipMode()
    {
        // [verified, recording 20261222-182029-LIVE] Spartan: crew role 5 s after sitting down, never a vehicle part
        var t = new PlayerContextTracker();
        t.Update(T0, false, OnFoot);
        for (var s = 1; s <= 5; s++) t.Update(T0.AddSeconds(s), false, Seated);
        Assert.True(t.WaitingForVehicle);
        for (var s = 6; s <= 300; s++)
        {
            t.Update(T0.AddSeconds(s), false, Seated, hasCrewRole: true);
            Assert.Equal(PlayerContext.Ship, t.Current);
            Assert.False(t.WaitingForVehicle);
        }

        // Getting out: the crew role goes first, ON_FOOT follows about 5 s later
        for (var s = 301; s <= 305; s++) t.Update(T0.AddSeconds(s), false, Seated);
        Assert.Equal(PlayerContext.Ship, t.Current);
        t.Update(T0.AddSeconds(306), false, OnFoot);
        t.Update(T0.AddSeconds(307), false, OnFoot);
        Assert.Equal(PlayerContext.OnFoot, t.Current);
    }
}

public class LiveCatalogTests
{
    [Fact]
    public void AlwaysVisibleAreExactlyTheFourVitals()
    {
        var always = UiCatalog.Tiles.Where(t => t.Scope == TileScope.Always).Select(t => t.Id).ToList();
        Assert.Equal(["actor.health", "actor.oxygen", "actor.hunger", "actor.thirst"], always);
    }

    [Fact]
    public void OnFootNoShipTiles()
    {
        Assert.DoesNotContain(UiCatalog.ForContext(PlayerContext.OnFoot), t => t.Path.StartsWith("vehicle.", StringComparison.Ordinal));
        Assert.DoesNotContain(UiCatalog.ForContext(PlayerContext.Eva), t => t.Path.StartsWith("vehicle.", StringComparison.Ordinal));
    }

    [Fact]
    public void InShipNoEnvironmentTiles()
    {
        Assert.DoesNotContain(UiCatalog.ForContext(PlayerContext.Ship), t => t.Path.StartsWith("actor.environment", StringComparison.Ordinal));
        Assert.All(UiCatalog.ForContext(PlayerContext.Ship), t => Assert.NotEqual(TileScope.Always, t.Scope));
    }

    [Fact]
    public void EveryTileHasAMode()
    {
        var shown = UiCatalog.Tiles.Where(t => t.Scope is TileScope.Always or TileScope.ShipPanel)
            .Concat(UiCatalog.ForContext(PlayerContext.Ship))
            .Concat(UiCatalog.ForContext(PlayerContext.OnFoot))
            .Select(t => t.Id).ToHashSet();
        Assert.All(UiCatalog.Tiles, t => Assert.Contains(t.Id, shown));
    }

    [Fact]
    public void CouplingTileMeansCoupled()
    {
        // [verified in game] ifcs_coupled.active = true means coupled
        var t = UiCatalog.Tiles.Single(t => t.Id == "veh.coupled");
        Assert.Equal("Coupled", t.Label);
        Assert.False(t.WarnWhenOn);
    }

    [Theory]
    [InlineData(12_107_604, "12.107k")]
    [InlineData(100_001, "100k")]
    [InlineData(100_999, "100k")]
    [InlineData(100_000, "100.000")]
    [InlineData(99_999, "99.999")]
    [InlineData(999, "999")]
    [InlineData(0, "0")]
    public void MoneyFromHundredThousandInK(long value, string expected) =>
        Assert.Equal(expected, UiCatalog.FormatUec(value));

    [Theory]
    [InlineData("VEHICLE_COMPONENT_DEPLOYMENT_STATE_DEPLOYED", GearState.Down)]
    [InlineData("VEHICLE_COMPONENT_DEPLOYMENT_STATE_DEPLOYING", GearState.Deploying)]
    [InlineData("VEHICLE_COMPONENT_DEPLOYMENT_STATE_RETRACTING", GearState.Retracting)]
    [InlineData("VEHICLE_COMPONENT_DEPLOYMENT_STATE_RETRACTED", GearState.Up)]
    [InlineData("VEHICLE_COMPONENT_DEPLOYMENT_STATE_UNSPECIFIED", null)]
    [InlineData(null, null)]
    public void GearStateFromEnum(string? value, GearState? expected) =>
        Assert.Equal(expected, UiCatalog.ParseGear(value));

    [Theory]
    [InlineData(GearState.Down, "Gear down")]
    [InlineData(GearState.Up, "Gear up")]
    [InlineData(GearState.Deploying, "Gear")]
    [InlineData(GearState.Retracting, "Gear")]
    [InlineData(null, "Gear")]
    public void GearLabelFromState(GearState? state, string expected) =>
        Assert.Equal(expected, UiCatalog.GearLabel(state));

    [Theory]
    // state = decoupled (field inverted): coupled → "Coupled", decoupled → "Decoupled"
    [InlineData(false, "Coupled")]
    [InlineData(true, "Decoupled")]
    [InlineData(null, "Decoupled")]
    public void DecoupledButtonLabelFollowsState(bool? state, string expected) =>
        Assert.Equal(expected, UiCatalog.Decoupled.LabelFor(state));

    [Fact]
    public void BreathableTwoLinesBreakAfterNot()
    {
        var b = UiCatalog.Tiles.Single(t => t.Id == "actor.breathable");
        Assert.Equal("air\nbreathable", b.FlagOnText);
        Assert.Equal("air NOT\nbreathable", b.FlagOffText);
    }

    [Fact]
    public void ThreeDoorButtonsBlueMeansOpenOrUnlocked()
    {
        Assert.Equal(["doors", "doorlocks", "portlocks"], UiCatalog.DoorToggles.Select(d => d.Key));
        var doors = UiCatalog.DoorToggles[0];
        Assert.Equal("v_open_all_doors", doors.BlueAction);
        Assert.Equal("v_close_all_doors", doors.GreyAction);
        Assert.EndsWith(doors.BlueSuffix!, "DOOR_OPEN_STATE_OPENED");
        Assert.EndsWith(UiCatalog.DoorToggles[1].BlueSuffix!, "DOOR_LOCK_STATE_UNLOCKED");
        Assert.Null(UiCatalog.DoorToggles[2].StatePath); // no field for ports
    }

    [Fact]
    public void EtaAlwaysTwoDigits()
    {
        Assert.Equal("02:05", UiCatalog.FormatEtaMmSs(125));
        Assert.Equal("00:01", UiCatalog.FormatEtaMmSs(0.4));
        Assert.Equal("00:00", UiCatalog.FormatEtaMmSs(0));
        Assert.Null(UiCatalog.FormatEtaMmSs(null));
        Assert.Null(UiCatalog.FormatEtaMmSs(3.4e38));
        Assert.Equal(["Grav. comp.", "Wind\ncompensation", "Speed limiter"], UiCatalog.IfcsToggles.Select(t => t.Label));
        Assert.Equal(["Lag pips", "Fading pips", "Single pips"], UiCatalog.PipToggles.Select(t => t.Label));
        Assert.Contains("doorlocks", UiCatalog.HiddenDoorKeys);
        Assert.DoesNotContain(UiCatalog.PowerIndicators, t => t.Label == "Quantum");
    }

    [Fact]
    public void OperatorModesMatchEnum()
    {
        Assert.Equal(["Guns", "Missile", "Scan", "Mining", "Salvage", "Refuel"], UiCatalog.OperatorModes.Select(m => m.Label));
        Assert.All(UiCatalog.OperatorModes.Select(m => m.Action).OfType<string>(), a => Assert.StartsWith("v_set_", a));
        Assert.Null(UiCatalog.OperatorModes.Single(m => m.Label == "Missile").Action);
        Assert.Contains(UiCatalog.OperatorModes, m => m.Action == "v_set_guns_mode" && m.ModeSuffix == "_COMBAT");
        Assert.Equal(6, UiCatalog.MiningActions.Count);
        Assert.Equal(16, UiCatalog.SalvageActions.Count);
        Assert.True(UiCatalog.IsDangerous("v_jettison_volatile_cargo"));
    }

    [Fact]
    public void ShipFrameHullShieldsH2Quantum()
    {
        var panel = UiCatalog.Tiles.Where(t => t.Scope == TileScope.ShipPanel).Select(t => t.Id).ToList();
        Assert.Equal(["veh.health", "veh.shields", "veh.h2", "veh.qt"], panel);
    }

    // [verified] excerpt of the game's action list (recording PTU 13248297; from v_weapon_* on: actions.json PTU 13461600)
    private static readonly string[] KnownActions =
    [
        "v_power_set_on", "v_power_set_off", "v_power_toggle",
        "v_power_set_thrusters_on", "v_power_set_thrusters_off", "v_power_toggle_thrusters",
        "v_power_set_weapons_on", "v_power_set_weapons_off", "v_power_toggle_weapons",
        "v_power_set_shields_on", "v_power_set_shields_off", "v_power_toggle_shields",
        "v_toggle_all_doorlocks", "v_toggle_all_doors", "v_toggle_all_portlocks", "v_flightready",
        "v_open_all_doors", "v_close_all_doors", "v_lock_all_doors", "v_unlock_all_doors", "v_lock_all_ports", "v_unlock_all_ports",
        "v_toggle_landing_system", "v_toggle_docking_request", "v_atc_request",
        "v_enter_remote_turret_1", "v_enter_remote_turret_2", "v_enter_remote_turret_3",
        "v_ifcs_toggle_gforce_safety", "v_ifcs_gsafe_on", "v_ifcs_gsafe_off", "v_ifcs_toggle_esp",
        "v_lights", "v_lights_on", "v_lights_off",
        "v_ifcs_vector_decoupling_toggle", "v_ifcs_vector_decoupling_on", "v_ifcs_vector_decoupling_off",
        "v_vtol_toggle", "v_vtol_on", "v_vtol_off",
        "v_weapon_gimbals_state_set_locked", "v_weapon_gimbals_state_set_unlocked", "v_weapon_gimbals_state_toggle",
        "v_weapon_staggered_fire_off", "v_weapon_staggered_fire_on", "v_weapon_staggered_fire_toggle",
        "v_target_hail", "v_operator_mode_cycle_back", "v_operator_mode_cycle_forward",
        "v_set_flight_mode", "v_set_guns_mode", "v_set_mining_mode", "v_set_quantum_mode", "v_set_refuel_mode",
        "v_set_salvage_mode", "v_set_scan_mode",
        "v_master_mode_cycle", "v_master_mode_set_nav", "v_master_mode_set_scm",
        "v_weapon_pip_combination_type_set_combined_weapon_group", "v_weapon_pip_combination_type_set_single",
        "v_weapon_pip_combination_type_toggle", "v_weapon_pip_fade_off", "v_weapon_pip_fade_on", "v_weapon_pip_fade_toggle",
        "v_weapon_pip_prec_line_off", "v_weapon_pip_prec_line_on", "v_weapon_pip_prec_line_toggle",
        "v_weapon_pip_set_lag", "v_weapon_pip_set_lead", "v_weapon_pip_toggle_lead_lag",
        "v_weapon_ui_scale_off", "v_weapon_ui_scale_on", "v_weapon_ui_scale_toggle",
        "v_flight_advanced_hud_off", "v_flight_advanced_hud_on", "v_flight_advanced_hud_toggle",
        "v_ifcs_command_off", "v_ifcs_command_on", "v_ifcs_command_toggle", "v_ifcs_core_off", "v_ifcs_core_on", "v_ifcs_core_toggle",
        "v_ifcs_gravity_compensation_off", "v_ifcs_gravity_compensation_on", "v_ifcs_gravity_compensation_toggle",
        "v_ifcs_proximity_assist_off", "v_ifcs_proximity_assist_on", "v_ifcs_proximity_assist_toggle", "v_ifcs_reset_gmeter_max",
        "v_ifcs_speed_limiter_off", "v_ifcs_speed_limiter_on", "v_ifcs_speed_limiter_toggle", "v_ifcs_speed_limiter_down",
        "v_ifcs_speed_limiter_up", "v_ifcs_stability_off", "v_ifcs_stability_on", "v_ifcs_stability_toggle",
        "v_ifcs_wind_compensation_off", "v_ifcs_wind_compensation_on", "v_ifcs_wind_compensation_toggle", "v_ifcs_throttle_swap_mode",
        "v_toggle_mining_laser_type", "v_mining_use_consumable1", "v_mining_use_consumable2", "v_mining_use_consumable3",
        "v_mining_use_permanent_modifier", "v_jettison_volatile_cargo",
        "v_salvage_toggle_gimbal_mode", "v_salvage_reset_gimbal", "v_salvage_increase_beam_spacing",
        "v_salvage_decrease_beam_spacing", "v_salvage_toggle_beam_spacing_axis", "v_salvage_focus_all_heads",
        "v_salvage_focus_left", "v_salvage_focus_right", "v_salvage_focus_fracture", "v_salvage_focus_disintegrate",
        "v_salvage_cycle_modifiers_focused", "v_salvage_cycle_modifiers_left", "v_salvage_cycle_modifiers_right",
        "v_salvage_cycle_modifiers_structural", "tractor_beam_vehicle_increase_distance", "tractor_beam_vehicle_decrease_distance",
        "emote_agree", "emote_angry", "emote_atease", "emote_attention", "emote_blah", "emote_bored", "emote_bow",
        "emote_burp", "emote_cheer", "emote_chicken", "emote_clap", "emote_come", "emote_cry", "emote_dance",
        "emote_disagree", "emote_failure", "emote_flex", "emote_flirt", "emote_gasp", "emote_gloat", "emote_greet",
        "emote_laugh", "emote_launch", "emote_point", "emote_rude", "emote_salute", "emote_sit", "emote_sleep",
        "emote_smell", "emote_taunt", "emote_threaten", "emote_wait", "emote_wave", "emote_whistle",
    ];

    [Fact]
    public void ButtonsOnlyUseActionsFromTheGame()
    {
        Assert.All(UiCatalog.PowerIndicators, t => Assert.Empty(t.AllActions()));
        var used = UiCatalog.PowerSwitches.Concat(UiCatalog.AssistToggles).SelectMany(t => t.AllActions())
            .Concat(UiCatalog.DoorToggles.SelectMany(d => new[] { d.BlueAction, d.GreyAction }))
            .Append(UiCatalog.TargetHailAction)
            .Append(UiCatalog.OperatorModeBackAction)
            .Append(UiCatalog.OperatorModeForwardAction)
            .Concat(UiCatalog.OperatorModes.Select(m => m.Action).OfType<string>())
            .Concat(UiCatalog.MiningActions.Select(m => m.Action))
            .Concat(UiCatalog.NavMode.AllActions())
            .Concat(UiCatalog.PipToggles.SelectMany(t => t.AllActions()))
            .Concat(UiCatalog.MagnifiedUi.AllActions())
            .Concat(UiCatalog.PrecisionLines.AllActions())
            .Concat(UiCatalog.IfcsToggles.SelectMany(t => t.AllActions()))
            .Concat(UiCatalog.AdvancedHud.AllActions())
            .Append(UiCatalog.SpeedLimiterDownAction).Append(UiCatalog.SpeedLimiterUpAction)
            .Concat(UiCatalog.CruiseMode.AllActions())
            .Concat(UiCatalog.SalvageActions.Select(m => m.Action))
            .Append(UiCatalog.FlightReadyAction)
            .Concat(UiCatalog.Lights.AllActions())
            .Append(UiCatalog.GearToggleAction)
            .Append(UiCatalog.DockingRequestAction)
            .Append(UiCatalog.AtcRequestAction)
            .Concat(UiCatalog.RemoteTurretActions)
            .Concat(UiCatalog.EmoteGroups.SelectMany(g => g.Actions));
        Assert.All(used, a => Assert.Contains(a, KnownActions));
        Assert.Equal(["Power", "Weapons", "Engines", "Shields"], UiCatalog.PowerSwitches.Select(s => s.Label));
    }

    [Fact]
    public void AllEmotesExactlyOnce()
    {
        var all = UiCatalog.EmoteGroups.SelectMany(g => g.Actions).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.Equal(34, all.Count);
    }

    [Fact]
    public void TogglePicksActionByState()
    {
        var power = UiCatalog.PowerSwitches[0];
        Assert.Equal("v_power_set_off", power.ActionFor(true));
        Assert.Equal("v_power_set_on", power.ActionFor(false));
        Assert.Equal("v_power_toggle", power.ActionFor(null));
        var gimbal = UiCatalog.AssistToggles.Single(t => t.Label == "Gimbal lock");
        Assert.Equal("v_weapon_gimbals_state_set_unlocked", gimbal.ActionFor(true));
        Assert.Equal("v_weapon_staggered_fire_on", UiCatalog.StaggeredFire.ActionFor(false));
        Assert.Equal("Gimbal\nlocked", gimbal.LabelFor(true));
        Assert.Equal("Gimbal\nunlocked", gimbal.LabelFor(false));
        Assert.DoesNotContain(UiCatalog.AssistToggles, t => t.Label == "Cruise");
        Assert.Equal(["Gimbal lock", "Decoupled", "VTOL"], new[] { UiCatalog.GimbalLock, UiCatalog.Decoupled, UiCatalog.Vtol }.Select(t => t.Label));
        Assert.DoesNotContain(UiCatalog.AssistToggles, t => t.Label is "G-Safe" or "ESP");
        Assert.Equal("v_vtol_on", UiCatalog.Vtol.ActionFor(false));
        var dec = UiCatalog.AssistToggles.Single(t => t.Label == "Decoupled");
        Assert.True(dec.Invert);
        Assert.Equal(["v_ifcs_vector_decoupling_toggle"], dec.AllActions());
        Assert.Equal("At ease", UiCatalog.ActionLabel("emote_atease"));
        Assert.Equal("Flightready", UiCatalog.ActionLabel("v_flightready"));
    }

    [Fact]
    public void OnlyPowerOffNeedsConfirmation()
    {
        Assert.True(UiCatalog.IsDangerous("v_power_set_off"));
        Assert.False(UiCatalog.IsDangerous("v_power_toggle_thrusters"));
        Assert.False(UiCatalog.IsDangerous("v_power_toggle_shields"));
        Assert.False(UiCatalog.IsDangerous("v_toggle_all_doorlocks"));
    }

    [Fact]
    public void FltMaxIsNoValue()
    {
        double fltMax = float.MaxValue;
        Assert.True(UiCatalog.IsNoValue(fltMax));
        Assert.True(UiCatalog.IsNoValue(-fltMax));
        Assert.False(UiCatalog.IsNoValue(48_500));
        Assert.Null(UiCatalog.FormatDistance(fltMax, System.Globalization.CultureInfo.InvariantCulture));
    }
}

public class LanCertificateTests
{
    private static readonly IPAddress Lan = IPAddress.Parse("192.168.1.50");

    [Fact]
    public void ServerCertificateMatchesCa()
    {
        var c = LanCertificate.Create("jecca", [Lan], DateTimeOffset.UtcNow);
        Assert.True(c.Server.HasPrivateKey);
        Assert.Contains(Lan, c.CoveredAddresses);
        Assert.Contains(IPAddress.Loopback, c.CoveredAddresses);
        Assert.Contains("jecca", c.CoveredNames);
        Assert.Contains("localhost", c.CoveredNames);

        using var ca = X509CertificateLoader.LoadCertificate(c.CaDer);
        Assert.False(ca.HasPrivateKey);
        var bc = ca.Extensions.OfType<X509BasicConstraintsExtension>().Single();
        Assert.True(bc.CertificateAuthority);

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(ca);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.ApplicationPolicy.Add(new System.Security.Cryptography.Oid("1.3.6.1.5.5.7.3.1"));
        Assert.True(chain.Build(c.Server), string.Join("; ", chain.ChainStatus.Select(s => s.StatusInformation)));
    }

    [Fact]
    public void SaveAndLoad()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sct-cert-" + Guid.NewGuid().ToString("N"));
        try
        {
            var c = LanCertificate.Create("jecca", [Lan], DateTimeOffset.UtcNow);
            c.Save(dir);
            var loaded = LanCertificate.TryLoad(dir);
            Assert.NotNull(loaded);
            Assert.True(loaded.Server.HasPrivateKey);
            Assert.Equal(c.Server.Thumbprint, loaded.Server.Thumbprint);
            Assert.Equal(c.CaFingerprint, loaded.CaFingerprint);
            Assert.True(loaded.IsFresh(DateTimeOffset.UtcNow));
            Assert.False(loaded.IsFresh(DateTimeOffset.UtcNow.AddYears(11)));

            // saving again writes the original PFX (on Windows a loaded key cannot be exported)
            var before = File.ReadAllBytes(Path.Combine(dir, LanCertificate.PfxFileName));
            loaded.Save(dir);
            Assert.Equal(before, File.ReadAllBytes(Path.Combine(dir, LanCertificate.PfxFileName)));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}

/// <summary>Outside temperature in whole degrees, body temperature with one decimal, always rounded down.</summary>
public class TemperatureFloorTests
{
    [Theory]
    [InlineData("actor.bodytemp", 36.97, "36.9")]
    [InlineData("actor.bodytemp", 36.9, "36.9")]
    [InlineData("actor.bodytemp", 37.0, "37.0")]
    [InlineData("actor.exttemp", 22.99, "22")]
    [InlineData("actor.exttemp", -18.5, "-19")]
    [InlineData("actor.exttemp", -188.0, "-188")]
    public void TemperaturesAreRoundedDown(string id, double value, string expected)
    {
        var def = UiCatalog.Tiles.Single(t => t.Id == id);
        var text = def.Shown(value).ToString(def.Format, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(expected, UiCatalog.NoNegativeZero(text));
    }
}

public class NewPtuFieldTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData(-1.0, null)]
    [InlineData(3.4028235e38, null)]
    [InlineData(0.0, "< 1 min")]
    [InlineData(59.0, "< 1 min")]
    [InlineData(60.0, "1 min")]
    [InlineData(61.0, "2 min")]
    [InlineData(754.0, "13 min")]
    public void EtaInWholeMinutesRoundedUp(double? seconds, string? expected) =>
        Assert.Equal(expected, UiCatalog.FormatEtaMinutes(seconds));

    [Theory]
    [InlineData("QUANTUM_TRAVEL_STATE_TRAVELING", "Traveling")]
    [InlineData("QUANTUM_TRAVEL_STATE_COOLDOWN", "Cooldown")]
    [InlineData("QUANTUM_TRAVEL_STATE_UNSPECIFIED", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void QuantumState(string? value, string? expected) =>
        Assert.Equal(expected, UiCatalog.QuantumStateText(value));

    [Theory]
    [InlineData("ACTOR_OPERATOR_MODE_FLIGHT", "Flight")]
    [InlineData("ACTOR_OPERATOR_MODE_QUANTUM_NAVIGATION", "Quantum nav")]
    [InlineData("ACTOR_OPERATOR_MODE_INACTIVE", "Inactive")]
    [InlineData("ACTOR_OPERATOR_MODE_UNSPECIFIED", null)]
    public void OperatorMode(string? value, string? expected) =>
        Assert.Equal(expected, UiCatalog.OperatorModeText(value));
}

public class LocationAndContractTests
{
    private static readonly HashSet<string> NoMessages = [];

    [Fact]
    public void NoLocationMessageIsNull() =>
        Assert.Null(LocationAndContract.ReadLocation(new Dictionary<string, object>(), NoMessages));

    [Fact]
    public void LocationWithHierarchyJurisdictionAndZone()
    {
        var values = new Dictionary<string, object>
        {
            ["actor.state.location.hierarchy[0].id"] = "stanton",
            ["actor.state.location.hierarchy[0].display_name"] = "Stanton",
            ["actor.state.location.hierarchy[1].id"] = "hurston", // without display_name → id
            ["actor.state.location.jurisdiction.display_name"] = "Hurston Dynamics",
            ["actor.state.location.armistice_zone"] = true,
        };
        HashSet<string> messages = ["actor.state.location", "actor.state.location.hierarchy[0]",
            "actor.state.location.hierarchy[1]", "actor.state.location.jurisdiction"];
        var loc = LocationAndContract.ReadLocation(values, messages)!;
        Assert.Equal(["Stanton", "hurston"], loc.Hierarchy);
        Assert.Equal("Hurston Dynamics", loc.Jurisdiction);
        Assert.True(loc.ArmisticeZone);
    }

    [Fact]
    public void ArmisticeMissingMeansFalse()
    {
        var loc = LocationAndContract.ReadLocation(new Dictionary<string, object>(), new HashSet<string> { "actor.state.location" })!;
        Assert.False(loc.ArmisticeZone);
        Assert.Empty(loc.Hierarchy);
        Assert.Null(loc.Jurisdiction);
    }

    [Fact]
    public void ContractFields()
    {
        const string d = "actor.state.tracked_contract.details";
        var values = new Dictionary<string, object>
        {
            [d + ".title"] = "Deliver cargo",
            [d + ".giver_name"] = "Covalex",
            [d + ".contract_id"] = "abc",
            [d + ".current_objective.text"] = "Pick up box",
            [d + ".objectives_completed"] = 1u,
            [d + ".objectives_total"] = 3u,
            [d + ".ends_at_unix_ms"] = 1_796_000_000_000L,
            ["actor.state.tracked_contract.revision"] = 4u,
        };
        var c = LocationAndContract.ReadContract(values, new HashSet<string> { "actor.state.tracked_contract" })!;
        Assert.Equal("Deliver cargo", c.Title);
        Assert.Equal("Covalex", c.GiverName);
        Assert.Equal("Pick up box", c.CurrentObjective);
        Assert.Equal(1u, c.ObjectivesCompleted);
        Assert.Equal(3u, c.ObjectivesTotal);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_796_000_000_000L), c.EndsAt);
        Assert.Equal(4u, c.Revision);
    }

    [Fact]
    public void NoContractIsNull() =>
        Assert.Null(LocationAndContract.ReadContract(new Dictionary<string, object>(), NoMessages));

    [Theory]
    [InlineData(-5, "expired")]
    [InlineData(30, "< 1 min")]
    [InlineData(61, "2 min")]
    [InlineData(3600, "1 h 00 min")]
    [InlineData(7500, "2 h 05 min")]
    public void Remaining(int seconds, string expected) =>
        Assert.Equal(expected, LocationAndContract.FormatRemaining(TimeSpan.FromSeconds(seconds)));
}

public class HitAlertTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("ANNUNCIATOR_STATE_UNSPECIFIED", false)]
    [InlineData("ANNUNCIATOR_STATE_NOMINAL", false)]
    [InlineData("ANNUNCIATOR_STATE_OFF", false)]
    [InlineData("ANNUNCIATOR_STATE_MINOR_FLASHING", true)]
    [InlineData("ANNUNCIATOR_STATE_MINOR_ON", true)]
    [InlineData("ANNUNCIATOR_STATE_MAJOR_FLASHING", true)]
    [InlineData("ANNUNCIATOR_STATE_MAJOR_ON", true)]
    public void IsSet(string? value, bool expected) => Assert.Equal(expected, HitAlert.IsSet(value));
}
