using SmartX.Core.Telemetry;

namespace SmartX.Core.Contracts;

// One line of an uploaded device list once it has been read.
public sealed record ParsedDeviceLine(int LineNumber, string Raw, SensorRegistrationRequest? Device, string? Error)
{
    public bool IsUsable => Device is not null;
}

// Reads the .txt device lists an operator uploads, one device per line:
//
//   MAC, label, category, facility, zone[, sub-zone[, interval ms]]
//
// Blank lines and # comments are skipped, and a bad line is reported by number without
// stopping the rest.
public static class DeviceListParser
{
    public const int DefaultReportingIntervalMs = 1000;

    private const int MinimumFields = 5;

    public static IReadOnlyList<ParsedDeviceLine> Parse(string? text)
    {
        var lines = new List<ParsedDeviceLine>();

        if (string.IsNullOrWhiteSpace(text))
        {
            return lines;
        }

        // Normalised first: splitting on the two characters separately would count every
        // Windows line ending twice and report the wrong line numbers.
        string[] rows = text.ReplaceLineEndings("\n").Split('\n');

        for (int i = 0; i < rows.Length; i++)
        {
            string raw = rows[i];

            if (string.IsNullOrWhiteSpace(raw) || raw.TrimStart().StartsWith('#'))
            {
                continue;
            }

            lines.Add(ParseLine(i + 1, raw));
        }

        return lines;
    }

    private static ParsedDeviceLine ParseLine(int number, string raw)
    {
        string[] fields = raw.Split(',');

        if (fields.Length < MinimumFields)
        {
            return new ParsedDeviceLine(number, raw, null,
                $"Expected at least {MinimumFields} comma-separated fields " +
                "(MAC, label, category, facility, zone) but found " + fields.Length + ".");
        }

        string mac = fields[0].Trim();
        string label = fields[1].Trim();
        string categoryText = fields[2].Trim();
        string facility = fields[3].Trim();
        string zone = fields[4].Trim();
        string? subZone = fields.Length > 5 && !string.IsNullOrWhiteSpace(fields[5]) ? fields[5].Trim() : null;

        if (!TryReadCategory(categoryText, out SensorCategory category))
        {
            return new ParsedDeviceLine(number, raw, null,
                $"'{categoryText}' is not a sensor category. Use Environmental, PowerConsumption or Actuator.");
        }

        int interval = DefaultReportingIntervalMs;

        if (fields.Length > 6 && !string.IsNullOrWhiteSpace(fields[6]))
        {
            if (!int.TryParse(fields[6].Trim(), out interval))
            {
                return new ParsedDeviceLine(number, raw, null,
                    $"'{fields[6].Trim()}' is not a reporting interval in milliseconds.");
            }
        }

        return new ParsedDeviceLine(
            number,
            raw,
            new SensorRegistrationRequest(mac, facility, zone, subZone, label, category, interval),
            null);
    }

    // The enum name, or the name shown on the dashboard, so a list exported from the
    // console can be uploaded again without editing.
    private static bool TryReadCategory(string text, out SensorCategory category)
    {
        if (Enum.TryParse(text, ignoreCase: true, out category) && Enum.IsDefined(category))
        {
            return true;
        }

        string collapsed = text.Replace(" ", string.Empty, StringComparison.Ordinal);

        return Enum.TryParse(collapsed, ignoreCase: true, out category) && Enum.IsDefined(category);
    }
}
