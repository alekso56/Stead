namespace Rmb.Integration.Tests;

/// <summary>The docker CLI gets the deployment gate's pipe in the spelling it accepts (no Docker needed).</summary>
public sealed class DockerHostTests
{
    [Theory]
    [InlineData("npipe://./pipe/rmb-gate-0123", "npipe:////./pipe/rmb-gate-0123")]
    [InlineData("NPIPE://./pipe/x", "npipe:////./pipe/x")]
    [InlineData("npipe:////./pipe/docker_engine", null)]
    [InlineData("tcp://192.168.1.20:2375", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void T_GATE_01_the_cli_gets_a_named_pipe_in_its_own_spelling(string? dockerHost, string? expected)
    {
        Assert.Equal(expected, DockerHost.CliDockerHost(dockerHost));
    }
}
