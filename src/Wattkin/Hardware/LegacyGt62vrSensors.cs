using Microsoft.Win32;
using System.Management;
using System.Runtime.InteropServices;
using Wattkin.Monitoring;

namespace Wattkin.Hardware;

/// <summary>Reads the GT62VR 6RE's model-specific MSI WMI1 tachometer and mode instances.</summary>
internal sealed class LegacyGt62vrSensors(Func<int, byte?> readTachometer, Func<int, byte?>? readMode = null) : IEcSensorSource
{
    internal static bool Matches(string? manufacturer, string? model, string? board, string? bios) =>
        manufacturer?.Contains("Micro-Star", StringComparison.OrdinalIgnoreCase) == true
        && string.Equals(model?.Trim(), "GT62VR 6RE", StringComparison.OrdinalIgnoreCase)
        && string.Equals(board, "MS-16L2", StringComparison.OrdinalIgnoreCase)
        && string.Equals(bios, "E16L2IMS.117", StringComparison.OrdinalIgnoreCase);

    internal static bool IsSupportedModel()
    {
        using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        return Matches(bios?.GetValue("SystemManufacturer") as string, bios?.GetValue("SystemProductName") as string,
            bios?.GetValue("BaseBoardProduct") as string, bios?.GetValue("BIOSVersion") as string);
    }

    internal static LegacyGt62vrSensors Open() => new(ReadTachometer, ReadMode);

    private static byte? ReadTachometer(int index)
    {
        // The other instances in this WMI block have no role in fan monitoring.
        if (index is < 2 or > 5)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }
        return ReadInstance(WmiSchema.LegacyApClass, "ApByte", index);
    }

    private static byte? ReadMode(int index)
    {
        // The GT62VR DSDT maps these WQAH instances to the two mode bytes documented for WMI1.
        if (index is not (7 or 9))
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }
        return ReadInstance(WmiSchema.LegacySystemClass, "SystemByte", index);
    }

    private static byte? ReadInstance(string className, string property, int index)
    {
        try
        {
            var path = $$"""root\WMI:{{className}}.InstanceName="ACPI\\PNP0C14\\0_{{index}}""" + '"';
            using var instance = new ManagementObject(path);
            instance.Get();
            return instance[property] is byte data ? data : null;
        }
        catch (Exception error) when (error is ManagementException or COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private int? ReadRpm(int highIndex, int lowIndex)
    {
        var high = readTachometer(highIndex);
        var low = readTachometer(lowIndex);
        if (high is not { } hi || low is not { } lo || readTachometer(highIndex) != high)
        {
            return null;
        }

        var period = (hi << 8) | lo;
        // Two pulses per revolution, with the period measured in 62.5 microsecond ticks.
        var rpm = period > 0 ? 480_000 / period : 0;
        return rpm is >= 200 and <= 8000 ? rpm : null;
    }

    public EcSensors? ReadSensors()
    {
        var cpu = ReadRpm(3, 2);
        var gpu = ReadRpm(5, 4);
        var performanceMode = readMode?.Invoke(7);
        var fanMode = readMode?.Invoke(9);
        return cpu is null && gpu is null && performanceMode is null && fanMode is null
            ? null : new EcSensors(null, null, cpu, gpu, performanceMode, fanMode);
    }
}
