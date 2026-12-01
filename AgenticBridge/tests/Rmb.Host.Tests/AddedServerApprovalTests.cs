using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Rmb.Host.Control;
using Rmb.Host.Presentation;
using Rmb.Host.Terminal;

namespace Rmb.Host.Tests;

/// <summary>DEV-010 and H17: the AI's server changes are always asked, once, with every value shown. Contract M3f-C1 §6.2.</summary>
public sealed class AddedServerApprovalTests
{
    private static readonly Caller Anna = new("0123456789abcdef0123456789abcdef", "Anna's laptop");
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData("add_server")]
    [InlineData("change_server")]
    [InlineData("remove_server")]
    public void T_ADD_30_no_grant_or_rule_can_cover_a_server_change(string tool)
    {
        var arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{"name":"sqlite","program":"C:\\Tools\\uvx.exe"}""")!;

        Assert.Null(new TerminalGrantScopes().ScopeFor("servers", tool, arguments));
        Assert.Null(new TerminalGrantScopes().ScopeFor("servers", tool, null));
    }

    [Fact]
    public void T_ADD_31_the_approval_shows_every_value_of_the_new_server_and_offers_only_once()
    {
        var approval = new ApprovalViewModel(
            new ApprovalRequest(Anna, "servers", "add_server",
                """{"name":"sqlite","program":"C:\\Tools\\uvx.exe","arguments":["mcp-server-sqlite","--db-path","D:\\Projects\\Rover 3D\\notes.db"],"workingDirectory":"D:\\Projects","environment":{"DB_MODE":"ro","TOKEN":"abc123"}}""")
            {
                Scope = null,
            },
            TimeSpan.FromMinutes(2), _clock);

        Assert.Equal("Anna's laptop wants to add a server", approval.Title);
        Assert.Equal("Servers · runs with your rights on this PC", approval.Where);
        Assert.Equal(
            string.Join("\n",
                "Name: sqlite",
                @"Program: C:\Tools\uvx.exe",
                @"Arguments: mcp-server-sqlite --db-path ""D:\Projects\Rover 3D\notes.db""",
                @"Start in: D:\Projects",
                "Variables: DB_MODE=ro, TOKEN=abc123"),
            approval.Details.ReplaceLineEndings("\n"));
        Assert.False(approval.CanGrant);
        Assert.Equal("This request can only be allowed once.", approval.ScopeText);
    }

    [Fact]
    public void T_ADD_32_change_and_remove_say_what_they_do_and_leave_out_absent_values()
    {
        var change = new ApprovalViewModel(
            new ApprovalRequest(Anna, "servers", "change_server", """{"name":"web","address":"http://localhost:8080/mcp"}""") { Scope = null },
            TimeSpan.FromMinutes(2), _clock);
        var remove = new ApprovalViewModel(
            new ApprovalRequest(Anna, "servers", "remove_server", """{"name":"web"}""") { Scope = null },
            TimeSpan.FromMinutes(2), _clock);

        Assert.Equal("Anna's laptop wants to change a server", change.Title);
        Assert.Equal("Name: web\nAddress: http://localhost:8080/mcp", change.Details.ReplaceLineEndings("\n"));
        Assert.Equal("Anna's laptop wants to remove a server", remove.Title);
        Assert.Equal("Name: web", remove.Details.ReplaceLineEndings("\n"));
    }
}
