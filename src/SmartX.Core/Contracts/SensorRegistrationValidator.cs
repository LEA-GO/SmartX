using SmartX.Core.Telemetry;

namespace SmartX.Core.Contracts;

// Registration rules shared by the dashboard form and the API endpoint. The form gives instant
// feedback; the server still checks, because the endpoint can be called without the form.
public static class SensorRegistrationValidator
{
    public const int MinReportingIntervalMs = 100;
    public const int MaxReportingIntervalMs = 300_000;
    public const int MaxTextLength = 64;

    // Returns every failure found, so the whole form can be fixed in one pass.
    public static IReadOnlyList<FieldError> Validate(
        SensorRegistrationRequest request,
        out MacAddress address)
    {
        address = MacAddress.Empty;

        if (request is null)
        {
            return [new FieldError(string.Empty, "No sensor record was submitted.")];
        }

        var errors = new List<FieldError>();

        ValidateMacAddress(request.MacAddress, errors, ref address);
        ValidateRequired(request.Facility, nameof(SensorRegistrationRequest.Facility), "Facility", errors);
        ValidateRequired(request.Zone, nameof(SensorRegistrationRequest.Zone), "Zone", errors);
        ValidateRequired(request.NodeLabel, nameof(SensorRegistrationRequest.NodeLabel), "Node label", errors);
        ValidateOptional(request.SubZone, nameof(SensorRegistrationRequest.SubZone), "Sub-zone", errors);

        if (!Enum.IsDefined(request.Category))
        {
            errors.Add(new FieldError(nameof(SensorRegistrationRequest.Category), "Choose a sensor category."));
        }

        if (request.ReportingIntervalMs is < MinReportingIntervalMs or > MaxReportingIntervalMs)
        {
            errors.Add(new FieldError(
                nameof(SensorRegistrationRequest.ReportingIntervalMs),
                $"Reporting interval must be between {MinReportingIntervalMs} ms and {MaxReportingIntervalMs / 1000} s."));
        }

        return errors;
    }

    private static void ValidateMacAddress(string? value, List<FieldError> errors, ref MacAddress address)
    {
        const string field = nameof(SensorRegistrationRequest.MacAddress);

        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add(new FieldError(field, "A device MAC address is required."));
            return;
        }

        if (!MacAddress.TryParse(value, out MacAddress parsed))
        {
            errors.Add(new FieldError(field, "Enter a valid MAC address, for example A4:CF:12:9B:04:7E."));
            return;
        }

        if (parsed.IsEmpty)
        {
            errors.Add(new FieldError(field, "The all-zero address cannot identify a device."));
            return;
        }

        if (parsed.IsMulticast)
        {
            errors.Add(new FieldError(
                field,
                "This is a multicast address. A sensor must report from its own unicast address."));
            return;
        }

        address = parsed;
    }

    private static void ValidateRequired(string? value, string field, string label, List<FieldError> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add(new FieldError(field, $"{label} is required."));
        }
        else if (value.Trim().Length > MaxTextLength)
        {
            errors.Add(new FieldError(field, $"{label} must be {MaxTextLength} characters or fewer."));
        }
    }

    private static void ValidateOptional(string? value, string field, string label, List<FieldError> errors)
    {
        if (!string.IsNullOrWhiteSpace(value) && value.Trim().Length > MaxTextLength)
        {
            errors.Add(new FieldError(field, $"{label} must be {MaxTextLength} characters or fewer."));
        }
    }

    // Trims the text fields so " Zone 1 " and "Zone 1" do not become two zones.
    public static SensorRegistrationRequest Normalise(SensorRegistrationRequest request, MacAddress address) =>
        request with
        {
            MacAddress = address.ToString(),
            Facility = request.Facility.Trim(),
            Zone = request.Zone.Trim(),
            SubZone = string.IsNullOrWhiteSpace(request.SubZone) ? null : request.SubZone.Trim(),
            NodeLabel = request.NodeLabel.Trim(),
        };
}
