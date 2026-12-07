using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using SmartX.Client;
using SmartX.Client.Services;

WebAssemblyHostBuilder builder = WebAssemblyHostBuilder.CreateDefault(args);

builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// The client is served by the same host as the API, so the base address is the origin it
// was loaded from. That is why there is no CORS setup.
builder.Services.AddScoped(_ => new HttpClient
{
    BaseAddress = new Uri(builder.HostEnvironment.BaseAddress),
    Timeout = TimeSpan.FromSeconds(30),
});

builder.Services.AddScoped<SmartXApiClient>();
builder.Services.AddScoped<ThemeService>();

// One instance answers both the framework, which asks through the base type, and the
// login page, which needs the sign-in and sign-out calls on the concrete one.
builder.Services.AddAuthorizationCore();
builder.Services.AddScoped<GatewayAuthenticationStateProvider>();
builder.Services.AddScoped<AuthenticationStateProvider>(
    provider => provider.GetRequiredService<GatewayAuthenticationStateProvider>());

builder.Services.AddSingleton<IWebAssemblyHostEnvironmentAccessor>(
    new HostEnvironmentHubUrlAccessor(builder.HostEnvironment.BaseAddress));

builder.Services.AddScoped<TelemetryConnection>();

// The fleet and the command stream are held for the life of the application rather than by
// the pages that show them, so moving between the two workspaces keeps what is on screen
// and keeps the live connection open. In WebAssembly a scoped service is one per
// application, which is that lifetime.
builder.Services.AddScoped<FleetState>();
builder.Services.AddScoped<CommandStreamState>();

await builder.Build().RunAsync();
