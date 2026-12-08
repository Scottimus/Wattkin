using System.Text.Json;
using Wattkin.Monitoring;
using Xunit;

namespace Wattkin.Tests;

public sealed class HomeAssistantPowerTests
{
    [Theory]
    [InlineData(PowerSource.BatteryMeasured, 42.5, 42.5, "battery_measured")]
    [InlineData(PowerSource.AcEstimated, 28.5, 28.5, "ac_estimated")]
    [InlineData(PowerSource.AcCpuOnly, 19.0, null, "ac_cpu_only")]
    [InlineData(PowerSource.Unknown, null, null, "unknown")]
    public void PublishesWholeLaptopPowerOnlyWhenAvailable(PowerSource source, double? watts,
        double? expectedWatts, string expectedSource)
    {
        using var json = JsonDocument.Parse(HomeAssistantPower.Sample(source, watts, 13.0));
        var reading = json.RootElement;

        Assert.Equal(expectedWatts, reading.GetProperty("laptop_w").Deserialize<double?>());
        Assert.Equal(13.0, reading.GetProperty("cpu_w").GetDouble());
        Assert.Equal(expectedSource, reading.GetProperty("source").GetString());
    }

    [Fact]
    public void InvalidWattsArePublishedAsUnknown()
    {
        using var json = JsonDocument.Parse(HomeAssistantPower.Sample(PowerSource.BatteryMeasured, double.NaN, -1));

        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("laptop_w").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("cpu_w").ValueKind);
    }

    [Fact]
    public void DiscoveryRegistersAnExpiringPowerSensor()
    {
        using var json = JsonDocument.Parse(HomeAssistantPower.Discovery("wattkin_demo", "laptop_w", "Laptop power"));
        var config = json.RootElement;

        Assert.Equal("power", config.GetProperty("device_class").GetString());
        Assert.Equal("measurement", config.GetProperty("state_class").GetString());
        Assert.Equal("W", config.GetProperty("unit_of_measurement").GetString());
        Assert.Equal("wattkin/wattkin_demo/power", config.GetProperty("state_topic").GetString());
        Assert.True(config.GetProperty("expire_after").GetInt32() > 0);
    }
}
