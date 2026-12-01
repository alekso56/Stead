namespace Rmb.Bridge.Naming;

/// <summary>Persists the exposed-name table so names stay the same across restarts.</summary>
public interface IAliasStore
{
    IReadOnlyDictionary<string, RemoteToolAddress> Load();

    void Save(IReadOnlyDictionary<string, RemoteToolAddress> aliases);
}
