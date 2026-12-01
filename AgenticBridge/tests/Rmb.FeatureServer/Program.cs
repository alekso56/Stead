using Rmb.FeatureServer;

// Test fixture (M2c-C1 §4): an MCP server that uses every feature the pass-through tests need.
if (Environment.GetEnvironmentVariable("RMB_FIXTURE_PID_FILE") is { Length: > 0 } pidFile)
{
    File.WriteAllText(pidFile, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
}

return args is ["--http", var port]
    ? await FeatureServerHost.RunHttpAsync(int.Parse(port, System.Globalization.CultureInfo.InvariantCulture))
    : await FeatureServerHost.RunStdioAsync();