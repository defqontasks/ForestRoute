using System.Globalization;
using ForestRoute.Core.Battery;
using ForestRoute.Core.Chrome;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class BatteryTests
{
    private static readonly PowerStatusReading Charging = new(true, 9, 1, 82);
    private static readonly BatteryDeviceReading Known = new(0x80000000, 60000, 57600, 184);

    [Theory]
    [InlineData(128)]
    [InlineData(136)]
    public void NoBatteryFixtureCannotExposeBatteryValuesEvenWhenPluggedIn(byte flag)
    {
        var snapshot = BatterySnapshot.FromReadings(new(true, flag, 1, 100), [Known]);
        Assert.False(BatteryPresence.IsPresent(true, flag));
        Assert.False(snapshot.HasBattery);
        Assert.True(snapshot.AdapterAttached);
        Assert.Null(snapshot.ChargePercent);
        Assert.Null(snapshot.HealthPercent);
        Assert.Null(snapshot.CycleCount);
        Assert.Null(snapshot.DesignCapacity);
        Assert.Equal("No battery detected", snapshot.StatusText);
    }

    [Fact]
    public void KnownSnapshotFormatsChargeHealthCyclesAndWindowsEnergyUnits()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-GB");
            var snapshot = BatterySnapshot.FromReadings(Charging, [Known]);
            Assert.True(snapshot.HasBattery);
            Assert.Equal("82%", snapshot.ChargeText);
            Assert.Equal("96%", snapshot.HealthText);
            Assert.Equal("184", snapshot.CyclesText);
            Assert.Equal("60,000 mWh", snapshot.DesignCapacityText);
            Assert.Equal("57,600 mWh", snapshot.FullChargeCapacityText);
            Assert.Equal("2,400 mWh", snapshot.CapacityDifferenceText);
            Assert.Equal("Charging", snapshot.StatusText);
            Assert.Equal("Connected", snapshot.AdapterText);
            Assert.Equal("Power adapter attached", snapshot.PowerSummary);
            Assert.Equal(BatterySnapshot.Unavailable, snapshot.AdapterWattsText);
            Assert.Equal("67 W", (snapshot with { AdapterWatts = 67 }).AdapterWattsText);
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 255)]
    public void EveryFieldMissingIsSafeAndDoesNotPretendToBeZero(bool succeeded, byte flag)
    {
        var snapshot = BatterySnapshot.FromReadings(new(succeeded, flag, 255, 255));
        Assert.Null(snapshot.HasBattery);
        Assert.False(BatteryPresence.IsPresent(succeeded, flag));
        Assert.Null(snapshot.HealthPercent);
        foreach (string value in new[] { snapshot.ChargeText, snapshot.HealthText, snapshot.CyclesText,
            snapshot.DesignCapacityText, snapshot.FullChargeCapacityText, snapshot.CapacityDifferenceText,
            snapshot.AdapterWattsText, snapshot.AdapterText, snapshot.StatusText })
            Assert.Equal(BatterySnapshot.Unavailable, value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(uint.MaxValue)]
    public void UnsupportedCapacityAndCycleSentinelsAreUnavailable(uint sentinel)
    {
        var snapshot = BatterySnapshot.FromReadings(Charging, [new(0x80000000, sentinel, sentinel, sentinel)]);
        Assert.Null(snapshot.HealthPercent);
        Assert.Null(snapshot.CycleCount);
        Assert.Equal(BatterySnapshot.Unavailable, snapshot.DesignCapacityText);
        Assert.Equal(BatterySnapshot.Unavailable, snapshot.FullChargeCapacityText);
    }

    [Theory]
    [InlineData(255)]
    [InlineData(101)]
    public void UnknownOrInvalidChargeDoesNotBecomeAFullBattery(byte charge)
    {
        var snapshot = BatterySnapshot.FromReadings(new(true, 1, 255, charge));
        Assert.Equal(BatterySnapshot.Unavailable, snapshot.ChargeText);
        Assert.Equal("Not charging", snapshot.StatusText);
        Assert.Null(snapshot.AdapterAttached);
    }

    [Theory]
    [InlineData(1, 1, 100, "Fully charged")]
    [InlineData(1, 1, 82, "Plugged in, not charging")]
    [InlineData(1, 0, 82, "On battery")]
    [InlineData(0, 0, 0, "On battery")]
    [InlineData(8, 1, 100, "Charging")]
    public void ChargingFlagIsNotInferredFromAcPower(byte flag, byte ac, byte charge, string expected)
    {
        var snapshot = BatterySnapshot.FromReadings(new(true, flag, ac, charge));
        Assert.Equal(expected, snapshot.StatusText);
        Assert.Equal($"{charge}%", snapshot.ChargeText);
    }

    [Fact]
    public void RelativeCapacityKeepsItsUnitsAndCanComputeSinglePackHealth()
    {
        var snapshot = BatterySnapshot.FromReadings(Charging, [new(0xC0000000, 100, 96, 22)]);
        Assert.Equal("100 relative units", snapshot.DesignCapacityText);
        Assert.Equal("96 relative units", snapshot.FullChargeCapacityText);
        Assert.Equal("96%", snapshot.HealthText);
        Assert.Contains("not mWh", snapshot.CapacityNote);
    }

    [Fact]
    public void MultipleBatteriesUseWeightedCapacityAndDoNotInventACycleTotal()
    {
        var snapshot = BatterySnapshot.FromReadings(Charging, [Known, new(0x80000000, 40000, 32400, 400)]);
        Assert.Equal(100000, snapshot.DesignCapacity);
        Assert.Equal(90000, snapshot.FullChargeCapacity);
        Assert.Equal("90%", snapshot.HealthText);
        Assert.Null(snapshot.CycleCount);
        Assert.Equal(2, snapshot.BatteryCount);
    }

    [Fact]
    public void MissingPackCapacityNeverLooksLikeACompleteHealthyTotal()
    {
        var snapshot = BatterySnapshot.FromReadings(Charging, [Known, new(0x80000000, 40000, 0, 22)]);
        Assert.Equal(100000, snapshot.DesignCapacity);
        Assert.Null(snapshot.FullChargeCapacity);
        Assert.Null(snapshot.HealthPercent);
        var queryFailed = BatterySnapshot.FromReadings(Charging, null);
        Assert.Equal("82%", queryFailed.ChargeText);
        Assert.Null(queryFailed.DesignCapacity);
    }

    [Fact]
    public void MultipleRelativePacksAreNotAddedTogether()
    {
        var snapshot = BatterySnapshot.FromReadings(Charging, [Known, new(0xC0000000, 100, 96, 22)]);
        Assert.Null(snapshot.DesignCapacity);
        Assert.Null(snapshot.FullChargeCapacity);
        Assert.Null(snapshot.HealthPercent);
    }

    [Fact]
    public void PeripheralBatteriesDoNotAffectSystemHealth()
    {
        var snapshot = BatterySnapshot.FromReadings(Charging, [Known, new(0, 100, 1, 8)]);
        Assert.Equal(60000, snapshot.DesignCapacity);
        Assert.Equal("96%", snapshot.HealthText);
        Assert.Equal((uint)184, snapshot.CycleCount);
    }

    [Fact]
    public void CapacityAboveDesignIsReportedWithoutFalsifyingThePercentage()
    {
        var snapshot = BatterySnapshot.FromReadings(Charging, [new(0x80000000, 100, 102, 22)]);
        Assert.Equal("102%", snapshot.HealthText);
        Assert.Equal("-2 mWh", snapshot.CapacityDifferenceText);
    }

    [Fact]
    public void LiveCaptureIsSafeAndConsistentWithWindowsPresence()
    {
        var reading = WindowsBatteryReader.ReadPowerStatus();
        var snapshot = WindowsBatteryReader.Capture();
        if (reading.Succeeded && reading.BatteryFlag != 255 && (reading.BatteryFlag & 128) != 0)
        {
            Assert.False(BatteryPresence.Detect());
            Assert.False(snapshot.HasBattery);
            Assert.Null(snapshot.ChargePercent);
            Assert.Null(snapshot.DesignCapacity);
        }
        Assert.False(string.IsNullOrWhiteSpace(snapshot.StatusText));
        Assert.Equal(BatterySnapshot.Unavailable, snapshot.AdapterWattsText);
    }
}
