using SmartX.Api.Security;
using SmartX.Api.Services;
using SmartX.Core.Contracts;
using SmartX.Core.Realtime;
using SmartX.Core.Telemetry;

namespace SmartX.Api.Endpoints;

// Telemetry ingestion and the dashboard's fleet snapshot.
public static class TelemetryEndpoints
{
    public static IEndpointRouteBuilder MapTelemetryEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder telemetry = app.MapGroup("/api/telemetry").WithTags("Telemetry");

        telemetry.MapPost("/", (
            TelemetryIngestRequest request,
            DeviceRegistry registry,
            TelemetryIntake intake) =>
        {
            // Checked here, processed later. The device finds out straight away that its
            // packet was unusable, and a usable one is acknowledged without waiting for the
            // gateway to fold it into the fleet.
            string? error = registry.Validate(request);

            if (error is not null)
            {
                return Results.BadRequest(
                    ApiError.ForField(nameof(TelemetryIngestRequest.MacAddress), error));
            }

            StreamPriority priority = intake.Accept(request, DateTimeOffset.UtcNow);

            return Results.Accepted(
                "/api/stream/snapshot",
                new TelemetryAcceptedResult(priority, intake.Depth));
        })
            .RequireAuthorization(GatewayPolicies.Ingest)
            .WithName("IngestTelemetry")
            .WithSummary("Queues a telemetry sample, urgently if the reading warrants it.");

        telemetry.MapPost("/batch", (
            List<TelemetryIngestRequest> batch,
            DeviceRegistry registry,
            TelemetryIntake intake) =>
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var rejected = new List<FieldError>();
            int accepted = 0;
            int urgent = 0;

            foreach (TelemetryIngestRequest request in batch)
            {
                string? error = registry.Validate(request);

                if (error is not null)
                {
                    rejected.Add(new FieldError(request.MacAddress, error));
                    continue;
                }

                if (intake.Accept(request, now) != StreamPriority.Normal)
                {
                    urgent++;
                }

                accepted++;
            }

            // Accept the valid packets rather than rejecting the whole batch, so one
            // misconfigured node cannot block the rest of the fleet.
            return Results.Ok(new BatchIngestResult(accepted, rejected, urgent));
        })
            .RequireAuthorization(GatewayPolicies.Ingest)
            .WithName("IngestTelemetryBatch")
            .WithSummary("Queues a batch of telemetry samples.");

        telemetry.MapPost("/flush", (DeviceRegistry registry) =>
        {
            List<TelemetryPacket<float>> transferred = registry.FlushStagedBatches();

            return Results.Ok(new StagingFlushResult(
                transferred.Count,
                transferred.Capacity,
                transferred.Count == transferred.Capacity));
        })
            .WithName("FlushStagedTelemetry")
            .WithSummary("Transfers staged jagged batches into a pre-sized List<T>.");

        app.MapGet("/api/fleet/snapshot", (DeviceRegistry registry) =>
                Results.Ok(registry.Snapshot(DateTimeOffset.UtcNow)))
            .WithTags("Fleet")
            .WithName("FleetSnapshot")
            .WithSummary("Everything the dashboard needs for one refresh.");

        RouteGroupBuilder alerts = app.MapGroup("/api/alerts").WithTags("Alerts");

        alerts.MapPost("/{id:guid}/acknowledge", (Guid id, DeviceRegistry registry) =>
                registry.AcknowledgeAlert(id) ? Results.NoContent() : Results.NotFound())
            .WithName("AcknowledgeAlert")
            .WithSummary("Marks one alert as seen.");

        alerts.MapDelete("/acknowledged", (DeviceRegistry registry) =>
                Results.Ok(new { cleared = registry.ClearAcknowledgedAlerts() }))
            .WithName("ClearAcknowledgedAlerts")
            .WithSummary("Removes every acknowledged alert from the ledger.");

        return app;
    }
}

// The outcome of a batch upload. Urgent counts the accepted packets that were queued ahead
// of the routine stream because the reading was out of range.
public sealed record BatchIngestResult(int Accepted, IReadOnlyList<FieldError> Rejected, int Urgent);

// What one accepted packet is told. QueueDepth is what was already waiting when it was taken
// in, so a device can tell whether the gateway is keeping up.
public sealed record TelemetryAcceptedResult(StreamPriority Priority, int QueueDepth);

// The result of flushing the staging buffer. ExactlySized is true when capacity equals count,
// showing the list was created at its final size rather than growing as items were added.
public sealed record StagingFlushResult(int Transferred, int ListCapacity, bool ExactlySized);
