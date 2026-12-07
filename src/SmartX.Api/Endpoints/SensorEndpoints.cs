using SmartX.Api.Security;
using SmartX.Api.Services;
using SmartX.Core.Contracts;
using SmartX.Core.Telemetry;

namespace SmartX.Api.Endpoints;

// Registration and lookup of sensor profiles.
public static class SensorEndpoints
{
    public static IEndpointRouteBuilder MapSensorEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/sensors").WithTags("Sensors");

        group.MapGet("/", (DeviceRegistry registry) => Results.Ok(registry.Profiles()))
            .WithName("ListSensors")
            .WithSummary("Every registered sensor profile.");

        group.MapGet("/{mac}", (string mac, DeviceRegistry registry) =>
        {
            if (!MacAddress.TryParse(mac, out MacAddress address))
            {
                return Results.BadRequest(ApiError.ForField("macAddress", $"'{mac}' is not a valid MAC address."));
            }

            SensorProfileDto? profile = registry.Profile(address);
            return profile is null ? Results.NotFound() : Results.Ok(profile);
        })
            .WithName("GetSensor")
            .WithSummary("One sensor profile by MAC address.");

        group.MapPost("/", (
            SensorRegistrationRequest request,
            bool? simulated,
            DeviceRegistry registry,
            ILogger<Program> logger) =>
        {
            // Same validator the dashboard form uses, so the two cannot disagree.
            IReadOnlyList<FieldError> errors =
                SensorRegistrationValidator.Validate(request, out MacAddress address);

            if (errors.Count > 0)
            {
                return Results.BadRequest(new ApiError("The submitted sensor record is not valid.", errors));
            }

            SensorRegistrationRequest normalised =
                SensorRegistrationValidator.Normalise(request, address);

            if (!registry.TryRegister(normalised, address, simulated ?? false, out SensorProfileDto profile))
            {
                return Results.Conflict(ApiError.ForField(
                    nameof(SensorRegistrationRequest.MacAddress),
                    $"Device {address} is already registered as '{profile.NodeLabel}'."));
            }

            logger.LogInformation("Registered {Address} as {Label}.", address, profile.NodeLabel);
            return Results.Created($"/api/sensors/{address}", profile);
        })
            .RequireAuthorization(GatewayPolicies.Ingest)
            .WithName("RegisterSensor")
            .WithSummary("Registers a sensor node.");

        group.MapDelete("/{mac}", (string mac, DeviceRegistry registry) =>
        {
            if (!MacAddress.TryParse(mac, out MacAddress address))
            {
                return Results.BadRequest(ApiError.ForField("macAddress", $"'{mac}' is not a valid MAC address."));
            }

            return registry.Remove(address) ? Results.NoContent() : Results.NotFound();
        })
            .WithName("DeleteSensor")
            .WithSummary("Removes a sensor node and its history.");

        group.MapPost("/import", async (HttpRequest http, DeviceRegistry registry, ILogger<Program> logger) =>
        {
            string text = await new StreamReader(http.Body).ReadToEndAsync();
            IReadOnlyList<ParsedDeviceLine> parsed = DeviceListParser.Parse(text);

            if (parsed.Count == 0)
            {
                return Results.BadRequest(ApiError.ForField(
                    "file", "The file has no device lines. Expected: MAC, label, category, facility, zone."));
            }

            var results = new List<ImportedDeviceDto>(parsed.Count);
            int registered = 0;
            int duplicates = 0;
            int rejected = 0;

            foreach (ParsedDeviceLine line in parsed)
            {
                if (line.Device is not { } device)
                {
                    rejected++;
                    results.Add(new ImportedDeviceDto(line.LineNumber, "rejected", line.Error ?? "Unreadable."));
                    continue;
                }

                // The same validator the registration form and the API already use, so an
                // uploaded device is held to exactly the same rules as a typed one.
                IReadOnlyList<FieldError> errors =
                    SensorRegistrationValidator.Validate(device, out MacAddress address);

                if (errors.Count > 0)
                {
                    rejected++;
                    results.Add(new ImportedDeviceDto(
                        line.LineNumber, "rejected", string.Join(" ", errors.Select(e => e.Message))));
                    continue;
                }

                SensorRegistrationRequest normalised = SensorRegistrationValidator.Normalise(device, address);

                // Imported nodes are marked simulated so the built-in simulator starts
                // publishing for them; without that they would sit in the grid and never
                // report.
                if (!registry.TryRegister(normalised, address, isSimulated: true, out SensorProfileDto existing))
                {
                    duplicates++;
                    results.Add(new ImportedDeviceDto(
                        line.LineNumber, "duplicate", $"{address} is already registered as '{existing.NodeLabel}'."));
                    continue;
                }

                registered++;
                results.Add(new ImportedDeviceDto(line.LineNumber, "registered", $"{normalised.NodeLabel} ({address})"));
            }

            logger.LogInformation(
                "Imported a device list: {Registered} registered, {Duplicates} already known, {Rejected} rejected.",
                registered, duplicates, rejected);

            return Results.Ok(new DeviceImportResponse(registered, duplicates, rejected, results));
        })
            .WithName("ImportSensors")
            .WithSummary("Registers every device in an uploaded .txt list.");

        return app;
    }
}
