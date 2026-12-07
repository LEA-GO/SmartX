namespace SmartX.Api.Security;

public static class GatewayPolicies
{
    // Everything the console reads or changes. This is the fallback policy, so an endpoint is
    // protected unless it says otherwise.
    public const string Console = "Console";

    // Registering a node and publishing telemetry, which both an operator at the console and a
    // device on the mesh legitimately do.
    public const string Ingest = "Ingest";
}
