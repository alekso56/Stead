namespace Rmb.RelayClient;

/// <summary>The user folders that hold other apps' configuration (M3a-C1 §1).</summary>
public sealed record UserFolders(string AppData, string LocalAppData, string UserProfile)
{
    public static UserFolders Current() => new(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public static UserFolders UnderProfile(string root) => new(
        Path.Combine(root, "AppData", "Roaming"), Path.Combine(root, "AppData", "Local"), root);
}