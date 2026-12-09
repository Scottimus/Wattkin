using Wattkin.Hardware;
using Xunit;

namespace Wattkin.Tests;

public sealed class LegacyGt62vrSensorsTests
{
    [Fact]
    public void MatchesOnlyTheVerifiedModelAndBios()
    {
        Assert.True(LegacyGt62vrSensors.Matches("Micro-Star International Co., Ltd.", "GT62VR 6RE ", "MS-16L2", "E16L2IMS.117"));
        Assert.False(LegacyGt62vrSensors.Matches("Micro-Star International Co., Ltd.", "GT62VR 7RE", "MS-16L2", "E16L2IMS.117"));
        Assert.False(LegacyGt62vrSensors.Matches("Micro-Star International Co., Ltd.", "GT62VR 6RE", "MS-16L2", "E16L2IMS.120"));
    }

    [Fact]
    public void ReadsOnlyTheTwoDocumentedTachometers()
    {
        var requests = new List<int>();
        var source = new LegacyGt62vrSensors(index =>
        {
            requests.Add(index);
            return index switch { 2 => 200, 3 => 0, 4 => 250, 5 => 0, _ => throw new ArgumentOutOfRangeException(nameof(index)) };
        });

        var snapshot = Assert.IsType<Wattkin.Monitoring.EcSensors>(source.ReadSensors());
        Assert.Equal(2400, snapshot.Fan1Rpm);
        Assert.Equal(1920, snapshot.Fan2Rpm);
        Assert.Equal(new[] { 3, 2, 3, 5, 4, 5 }, requests);
    }

    [Fact]
    public void DropsMissingAndInconsistentPeriods()
    {
        Queue<byte?> bytes = new(new byte?[] { 1, 200, 0, 0, null, 0 });
        Assert.Null(new LegacyGt62vrSensors(_ => bytes.Dequeue()).ReadSensors());
    }

    [Fact]
    public void ReadsOnlyTheTwoFirmwareModeInstancesEvenWhenFanRpmIsMissing()
    {
        var requests = new List<int>();
        var source = new LegacyGt62vrSensors(_ => null, index =>
        {
            requests.Add(index);
            return index switch { 7 => 0x80, 9 => 0x8D, _ => throw new ArgumentOutOfRangeException(nameof(index)) };
        });

        var snapshot = Assert.IsType<Wattkin.Monitoring.EcSensors>(source.ReadSensors());
        Assert.Equal((byte)0x80, snapshot.FirmwarePerformanceMode);
        Assert.Equal((byte)0x8D, snapshot.FirmwareFanMode);
        Assert.Null(snapshot.Fan1Rpm);
        Assert.Equal(new[] { 7, 9 }, requests);
    }

    [Fact]
    public void KeepsFanReadingsIfFirmwareModesAreUnavailable()
    {
        var source = new LegacyGt62vrSensors(index => index == 2 ? (byte)200 : (byte)0, _ => null);

        var snapshot = Assert.IsType<Wattkin.Monitoring.EcSensors>(source.ReadSensors());
        Assert.Equal(2400, snapshot.Fan1Rpm);
        Assert.Null(snapshot.FirmwarePerformanceMode);
        Assert.Null(snapshot.FirmwareFanMode);
    }
}
