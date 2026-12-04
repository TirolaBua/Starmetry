using System.Globalization;

namespace ScTelemetrie.Core.Catalog;

/// <summary>Player location (actor.state.location, PTU 13273298 on).</summary>
/// <param name="Hierarchy">display_name (or id) of each hierarchy entry, in the order the game sends them.</param>
/// <param name="Jurisdiction">display_name (or id) of the jurisdiction; null = not sent.</param>
/// <param name="ArmisticeZone">null = location not sent.</param>
public sealed record PlayerLocation(IReadOnlyList<string> Hierarchy, string? Jurisdiction, bool? ArmisticeZone);

/// <summary>Tracked contract (actor.state.tracked_contract, PTU 13273298 on).</summary>
public sealed record TrackedContract(
    string? Title,
    string? GiverName,
    string? ContractId,
    string? CurrentObjective,
    uint ObjectivesCompleted,
    uint ObjectivesTotal,
    DateTimeOffset? EndsAt,
    uint Revision);

/// <summary>Reads location and contract from the flat snapshot (path → value).</summary>
public static class LocationAndContract
{
    public const string LocationPath = "actor.state.location";
    public const string ContractPath = "actor.state.tracked_contract";

    /// <summary>null if the location message is not in the frame.</summary>
    public static PlayerLocation? ReadLocation(IReadOnlyDictionary<string, object> values, IReadOnlySet<string> messages)
    {
        if (!messages.Contains(LocationPath)) return null;
        var hierarchy = new List<string>();
        for (var i = 0; messages.Contains($"{LocationPath}.hierarchy[{i}]"); i++)
        {
            if (Name(values, $"{LocationPath}.hierarchy[{i}]") is { } n) hierarchy.Add(n);
        }
        var jurisdiction = messages.Contains($"{LocationPath}.jurisdiction") ? Name(values, $"{LocationPath}.jurisdiction") : null;
        // proto3 omits false: message present and field missing = false
        var armistice = values.TryGetValue($"{LocationPath}.armistice_zone", out var a) && a is true;
        return new PlayerLocation(hierarchy, jurisdiction, armistice);
    }

    /// <summary>null if no contract is tracked (message missing).</summary>
    public static TrackedContract? ReadContract(IReadOnlyDictionary<string, object> values, IReadOnlySet<string> messages)
    {
        if (!messages.Contains(ContractPath)) return null;
        var d = ContractPath + ".details";
        long? ends = values.TryGetValue(d + ".ends_at_unix_ms", out var e) ? Convert.ToInt64(e, CultureInfo.InvariantCulture) : null;
        return new TrackedContract(
            Text(values, d + ".title"),
            Text(values, d + ".giver_name"),
            Text(values, d + ".contract_id"),
            Text(values, d + ".current_objective.text"),
            UInt(values, d + ".objectives_completed"),
            UInt(values, d + ".objectives_total"),
            ends is > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(ends.Value) : null,
            UInt(values, ContractPath + ".revision"));
    }

    /// <summary>Time left until the contract ends: "2 h 05 min", "12 min", "&lt; 1 min", "expired".</summary>
    public static string FormatRemaining(TimeSpan left)
    {
        if (left <= TimeSpan.Zero) return "expired";
        if (left < TimeSpan.FromMinutes(1)) return "< 1 min";
        var totalMin = (long)Math.Ceiling(left.TotalMinutes - 1e-9);
        if (totalMin < 60) return $"{totalMin} min";
        return string.Create(CultureInfo.InvariantCulture, $"{totalMin / 60} h {totalMin % 60:00} min");
    }

    private static string? Name(IReadOnlyDictionary<string, object> values, string prefix) =>
        Text(values, prefix + ".display_name") ?? Text(values, prefix + ".id");

    private static string? Text(IReadOnlyDictionary<string, object> values, string path) =>
        values.TryGetValue(path, out var v) && v.ToString() is { Length: > 0 } s ? s : null;

    private static uint UInt(IReadOnlyDictionary<string, object> values, string path) =>
        values.TryGetValue(path, out var v) ? Convert.ToUInt32(v, CultureInfo.InvariantCulture) : 0;
}
