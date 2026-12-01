namespace Rmb.RelayClient;

/// <summary>What an uninstall cleanup could not remove (M3c-C1 §3).</summary>
public sealed record UninstallReport(IReadOnlyList<string> Problems);
