namespace Rmb.Install;

/// <summary>HTTP(S) manifest source (M3c-C1 §2.2).</summary>
public sealed class HttpManifestSource(Uri updateUrl, bool allowHttp, HttpMessageHandler? handler = null) : IManifestSource
{
    private const int ManifestSizeLimit = 64 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    private static readonly HttpClient DefaultClient = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
    });

    public async Task<byte[]> GetAsync(CancellationToken cancellationToken)
    {
        if (!updateUrl.IsAbsoluteUri ||
            !(updateUrl.Scheme == Uri.UriSchemeHttps || (allowHttp && updateUrl.Scheme == Uri.UriSchemeHttp)) ||
            updateUrl.UserInfo.Length != 0 || updateUrl.Query.Length != 0 || updateUrl.Fragment.Length != 0)
        {
            throw new ReleaseVerificationException("source", "The configured update URL is invalid.");
        }

        var manifestUrl = new Uri(updateUrl.AbsoluteUri.TrimEnd('/') + "/" + ReleaseFiles.ManifestName);
        using var customClient = handler is null ? null : CreateClient(handler);
        var client = customClient ?? DefaultClient;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(RequestTimeout);

        using var response = await client.GetAsync(manifestUrl, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
            .ConfigureAwait(false);
        if ((int)response.StatusCode is >= 300 and < 400 ||
            (response.RequestMessage?.RequestUri is { } responseUrl && responseUrl != manifestUrl))
        {
            throw new ReleaseVerificationException("source", "The manifest source redirected the request.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new UpdateUnavailableException($"The manifest source returned HTTP {(int)response.StatusCode}.");
        }

        if (response.Content.Headers.ContentLength > ManifestSizeLimit)
        {
            throw TooLarge();
        }

        // The extra byte distinguishes a complete 64 KiB response from a truncated larger response.
        var bytes = new byte[ManifestSizeLimit + 1];
        await using var body = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        var length = await body.ReadAtLeastAsync(bytes, bytes.Length, false, deadline.Token)
            .ConfigureAwait(false);
        return length <= ManifestSizeLimit ? bytes[..length] : throw TooLarge();
    }

    private static HttpClient CreateClient(HttpMessageHandler handler)
    {
        switch (handler)
        {
            case HttpClientHandler { AllowAutoRedirect: true } http:
                http.AllowAutoRedirect = false;
                break;
            case SocketsHttpHandler { AllowAutoRedirect: true } sockets:
                sockets.AllowAutoRedirect = false;
                break;
        }
        return new HttpClient(handler, disposeHandler: false);
    }

    private static ReleaseVerificationException TooLarge() => new("format", "The release manifest exceeds 64 KiB.");
}
