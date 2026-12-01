using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using ModelContextProtocol.Client;

namespace Rmb.Integration.Tests;

/// <summary>S9, R8, S8: the Bridge's localhost Streamable HTTP endpoint. Contract M2c-C1 §3.</summary>
[Collection(RelayCollection.Name)]
public sealed class HttpEndpointTests(RelayContainer relay) : IAsyncLifetime
{
    private const string InitializeBody =
        """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"probe","version":"1"}}}""";

    private TestChain _chain = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _chain = new TestChain(relay.RelayUrl);
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task T_S9_01_requests_need_the_token_and_no_browser_origin_or_foreign_host()
    {
        var (url, token) = await EnableAndServeAsync();
        using var http = new HttpClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, url, token: null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, url, token: "wrong" + token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(http, url, token, origin: "https://evil.example")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(http, url, token, host: $"evil.example:{url.Port}")).StatusCode);
        Assert.True((await PostAsync(http, url, token)).IsSuccessStatusCode);
    }

    [Fact]
    public async Task T_R8_01_an_mcp_client_with_the_token_gets_the_same_tools_as_over_stdio()
    {
        await _chain.StartHostAsync();
        await _chain.PairAsync();
        var (url, token) = await EnableAndServeAsync();

        await using var client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = url,
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token },
        }), cancellationToken: Ct);
        var names = await WaitForToolAsync(client, $"{_chain.Alias}_files_read_file");

        Assert.Contains($"{_chain.Alias}_files_read_file", names);
    }

    [Fact]
    public async Task T_S9_02_the_endpoint_does_not_listen_on_other_addresses()
    {
        var (url, _) = await EnableAndServeAsync();
        var other = NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up && adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
            .Select(unicast => unicast.Address)
            .FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address));
        if (other is null)
        {
            Assert.Skip("This PC has no non-loopback IPv4 address to try.");
        }

        using var client = new TcpClient();
        var exception = await Record.ExceptionAsync(() => client.ConnectAsync(other!, url.Port, Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct));

        Assert.IsType<SocketException>(exception);
    }

    [Fact]
    public async Task T_S8_03_the_token_is_never_stored_and_a_new_token_replaces_the_old()
    {
        var (url, oldToken) = await EnableAndServeAsync();
        var (_, newToken) = await EnableAsync();
        await TestChain.StopBridgeServicesForAsync(_chain.BridgeData);
        await _chain.ConnectThroughShimAsync();
        using var http = new HttpClient();

        await WaitForStatusAsync(http, url, newToken, HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, url, oldToken)).StatusCode);
        foreach (var file in Directory.EnumerateFiles(_chain.BridgeData, "*", SearchOption.AllDirectories))
        {
            var text = ReadShared(file);
            Assert.DoesNotContain(oldToken, text);
            Assert.DoesNotContain(newToken, text);
        }
    }

    [Fact]
    public async Task T_R8_02_http_disable_turns_the_endpoint_off()
    {
        var (url, _) = await EnableAndServeAsync();

        var disable = await ConsoleProcess.RunAsync(TestChain.BridgeExecutable, TestChain.StartupTimeout, "http-disable", "--data-dir", _chain.BridgeData);
        await TestChain.StopBridgeServicesForAsync(_chain.BridgeData);
        await _chain.ConnectThroughShimAsync();

        Assert.Equal(0, disable.ExitCode);
        using var client = new TcpClient();
        var exception = await Record.ExceptionAsync(() => client.ConnectAsync(IPAddress.Loopback, url.Port, Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct));
        Assert.IsType<SocketException>(exception);
    }

    public async ValueTask DisposeAsync() => await _chain.DisposeAsync();

    private async Task<(Uri Url, string Token)> EnableAsync()
    {
        var enable = await ConsoleProcess.RunAsync(TestChain.BridgeExecutable, TestChain.StartupTimeout, "http-enable", "--data-dir", _chain.BridgeData);
        Assert.True(enable.ExitCode == 0, "http-enable failed: " + enable.Output);
        var url = Regex.Match(enable.Output, @"(?m)^HTTP (http://127\.0\.0\.1:\d+/mcp)\s*$");
        var token = Regex.Match(enable.Output, @"(?m)^TOKEN ([A-Za-z0-9_-]{43})\s*$");
        Assert.True(url.Success && token.Success, "Unexpected http-enable output: " + enable.Output);
        return (new Uri(url.Groups[1].Value), token.Groups[1].Value);
    }

    private async Task<(Uri Url, string Token)> EnableAndServeAsync()
    {
        if (!Directory.Exists(_chain.BridgeData))
        {
            await _chain.InitBridgeAsync();
        }

        var endpoint = await EnableAsync();
        await TestChain.StopBridgeServicesForAsync(_chain.BridgeData);
        await _chain.ConnectThroughShimAsync();
        using var http = new HttpClient();
        await WaitForStatusAsync(http, endpoint.Url, endpoint.Token, HttpStatusCode.OK);
        return endpoint;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient http, Uri url, string? token, string? origin = null, string? host = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(InitializeBody, Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        if (host is not null)
        {
            request.Headers.Host = host;
        }

        return await http.SendAsync(request, Ct);
    }

    private static async Task WaitForStatusAsync(HttpClient http, Uri url, string token, HttpStatusCode expected)
    {
        var deadline = DateTime.UtcNow + TestChain.StartupTimeout;
        string last = "no answer";
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var response = await PostAsync(http, url, token);
                if (response.StatusCode == expected)
                {
                    return;
                }

                last = response.StatusCode.ToString();
            }
            catch (HttpRequestException exception)
            {
                last = exception.Message;
            }

            await Task.Delay(500, Ct);
        }

        Assert.Fail($"The endpoint never answered {expected}; last: {last}");
    }

    private static async Task<string[]> WaitForToolAsync(McpClient client, string name)
    {
        var deadline = DateTime.UtcNow + TestChain.StartupTimeout;
        string[] names = [];
        while (DateTime.UtcNow < deadline)
        {
            names = (await client.ListToolsAsync(cancellationToken: Ct)).Select(tool => tool.Name).ToArray();
            if (names.Contains(name))
            {
                return names;
            }

            await Task.Delay(500, Ct);
        }

        return names;
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
