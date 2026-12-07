namespace SmartX.Core.Telemetry;

// The kinds of node the gateway accepts. The category fixes which payload type the node's
// packets carry.
public enum SensorCategory
{
    // Soil moisture and humidity, reported as a float percentage.
    Environmental = 0,

    // Power draw from smart meters, reported in watts.
    PowerConsumption = 1,

    // Valve and relay state, reported as a bool.
    Actuator = 2,
}

public static class SensorCategoryExtensions
{
    public static string Unit(this SensorCategory category) => category switch
    {
        SensorCategory.Environmental => "%",
        SensorCategory.PowerConsumption => "W",
        _ => string.Empty,
    };

    public static string DisplayName(this SensorCategory category) => category switch
    {
        SensorCategory.Environmental => "Environmental",
        SensorCategory.PowerConsumption => "Power Consumption",
        SensorCategory.Actuator => "Actuator",
        _ => category.ToString(),
    };
}
