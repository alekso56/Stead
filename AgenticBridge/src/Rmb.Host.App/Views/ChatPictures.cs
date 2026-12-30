using System.IO;
using System.Windows.Media.Imaging;
using Rmb.Host.Files;

namespace Rmb.Host.App.Views;

/// <summary>A chat picture ready to show; the name is the file's real one.</summary>
internal sealed record ShownPicture(string Name, BitmapSource Image);

/// <summary>The pictures of one visit to the Chat page, each read once (M3o-C3 §4.3).</summary>
internal sealed class ChatPictures(Func<string, CancellationToken, Task<SharedImage>> read)
{
    // A shown picture takes up to 10 MB, so scrolling through a long chat must not keep them all.
    private const int MaxKept = 20;

    private readonly List<(string Path, Task<ShownPicture> Picture)> _kept = [];
    private readonly CancellationTokenSource _stop = new();

    // One at a time: a large picture needs much memory while it is opened.
    private readonly SemaphoreSlim _turn = new(1);

    public Task<ShownPicture> LoadAsync(string path)
    {
        foreach (var kept in _kept)
        {
            if (string.Equals(kept.Path, path, StringComparison.OrdinalIgnoreCase))
            {
                return kept.Picture;
            }
        }

        if (_kept.Count == MaxKept)
        {
            _kept.RemoveAt(0);
        }

        var picture = ReadAsync(path);
        _kept.Add((path, picture));
        return picture;
    }

    /// <summary>The page is no longer shown: what isn't read yet is no longer wanted.</summary>
    public void Stop() => _stop.Cancel();

    private async Task<ShownPicture> ReadAsync(string path)
    {
        await _turn.WaitAsync(_stop.Token);
        try
        {
            var image = await read(path, _stop.Token);
            return await Task.Run(() => new ShownPicture(image.Name, Open(image, _stop.Token)), _stop.Token);
        }
        finally
        {
            _turn.Release();
        }
    }

    private static BitmapSource Open(SharedImage image, CancellationToken cancellationToken)
    {
        // The same limits as for the images an AI looks at (M3n-C1 §5.3).
        var prepared = new WpfImagePreparer().Prepare(image.Bytes, image.Kind, cancellationToken)
            ?? throw new SharedImageException(SharedImageReader.NotAPicture);
        try
        {
            using var stream = new MemoryStream(prepared.Bytes.ToArray(), writable: false);
            var opened = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
            opened.Freeze();
            return opened;
        }
        catch (Exception exception) when (WpfImagePreparer.IsUnreadableImage(exception))
        {
            throw new SharedImageException(SharedImageReader.NotAPicture);
        }
    }
}
