using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Rmb.Relay.Tests;

/// <summary>The relay hosted in-process with a fake clock, a temporary data folder and captured logs.</summary>
public sealed class RelayHost : WebApplicationFactory<Program>
{
    private readonly string? _publicHost;
    private readonly IReadOnlyDictionary<string, string> _settings;
    private readonly IPAddress? _peer;

    /// <param name="peer">When set, every request appears to come from this address (as a proxy in front of the relay would).</param>
    public RelayHost(
        string? publicHost = "relay.test.invalid", IReadOnlyDictionary<string, string>? settings = null, IPAddress? peer = null)
    {
        _publicHost = publicHost;
        _settings = settings ?? new Dictionary<string, string>();
        _peer = peer;
    }

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero));

    public string DataPath { get; } = Directory.CreateTempSubdirectory("rmb-relay-").FullName;

    public ConcurrentQueue<string> LogMessages { get; } = new();

    public Uri WebSocketUri => new UriBuilder(new Uri(Server.BaseAddress, "/v1/ws")) { Scheme = "ws" }.Uri;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("RELAY_PUBLIC_HOST", _publicHost ?? string.Empty);
        builder.UseSetting("RELAY_DATA_PATH", DataPath);
        foreach (var (name, value) in _settings)
        {
            builder.UseSetting(name, value);
        }

        builder.ConfigureLogging(logging => logging.AddProvider(new QueueLoggerProvider(LogMessages)));
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Clock);
            if (_peer is not null)
            {
                services.AddSingleton<IStartupFilter>(new PeerAddressFilter(_peer));
            }
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            SqliteFilesRelease();
            try
            {
                Directory.Delete(DataPath, recursive: true);
            }
            catch (IOException)
            {
                // A file may still be held briefly by SQLite; the temp folder is cleaned by the OS later.
            }
        }
    }

    private static void SqliteFilesRelease()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    /// <summary>Test-only: sets the connection's remote address before the relay's own middleware runs.</summary>
    private sealed class PeerAddressFilter(IPAddress peer) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = peer;
                return nextMiddleware(context);
            });
            next(app);
        };
    }

    private sealed class QueueLoggerProvider(ConcurrentQueue<string> messages) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new QueueLogger(messages);

        public void Dispose()
        {
        }
    }

    private sealed class QueueLogger(ConcurrentQueue<string> messages) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            messages.Enqueue(formatter(state, exception) + (exception is null ? string.Empty : " " + exception));
    }
}
