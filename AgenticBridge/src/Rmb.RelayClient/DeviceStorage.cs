using System.Text.Json;

namespace Rmb.RelayClient;

public static class DeviceStorage
{
    public static T Read<T>(string path)
    {
        // A writer can publish a replacement while another executable reads the previous file.
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return JsonSerializer.Deserialize<T>(file, JsonSerializerOptions.Web)
            ?? throw new JsonException($"Expected a value in '{path}'.");
    }

    public static T[] ReadList<T>(string path)
    {
        try
        {
            return Read<T[]>(path);
        }
        catch (FileNotFoundException)
        {
            return [];
        }
    }

    public static void Write<T>(string path, T value, bool overwrite = true) =>
        WriteAtomically(path, JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web), overwrite);

    internal static void WriteAtomically(string path, byte[] bytes, bool overwrite)
    {
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, path, overwrite);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }
}

