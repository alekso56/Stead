using Microsoft.AspNetCore.Http.Features;

namespace Rmb.Relay;

internal static class UpdateFiles
{
    public static IResult Serve(HttpContext context, string updatesPath, string product, string file)
    {
        if (!HttpMethods.IsGet(context.Request.Method) || product is not ("host" or "bridge") ||
            file.Length is < 1 or > 128 || !file.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-') ||
            file.Contains("..", StringComparison.Ordinal) || !IsExactPath(context, $"/updates/{product}/{file}"))
        {
            return Results.NotFound();
        }

        var extension = Path.GetExtension(file);
        if (extension is not (".json" or ".nupkg" or ".exe"))
        {
            return Results.NotFound();
        }

        var productPath = Path.Combine(updatesPath, product);
        var filePath = Path.Combine(productPath, file);
        FileStream stream;
        try
        {
            // Keep the public route inside the update folder, including when it contains links.
            if ((File.GetAttributes(productPath) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(filePath) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                return Results.NotFound();
            }

            stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Results.NotFound();
        }

        var json = extension == ".json";
        if (json)
        {
            context.Response.Headers.CacheControl = "no-cache";
        }

        return Results.File(stream, json ? "application/json" : "application/octet-stream");
    }

    private static bool IsExactPath(HttpContext context, string expected)
    {
        if (!string.Equals(context.Request.Path.Value, expected, StringComparison.Ordinal))
        {
            return false;
        }

        // Kestrel can normalize dot segments before route matching. Validate the original path too.
        var rawTarget = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (string.IsNullOrEmpty(rawTarget))
        {
            return true;
        }

        var query = rawTarget.IndexOf('?');
        var rawPath = query < 0 ? rawTarget : rawTarget[..query];
        return string.Equals(Uri.UnescapeDataString(rawPath), expected, StringComparison.Ordinal);
    }
}
