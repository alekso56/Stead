using System.Globalization;
using System.Text;
using Rmb.Host.Control;

namespace Rmb.Host.Presentation;

public sealed class RollingLog(string path, long maxBytes, TimeProvider clock)
{
    private readonly object _gate = new();

    public void Write(string message)
    {
        lock (_gate)
        {
            var time = clock.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);
            var text = Redactor.Redact(message, []).ReplaceLineEndings(" ");
            var line = $"{time} {text}{Environment.NewLine}";
            try
            {
                if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
                {
                    Directory.CreateDirectory(directory);
                }

                var file = new FileInfo(path);
                if (file.Exists && file.Length + Encoding.UTF8.GetByteCount(line) > maxBytes)
                {
                    File.Move(path, path + ".1", overwrite: true);
                }
                File.AppendAllText(path, line);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Diagnostics are best effort and must not interrupt the Host.
            }
        }
    }
}
