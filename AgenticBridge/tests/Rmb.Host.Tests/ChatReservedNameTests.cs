using Rmb.Host.Core;
using Rmb.Host.Servers;

namespace Rmb.Host.Tests;

/// <summary>FS §3.8: the name chat is reserved for the built-in chat server. Contract M3j-C1 §4.</summary>
public sealed class ChatReservedNameTests
{
    private const string Uvx = @"C:\Tools\uvx.exe";

    private static readonly ServerProbe Probe = new(path => path == Uvx, _ => false, _ => null);

    [Fact]
    public void T_CHAT_38_an_added_server_cannot_be_called_chat()
    {
        var program = new ServerDraft("chat", ServerKind.Program, Uvx, ["serve"], null, null, null);
        var address = new ServerDraft("chat", ServerKind.Address, Address: "http://localhost:8080/mcp");

        foreach (var draft in new[] { program, address })
        {
            var problem = Assert.Single(AddedServerRules.Check(draft, [], Probe));
            Assert.Equal("name", problem.Field);
            Assert.Equal("chat is built in. Choose another name.", problem.Message);
        }

        Assert.Empty(AddedServerRules.Check(program with { Name = "chat-helper" }, [], Probe));
        Assert.Empty(AddedServerRules.Check(program with { Name = "chats" }, [], Probe));
    }
}
