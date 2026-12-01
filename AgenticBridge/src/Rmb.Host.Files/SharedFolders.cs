namespace Rmb.Host.Files;

/// <summary>The folders the target owner chose to share.</summary>
public sealed class SharedFolders
{
    public SharedFolders(IEnumerable<string> folderPaths)
    {
        ArgumentNullException.ThrowIfNull(folderPaths);
        Roots = Array.AsReadOnly(folderPaths
            .Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)))
            .Distinct(StringComparer.Ordinal)
            .ToArray());
    }

    public IReadOnlyList<string> Roots { get; }
}
