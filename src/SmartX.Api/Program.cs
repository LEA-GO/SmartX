using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using SmartX.Api.Endpoints;
using SmartX.Api.Hubs;
using SmartX.Api.Security;
using SmartX.Api.Services;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// The host only does this automatically in Development, so without it a build run with
// no ASPNETCORE_ENVIRONMENT set returns 404 for the whole client. No-op once published.
builder.WebHost.UseStaticWebAssets();

var gatewayOptions = new GatewayOptions();
builder.Configuration.GetSection(GatewayOptions.SectionName).Bind(gatewayOptions);

// Enums travel as names, so the JSON stays readable and adding a category later cannot
// renumber an existing one.
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddSingleton(gatewayOptions);
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddSingleton(provider =>
    new DeviceRegistry(TimeSpan.FromSeconds(
        provider.GetRequiredService<GatewayOptions>().DisconnectAfterSeconds)));

builder.Services.AddSingleton<AttachmentStore>();
builder.Services.AddSingleton<SessionStore>();
builder.Services.AddSingleton<FirebaseAuthenticator>();
builder.Services.AddHttpClient();

// The command stream. Each of these holds part of the gateway's live state, so they are
// singletons like the registry: one intake queue, one command log, one set of faults and
// one engine learning from what the operators do.
builder.Services.AddSingleton<TelemetryIntake>();
builder.Services.AddSingleton<HistoryStore>();
builder.Services.AddSingleton<SuggestionService>();
builder.Services.AddSingleton<CommandDispatcher>();
builder.Services.AddSingleton<FaultTracker>();
builder.Services.AddSingleton<FleetAdvisor>();
builder.Services.AddSingleton<CommandStreamView>();
builder.Services.AddSingleton<MeshTopologyService>();

builder.Services.AddAuthentication(GatewayAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, GatewayAuthenticationHandler>(
        GatewayAuthenticationHandler.SchemeName,
        configureOptions: null);

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(
        GatewayPolicies.Console,
        policy => policy.RequireRole(GatewayAuthenticationHandler.OperatorRole));

    options.AddPolicy(
        GatewayPolicies.Ingest,
        policy => policy.RequireRole(
            GatewayAuthenticationHandler.OperatorRole,
            GatewayAuthenticationHandler.DeviceRole));

    // Applied to every endpoint that does not state its own requirement, so forgetting
    // to protect a new one closes it rather than opening it. This covers the hub too.
    options.FallbackPolicy = options.GetPolicy(GatewayPolicies.Console);
});

builder.Services.AddGatewayRateLimiting();

builder.Services.AddSignalR();
builder.Services.AddSingleton<ITelemetryNotifier, TelemetryNotifier>();

builder.Services.AddHostedService<FleetSweepService>();
builder.Services.AddHostedService<TelemetryBroadcaster>();
builder.Services.AddHostedService<TelemetrySimulator>();

// Drains the intake and keeps the fault list current. The seeder only replays a sample
// history when SeedSuggestionHistory is turned on.
builder.Services.AddHostedService<TelemetryStreamService>();
builder.Services.AddHostedService<CommandStreamService>();
builder.Services.AddHostedService<SuggestionSeeder>();

builder.Services.AddOpenApi();

WebApplication app = builder.Build();

gatewayOptions.ResolveMasterKey(app.Logger);
gatewayOptions.ResolveDeviceKey(app.Logger);

// Created up front, so a bad key or an unwritable data directory fails at startup rather
// than on someone's first upload.
_ = app.Services.GetRequiredService<AttachmentStore>();

// Without a Firebase project nobody can sign in, so warn at startup.
if (!gatewayOptions.Firebase.IsConfigured)
{
    app.Logger.LogWarning("Firebase is not configured, so no operator will be able to sign in.");
}

if (app.Environment.IsDevelopment())
{
    // Only mapped outside production, so an anonymous API document is not a way into a
    // deployed gateway.
    app.MapOpenApi().AllowAnonymous();
    app.UseWebAssemblyDebugging();
}

app.UseStatusCodePages();

// Serves the Blazor client from this same host, which is why the client needs no CORS
// setup and the whole stack starts with one command. Before authentication, because the
// login page has to be reachable by someone who is not signed in.
app.UseBlazorFrameworkFiles();

// app.css is not fingerprinted, so browsers are told to check for a newer copy before reusing it.
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache",
});

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// Anonymous because the container health check runs before anyone has signed in.
app.MapGet("/api/gateway/health", (DeviceRegistry registry) => Results.Ok(new
{
    status = "online",
    registeredNodes = registry.Count,
    serverTimeUtc = DateTimeOffset.UtcNow,
    version = typeof(Program).Assembly.GetName().Version?.ToString() ?? "1.0.0",
}))
    .AllowAnonymous()
    .WithTags("Gateway")
    .WithName("GatewayHealth");

app.MapHub<TelemetryHub>(TelemetryHub.Route);

app.MapAuthEndpoints();
app.MapSensorEndpoints();
app.MapTelemetryEndpoints();
app.MapAttachmentEndpoints();
app.MapTopologyEndpoints();
app.MapCommandEndpoints();
app.MapStreamEndpoints();
app.MapMeshEndpoints();

// Anything the API did not claim is a client-side route, so hand it the page and let
// the Blazor router resolve it. This makes a reload on /ingestion work, and it is
// anonymous because the page it returns is what shows the login form.
app.MapFallbackToFile("index.html").AllowAnonymous();

app.Run();

// Exposed so endpoint handlers can take a typed ILogger.
public partial class Program;
