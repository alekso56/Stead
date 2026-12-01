using System.Text.Json;
using Rmb.Host.Control;
using Rmb.Host.Terminal;

namespace Rmb.Host.Core;

/// <summary>Adds the Terminal's working folder to an approval request (M3bG-C1 §1.3).</summary>
public static class TerminalApproval
{
    public static ApprovalRequest WithWorkingDirectory(ApprovalRequest request, string defaultDirectory)
    {
        if ((request.Server, request.Tool) != ("terminal", "run_command"))
        {
            return request;
        }

        try
        {
            using var document = JsonDocument.Parse(request.Arguments);
            var arguments = document.RootElement;
            if (arguments.ValueKind != JsonValueKind.Object)
            {
                return request with { WorkingDirectory = null };
            }

            string? requested = null;
            if (arguments.TryGetProperty("workingDirectory", out var workingDirectory))
            {
                if (workingDirectory.ValueKind != JsonValueKind.String)
                {
                    return request with { WorkingDirectory = null };
                }

                requested = workingDirectory.GetString();
            }

            return request with { WorkingDirectory = TerminalServer.ResolveWorkingDirectory(requested, defaultDirectory) };
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or PathTooLongException)
        {
            // The preview may contain truncated JSON or a path the Terminal will reject at execution.
            return request with { WorkingDirectory = null };
        }
    }
}
