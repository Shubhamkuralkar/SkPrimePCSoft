using System.Management;

namespace SPrimePC.Core.Tools;

/// <param name="Limited">The PC is slowing itself down to cool off.</param>
public sealed record HeatSensor(string Name, double Celsius, bool Limited);

/// <summary>Reads the temperature sensors that the PC maker shares with Windows. Some PCs share none.</summary>
public static class Heat
{
    public const double Hot = 85, TooHot = 95;

    public static List<HeatSensor> Read()
    {
        var list = new List<HeatSensor>();
        try
        {
            using var search = new ManagementObjectSearcher("SELECT Name, HighPrecisionTemperature, PercentPassiveLimit, ThrottleReasons FROM Win32_PerfRawData_Counters_ThermalZoneInformation");
            foreach (var zone in search.Get())
                using (zone)
                {
                    var celsius = Convert.ToDouble(zone["HighPrecisionTemperature"] ?? 0) / 10 - 273.15;
                    // Unused sensors report 0 degrees or nonsense.
                    if (celsius is < 5 or > 130) continue;
                    list.Add(new(NameOf(zone["Name"]?.ToString() ?? ""), celsius, Convert.ToInt32(zone["PercentPassiveLimit"] ?? 100) is > 0 and < 100 || Convert.ToInt32(zone["ThrottleReasons"] ?? 0) != 0));
                }
        }
        catch (ManagementException) { /* this Windows has no such list */ }
        return [.. list.OrderByDescending(s => s.Celsius)];
    }

    public static string NameOf(string zone)
    {
        var id = zone[(zone.LastIndexOf('.') + 1)..].ToUpperInvariant();
        return id.StartsWith("CPU") ? "Processor" : id.StartsWith("GFX") || id.StartsWith("GPU") ? "Graphics" : id.StartsWith("BAT") ? "Battery" : id.StartsWith("CHG") ? "Charger" : $"Sensor {id}";
    }

    public static HealthItem Item(IReadOnlyList<HeatSensor> sensors)
    {
        if (sensors.Count == 0) return new("Heat", "Not available", "This PC does not share its temperature with Windows.", HealthLevel.Unknown);
        var hottest = sensors[0];
        var value = $"{hottest.Name} {hottest.Celsius:0} °C";
        if (sensors.FirstOrDefault(s => s.Name == "Processor") is { } cpu && cpu != hottest) value += $", Processor {cpu.Celsius:0} °C";
        var limited = sensors.Any(s => s.Limited);
        return new("Heat", value, hottest.Celsius >= TooHot ? "Too hot. Close heavy apps, free the air vents and put the PC on a hard surface."
            : limited ? "The PC is slowing itself down to cool off. Free the air vents and close heavy apps."
            : hottest.Celsius >= Hot ? "Hot, but still within limits. This is normal during heavy work or games." : "A normal temperature.",
            hottest.Celsius >= TooHot ? HealthLevel.Problem : limited || hottest.Celsius >= Hot ? HealthLevel.Watch : HealthLevel.Good);
    }
}
