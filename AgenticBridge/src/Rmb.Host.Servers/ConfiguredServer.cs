namespace Rmb.Host.Servers;

/// <summary>A server from the Host's settings (M2c-C1 §1.1).</summary>
public sealed record ConfiguredServer(
    string Name, string Type, string? Command = null, string[]? Args = null, Dictionary<string, string>? Env = null,
    string? WorkingDirectory = null, string? Url = null, Dictionary<string, string>? Headers = null, int MemoryLimitMb = 1024)
{
    /// <summary>Values to redact from the activity log.</summary>
    public IEnumerable<string> SecretValues()
    {
        foreach (var value in Env?.Values.AsEnumerable() ?? [])
        {
            yield return value;
        }

        foreach (var value in Headers?.Values.AsEnumerable() ?? [])
        {
            yield return value;
        }

        foreach (var argument in Args ?? [])
        {
            if (argument is { Length: >= 4 })
            {
                yield return argument;
            }
        }
    }
}
