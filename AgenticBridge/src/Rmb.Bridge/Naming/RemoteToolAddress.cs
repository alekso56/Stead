namespace Rmb.Bridge.Naming;

/// <summary>Identifies one tool on one MCP server shared by one paired target.</summary>
public sealed record RemoteToolAddress(string TargetAlias, string ServerName, string ToolName);
