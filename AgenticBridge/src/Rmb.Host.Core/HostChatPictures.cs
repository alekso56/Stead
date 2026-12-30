using Rmb.Host.Files;

namespace Rmb.Host.Core;

public sealed partial class HostEngine
{
    public Task<SharedImage> ReadChatPictureAsync(string path, CancellationToken cancellationToken) =>
        Task.Run(() => new SharedImageReader(new SharedFolders(settings.SharedFolders)).ReadAsync(path, cancellationToken), cancellationToken);
}
