using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Net.Http.Headers;
using ModelContextProtocol.AspNetCore;
using Rmb.Bridge.Routing;

namespace Rmb.Bridge.App;

internal static class BridgeHttpEndpoint
{
    public const string Path = "/mcp";

    public static Task RunAsync(BridgeServer bridge, HttpEndpointSettings settings, CancellationToken cancellationToken) =>
        ((IHost)Create(bridge, settings)).RunAsync(cancellationToken);

    internal static WebApplication Create(BridgeServer bridge, HttpEndpointSettings settings)
    {
        // Only this explicit listener is configured. The embedded host has no request logging providers.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(options => options.Listen(IPAddress.Loopback, settings.Port));
        builder.Services.AddRouting();
        var bridgeOptions = bridge.CreateServerOptions();
        builder.Services.AddMcpServer(options =>
        {
            options.ServerInfo = bridgeOptions.ServerInfo;
            options.Capabilities = bridgeOptions.Capabilities;
            options.Handlers = bridgeOptions.Handlers;
            options.Filters = bridgeOptions.Filters;
        }).WithHttpTransport(options =>
        {
            // List changes, sampling, and elicitation need an MCP session.
            options.SessionMode = HttpServerSessionMode.Stateful;
            options.ConfigureSessionOptions = (_, sessionOptions, _) =>
            {
                sessionOptions.ServerInstructions = BridgeInstructions.For(bridge.OfferChatInstructions, bridge.Images is not null);
                return Task.CompletedTask;
            };
        });

        var app = builder.Build();
        var loopbackHost = settings.LoopbackHost;
        var localhost = $"localhost:{settings.Port.ToString(CultureInfo.InvariantCulture)}";
        app.Use((context, next) =>
        {
            var headers = context.Request.Headers;
            var host = context.Request.Host.Value;
            if (headers.ContainsKey(HeaderNames.Origin)
                || (!string.Equals(host, loopbackHost, StringComparison.Ordinal)
                    && !string.Equals(host, localhost, StringComparison.OrdinalIgnoreCase)))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            }

            if (headers.Authorization.Count != 1
                || !AuthenticationHeaderValue.TryParse(headers.Authorization[0], out var authorization)
                || !string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
                || authorization.Parameter is not { } token
                || !settings.MatchesToken(token))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate = "Bearer";
                return Task.CompletedTask;
            }

            headers.Remove(HeaderNames.Authorization);
            return next(context);
        });
        app.MapMcp(Path);
        return app;
    }
}
