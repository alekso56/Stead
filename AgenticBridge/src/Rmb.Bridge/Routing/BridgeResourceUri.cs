using System.Diagnostics.CodeAnalysis;

namespace Rmb.Bridge.Routing;

internal sealed record BridgeResourceUri(string TargetAlias, string ServerName, string OriginalUri)
{
    private const string Scheme = "rmb://";

    public static string Expose(string targetAlias, string serverName, string originalUri) =>
        ExposeTemplate(targetAlias, serverName, Uri.EscapeDataString(originalUri));

    public static string ExposeTemplate(string targetAlias, string serverName, string template) =>
        $"{Scheme}{Uri.EscapeDataString(targetAlias)}/{Uri.EscapeDataString(serverName)}/{template}";

    public static bool TryParse(string? exposed, [NotNullWhen(true)] out BridgeResourceUri? resource)
    {
        resource = null;
        if (exposed is null || !exposed.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var parts = exposed[Scheme.Length..].Split('/', 3);
        if (parts.Length != 3
            || !TryDecodeComponent(parts[0], out var targetAlias)
            || !TryDecodeComponent(parts[1], out var serverName))
        {
            return false;
        }

        var originalUri = parts[2];
        // Expanded templates retain their own URI escapes. A listed URI has one additional layer of escaping.
        if (!Uri.IsWellFormedUriString(originalUri, UriKind.Absolute)
            && (!TryDecodeComponent(originalUri, out originalUri)
                || !Uri.IsWellFormedUriString(originalUri, UriKind.Absolute)))
        {
            return false;
        }

        resource = new BridgeResourceUri(targetAlias, serverName, originalUri);
        return true;
    }

    private static bool TryDecodeComponent(string component, out string decoded)
    {
        decoded = Uri.UnescapeDataString(component);
        return decoded.Length > 0
            && Uri.EscapeDataString(decoded).Equals(component, StringComparison.OrdinalIgnoreCase);
    }
}
