using System.ComponentModel;

namespace Rmb.Bridge.Presentation;

/// <summary>The "Images from your PCs" card (M3n-C1 §6.6).</summary>
/// <param name="folder">The transfer folder now.</param>
/// <param name="change">Saves a new folder; returns why it can't be used, or null.</param>
public sealed class ImageFolderViewModel(string folder, Func<string, string?> change) : INotifyPropertyChanged
{
    public const string Heading = "Images from your PCs";

    public const string Help = "Images the AI copies from a PC are kept here. The AI can only send a PC images that are in this folder.";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Folder { get; private set; } = folder;

    public string Message { get; private set; } = string.Empty;

    /// <summary>Uses another folder, or shows why it can't be used and keeps the old one.</summary>
    public void Change(string newFolder)
    {
        var problem = change(newFolder);
        if (problem is null)
        {
            Folder = newFolder;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Folder)));
        }

        Report(problem ?? string.Empty);
    }

    /// <summary>Shows a problem under the folder.</summary>
    public void Report(string message)
    {
        Message = message;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Message)));
    }
}
