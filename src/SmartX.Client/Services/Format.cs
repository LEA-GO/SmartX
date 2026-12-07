using System.Globalization;
using SmartX.Core.Analytics;
using SmartX.Core.Telemetry;

namespace SmartX.Client.Services;

// Shared display formatting, so a value looks the same on every panel.
public static class Format
{
    // Shortens large counters so a growing total does not widen its column.
    public static string Count(long value) => value switch
    {
        >= 1_000_000 => (value / 1_000_000d).ToString("0.##", CultureInfo.CurrentCulture) + "M",
        >= 10_000 => (value / 1_000d).ToString("0.#", CultureInfo.CurrentCulture) + "k",
        _ => value.ToString("N0", CultureInfo.CurrentCulture),
    };

    // So a count reads as "1 device" rather than "1 device(s)".
    public static string Plural(long count, string noun) =>
        count == 1 ? $"1 {noun}" : $"{Count(count)} {noun}s";

    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        int unit = 0;

        while (value >= 1024d && unit < units.Length - 1)
        {
            value /= 1024d;
            unit++;
        }

        return unit == 0
            ? $"{bytes} B"
            : $"{value.ToString("0.#", CultureInfo.CurrentCulture)} {units[unit]}";
    }

    // A valve reads as open or shut; other readings get a decimal unless they are large.
    public static string Reading(double value, SensorCategory category)
    {
        if (category == SensorCategory.Actuator)
        {
            return value >= 0.5d ? "Open" : "Shut";
        }

        return Math.Abs(value) >= 1000d
            ? value.ToString("N0", CultureInfo.CurrentCulture)
            : value.ToString("N1", CultureInfo.CurrentCulture);
    }

    public static string Ago(DateTimeOffset? then, DateTimeOffset now)
    {
        if (then is not { } value)
        {
            return "never";
        }

        TimeSpan elapsed = now - value;

        return elapsed switch
        {
            { TotalSeconds: < 2 } => "just now",
            { TotalSeconds: < 60 } => $"{(int)elapsed.TotalSeconds}s ago",
            { TotalMinutes: < 60 } => $"{(int)elapsed.TotalMinutes}m ago",
            { TotalHours: < 24 } => $"{(int)elapsed.TotalHours}h ago",
            _ => value.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.CurrentCulture),
        };
    }

    public static string ExactTime(DateTimeOffset value) =>
        value.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);

    // For a reading log, where a node can report several times in one second.
    public static string LogTime(DateTimeOffset value) =>
        value.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.CurrentCulture);

    // CSS modifier for a health state.
    public static string StateClass(NodeHealth health) => health switch
    {
        NodeHealth.Healthy => "ok",
        NodeHealth.Elevated => "warn",
        NodeHealth.Anomalous => "crit",
        NodeHealth.Disconnected => "off",
        _ => "info",
    };

    // Written state, so colour is never the only signal.
    public static string StateLabel(NodeHealth health) => health switch
    {
        NodeHealth.Healthy => "Healthy",
        NodeHealth.Elevated => "Warning",
        NodeHealth.Anomalous => "Critical",
        NodeHealth.Disconnected => "Offline",
        _ => "Warming up",
    };

    // The colour a node is drawn in. A normal node uses the ordinary text grey, so colour on
    // the mosaic always means something is wrong.
    public static string StateColour(NodeHealth health) => health switch
    {
        NodeHealth.Elevated => "var(--alarm-abnormal)",
        NodeHealth.Anomalous => "var(--alarm-crit)",
        NodeHealth.Disconnected => "var(--offline)",
        NodeHealth.WarmingUp => "var(--accent)",
        _ => "var(--ink-2)",
    };

    // Invariant culture, because SVG coordinates must use a dot separator.
    public static string Svg(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
