using System.Globalization;
using ForestRoute.Core.Chrome;

namespace ForestRoute.Core.Battery;

public readonly record struct PowerStatusReading(bool Succeeded, byte BatteryFlag, byte ACLineStatus, byte ChargePercent);
public sealed record BatteryDeviceReading(uint Capabilities, uint DesignCapacity, uint FullChargeCapacity, uint CycleCount);

/// <summary>One local reading. Null means unavailable, never an assumed zero.</summary>
public sealed record BatterySnapshot
{
    public const string Unavailable = "Not available";
    public bool? HasBattery { get; init; }
    public int? ChargePercent { get; init; }
    public bool? IsCharging { get; init; }
    public bool? AdapterAttached { get; init; }
    public double? AdapterWatts { get; init; }
    public long? DesignCapacity { get; init; }
    public long? FullChargeCapacity { get; init; }
    public uint? CycleCount { get; init; }
    public string CapacityUnit { get; init; } = "mWh";
    public int? BatteryCount { get; init; }
    public static BatterySnapshot Empty { get; } = new();

    public double? HealthPercent => DesignCapacity is > 0 && FullChargeCapacity is > 0
        ? FullChargeCapacity.Value * 100d / DesignCapacity.Value : null;
    public string ChargeText => ChargePercent is >= 0 and <= 100 ? $"{ChargePercent}%" : Unavailable;
    public string HealthText => HealthPercent is { } health ? health.ToString("0", CultureInfo.CurrentCulture) + "%" : Unavailable;
    public string CyclesText => CycleCount is > 0 ? CycleCount.Value.ToString("N0", CultureInfo.CurrentCulture) : Unavailable;
    public string DesignCapacityText => CapacityText(DesignCapacity);
    public string FullChargeCapacityText => CapacityText(FullChargeCapacity);
    public string CapacityDifferenceText => DesignCapacity is > 0 && FullChargeCapacity is > 0
        ? CapacityText(DesignCapacity - FullChargeCapacity, allowNegative: true) : Unavailable;
    public string AdapterWattsText => AdapterWatts is > 0 && double.IsFinite(AdapterWatts.Value)
        ? AdapterWatts.Value.ToString("0.#", CultureInfo.CurrentCulture) + " W" : Unavailable;
    public string AdapterText => AdapterAttached switch { true => "Connected", false => "Disconnected", _ => Unavailable };
    public string AdapterDescription => AdapterAttached switch
    {
        true => "External power adapter attached", false => "No external power adapter attached", _ => "Power adapter status: Not available"
    };
    public string StatusText => HasBattery switch
    {
        false => "No battery detected",
        true when IsCharging == true => "Charging",
        true when IsCharging == false && ChargePercent == 100 => "Fully charged",
        true when IsCharging == false && AdapterAttached == true => "Plugged in, not charging",
        true when IsCharging == false && AdapterAttached == false => "On battery",
        true when IsCharging == false => "Not charging",
        _ => Unavailable
    };
    public string PowerSummary => HasBattery == false ? "No battery detected" : AdapterAttached switch
    {
        true => "Power adapter attached", false => "Running on battery power", _ => "Power adapter status: Not available"
    };
    public string CapacityNote => BatteryCount is > 1
        ? $"Combined capacity of {BatteryCount} system batteries. Cycle count is not combined."
        : CapacityUnit == "relative units" ? "Windows reports relative units for this battery, not mWh."
        : "Capacity reported by Windows in milliwatt-hours (mWh).";

    private string CapacityText(long? capacity, bool allowNegative = false) => capacity is { } value && (allowNegative || value > 0)
        ? value.ToString("N0", CultureInfo.CurrentCulture) + " " + CapacityUnit : Unavailable;

    public static BatterySnapshot FromReadings(PowerStatusReading power, IReadOnlyList<BatteryDeviceReading>? devices = null)
    {
        bool? present = !power.Succeeded || power.BatteryFlag == byte.MaxValue ? null
            : BatteryPresence.IsPresent(true, power.BatteryFlag);
        var snapshot = new BatterySnapshot
        {
            HasBattery = present,
            ChargePercent = present == true && power.ChargePercent <= 100 ? power.ChargePercent : null,
            IsCharging = present == true ? (power.BatteryFlag & 8) != 0 : null,
            AdapterAttached = power.Succeeded ? power.ACLineStatus switch { 0 => false, 1 => true, _ => (bool?)null } : null
        };
        if (present != true || devices is null || devices.Count == 0) return snapshot;
        // Only system batteries contribute. Never sum unrelated relative scales, or
        // display a partial pack total when enumeration/any device query failed.
        var system = devices.Where(d => (d.Capabilities & 0x80000000) != 0).ToArray();
        if (system.Length == 0) return snapshot;
        bool relative = system.Any(d => (d.Capabilities & 0x40000000) != 0);
        bool comparable = !relative || system.Length == 1;
        static bool Known(uint value) => value is > 0 and < uint.MaxValue;
        return snapshot with
        {
            BatteryCount = system.Length,
            CapacityUnit = relative ? "relative units" : "mWh",
            DesignCapacity = comparable && system.All(d => Known(d.DesignCapacity)) ? system.Sum(d => (long)d.DesignCapacity) : null,
            FullChargeCapacity = comparable && system.All(d => Known(d.FullChargeCapacity)) ? system.Sum(d => (long)d.FullChargeCapacity) : null,
            // Windows defines zero as an unsupported counter. A multi-pack sum is not a cycle count.
            CycleCount = system.Length == 1 && Known(system[0].CycleCount) ? system[0].CycleCount : null
        };
    }
}
