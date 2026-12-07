using SmartX.Api.Services;
using SmartX.Core.Contracts;
using SmartX.Core.Mesh;
using SmartX.Core.Telemetry;

namespace SmartX.Api.Endpoints;

// The mesh network: who can hear whom, what is cut off, and the cheapest way home.
public static class MeshEndpoints
{
    public static IEndpointRouteBuilder MapMeshEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/mesh").WithTags("Mesh");

        group.MapGet("/", (MeshTopologyService mesh) => Results.Ok(mesh.View()))
            .WithName("GetMesh")
            .WithSummary("The mesh graph with its minimum spanning tree marked.");

        group.MapGet("/reach", (string? strategy, MeshTopologyService mesh) =>
            Results.Ok(mesh.Reach(strategy ?? "bfs")))
            .WithName("GetMeshReach")
            .WithSummary("Walks the mesh from the gateway and reports what it cannot account for.");

        group.MapGet("/route/{mac}", (string mac, MeshTopologyService mesh) =>
        {
            // The gateway is addressed by name rather than a MAC, so it is let through
            // before the address is parsed.
            if (!string.Equals(mac, MeshLayout.GatewayId, StringComparison.OrdinalIgnoreCase)
                && !MacAddress.TryParse(mac, out _))
            {
                return Results.BadRequest(
                    ApiError.ForField("macAddress", $"'{mac}' is not a valid MAC address."));
            }

            return mesh.Route(mac) is { } route
                ? Results.Ok(route)
                : Results.NotFound();
        })
            .WithName("GetMeshRoute")
            .WithSummary("The hops a node's telemetry takes to reach the gateway.");

        return app;
    }
}
