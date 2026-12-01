namespace Rmb.Bridge.Connect;

internal static class ConfigFile
{
    public static bool SameCommand(string expected, string? actual) =>
        string.Equals(expected, actual, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static bool TryWrite(string path, byte[] content, bool overwrite)
    {
        var temporaryPath = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }

            try
            {
                File.Move(temporaryPath, path, overwrite);
                return true;
            }
            catch (IOException) when (!overwrite && Path.Exists(path))
            {
                return false;
            }
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }
}
