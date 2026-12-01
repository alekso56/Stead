using Microsoft.Extensions.DependencyInjection.Extensions;
using Rmb.Relay;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddSingleton(services => ClientAddressOptions.Read(services.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton<RelayStore>();
builder.Services.AddSingleton<RelayConnections>();
builder.Services.AddSingleton<RelayWebSocket>();

var app = builder.Build();
var publicHost = app.Configuration["RELAY_PUBLIC_HOST"];
if (string.IsNullOrWhiteSpace(publicHost))
{
    throw new InvalidOperationException("RELAY_PUBLIC_HOST must be configured.");
}

// Validate the proxy and pairing-limit settings before serving requests.
app.Services.GetRequiredService<ClientAddressOptions>();
app.Services.GetRequiredService<RelayConnections>();
app.Services.GetRequiredService<RelayStore>().Initialize();
app.UseWebSockets();
app.MapGet("/healthz", () => Results.Json(new { status = "ok", publicHost }));
app.Map("/v1/ws", (HttpContext context, RelayWebSocket relay) => relay.HandleAsync(context));
var updatesPath = app.Configuration["RELAY_UPDATES_PATH"] ?? "/updates";
app.Map("/updates/{product}/{file}", (HttpContext context, string product, string file) =>
    UpdateFiles.Serve(context, updatesPath, product, file));
app.Run();

/// <summary>Exposed so tests can host the relay in-process.</summary>
public partial class Program;
