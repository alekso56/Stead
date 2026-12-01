using System.Text.Json;
using Rmb.Host.Control;
using Rmb.Host.Terminal;

namespace Rmb.Host.Tests;

/// <summary>DEV-006: what a Terminal approval may cover. Contract M3bF-C1 §2.3.</summary>
public sealed class TerminalGrantScopesTests
{
    private readonly TerminalGrantScopes _scopes = new();

    public static TheoryData<string, string[]> Grantable => new()
    {
        { "git status", ["git"] },
        { "git log --oneline -5", ["git"] },
        { "git status | Select-String modified; Get-Date", ["git", "Select-String", "Get-Date"] },
        { "Get-ChildItem -Path 'C:\\Users' -Recurse", ["Get-ChildItem"] },
        { "Get-Date $(Remove-Item x)", ["Get-Date", "Remove-Item"] },
        { "if ($true) { Remove-Item x }", ["Remove-Item"] },
        { "1..3 | ForEach-Object { Stop-Process -Id $_ }", ["ForEach-Object", "Stop-Process"] },
        { "Get-Process | ? { $_.CPU -gt 10 } | % -Process { $_.Name }", ["Get-Process", "?", "%"] },
        { "GIT status; git diff", ["GIT"] },
        { "Get-Date 2>&1", ["Get-Date"] },
        { "Get-ChildItem | Select-Object @{ n = 'x'; e = { Get-Date } }", ["Get-ChildItem", "Select-Object", "Get-Date"] },
        { "gci; Get-ChildItem", ["gci", "Get-ChildItem"] },
    };

    public static TheoryData<string> OnceOnly => new()
    {
        "",
        "   ",
        "git status &&",
        "1 + 1",
        "$a = 5",
        "[IO.File]::Delete('C:\\x.txt')",
        "(Get-Process notepad).Kill()",
        "Get-Date > C:\\x.txt",
        "Get-Date >> out.txt",
        "& $command",
        "& { Remove-Item x }",
        ".\\run.ps1",
        "C:\\tools\\x.exe --flag",
        "./tool",
        "setup.bat",
        "script.cmd /q",
        "iex 'Remove-Item x'",
        "Invoke-Expression $text",
        "Start-Process notepad",
        "start notepad",
        "cmd /c del x",
        "powershell.exe -c Get-Date",
        "PWSH -c Get-Date",
        "Set-Alias git Remove-Item; git x",
        "Add-Type -TypeDefinition $code",
        "Get-Item x | % Delete",
        "Get-Process | ForEach-Object -MemberName Kill",
        "Get-Process | Where-Object CPU -gt 10",
        "Get-Date; rundll32 x.dll,Entry",
        // M3bF-C2: lines that load code, cast to a type with side effects, or change what a later name runs.
        "using module .\\evil.psm1; Get-Date",
        "using assembly C:\\evil.dll; Get-Date",
        "#requires -Modules Evil\nGet-Date",
        "[IO.StreamWriter]'C:\\x.txt'; Get-Date",
        "[System.IO.StreamWriter]$w = 'C:\\x.txt'; Get-Date",
        "$env:Path = 'C:\\x'; git status",
        "${env:PATH} = 'C:\\x'; git status",
        "$env:Path += ';C:\\x'; git status",
        "Set-Item env:Path 'C:\\x'; git status",
        "Set-Item alias:git Remove-Item; git x",
        "New-Item -Path Function:git -Value { Remove-Item x }; git",
        "New-Object IO.StreamWriter 'C:\\x.txt'",
    };

    public static TheoryData<string, string[]> GrantableWithSafeCasts => new()
    {
        { "[int]$n = 5; Get-Date", ["Get-Date"] },
        { "Get-Date -Date ([datetime]'2026-01-01')", ["Get-Date"] },
        { "[string[]]$names = 'a', 'b'; Write-Output $names", ["Write-Output"] },
        { "[pscustomobject]@{ a = 1 } | Format-List", ["Format-List"] },
        { "Write-Output $env:Path", ["Write-Output"] },
    };

    [Theory]
    [MemberData(nameof(GrantableWithSafeCasts))]
    public void T_D6_05_casts_to_plain_value_types_and_reading_variables_stay_grantable(string command, string[] expected)
    {
        var scope = _scopes.ScopeFor("terminal", "run_command", Arguments(command));

        Assert.NotNull(scope);
        Assert.Equal(expected, scope.Commands);
    }

    [Theory]
    [MemberData(nameof(Grantable))]
    public void T_D6_01_a_grantable_line_lists_every_command_once_in_order(string command, string[] expected)
    {
        var scope = _scopes.ScopeFor("terminal", "run_command", Arguments(command));

        Assert.NotNull(scope);
        Assert.False(scope.IsWholeTool);
        Assert.Equal(expected, scope.Commands);
    }

    [Theory]
    [MemberData(nameof(OnceOnly))]
    public void T_D6_02_a_line_that_could_hide_other_actions_can_only_be_allowed_once(string command)
    {
        Assert.Null(_scopes.ScopeFor("terminal", "run_command", Arguments(command)));
    }

    [Fact]
    public void T_D6_03_a_missing_or_non_string_command_can_only_be_allowed_once()
    {
        Assert.Null(_scopes.ScopeFor("terminal", "run_command", null));
        Assert.Null(_scopes.ScopeFor("terminal", "run_command", new Dictionary<string, JsonElement>()));
        Assert.Null(_scopes.ScopeFor("terminal", "run_command",
            new Dictionary<string, JsonElement> { ["command"] = JsonSerializer.SerializeToElement(42) }));
    }

    [Fact]
    public void T_D6_04_other_tools_are_scoped_to_the_whole_tool()
    {
        var files = _scopes.ScopeFor("files", "write_file", Arguments("ignored"));
        var other = _scopes.ScopeFor("terminal", "other_tool", Arguments("git status"));

        Assert.NotNull(files);
        Assert.True(files.IsWholeTool);
        Assert.NotNull(other);
        Assert.True(other.IsWholeTool);
        Assert.Same(GrantScope.WholeTool, files);
    }

    private static Dictionary<string, JsonElement> Arguments(string command) =>
        new() { ["command"] = JsonSerializer.SerializeToElement(command) };
}
