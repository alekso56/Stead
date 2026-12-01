using Rmb.Host.Core;
using Rmb.Host.Servers;

namespace Rmb.Host.Tests;

/// <summary>DEV-008: rules and messages for servers the owner or the AI adds. Contract M3f-C1 §2.</summary>
public sealed class AddedServerRulesTests
{
    private const string Uvx = @"C:\Tools\uvx.exe";
    private const string Node = @"C:\Program Files\Node\node.exe";
    private const string Projects = @"D:\Projects";

    private static readonly ServerProbe Probe = new(
        path => path is Uvx or Node,
        path => path == Projects,
        name => name == "npx" ? @"C:\Tools\npx.cmd" : null);

    private static readonly string[] NoNames = [];

    private static ServerDraft Program(string name = "unity", string? program = Uvx, IReadOnlyList<string>? arguments = null,
        string? folder = null, IReadOnlyList<KeyValuePair<string, string>>? environment = null) =>
        new(name, ServerKind.Program, program, arguments ?? ["--from", "mcpforunityserver==10.3.0", "mcp-for-unity"], null, folder, environment);

    private static ServerDraft Address(string? address, string name = "unity-http") => new(name, ServerKind.Address, Address: address);

    private static IReadOnlyList<ServerProblem> Check(ServerDraft draft, params string[] namesInUse) =>
        AddedServerRules.Check(draft, namesInUse, Probe);

    private static void AssertOnly(IReadOnlyList<ServerProblem> problems, string field, string message)
    {
        var problem = Assert.Single(problems);
        Assert.Equal(field, problem.Field);
        Assert.Equal(message, problem.Message);
    }

    [Fact]
    public void T_ADD_01_a_complete_program_and_a_local_address_have_no_problems()
    {
        Assert.Empty(Check(Program()));
        Assert.Empty(Check(Program(program: "npx", arguments: ["-y", "@modelcontextprotocol/server-sqlite"])));
        Assert.Empty(Check(Program(folder: Projects, environment: [new("UNITY_PORT", "6400"), new("EMPTY", "")])));
        Assert.Empty(Check(Program(arguments: [])));
        Assert.Empty(Check(Address("http://localhost:8080/mcp")));
        Assert.Empty(Check(Address("http://127.0.0.1/mcp")));
        Assert.Empty(Check(Address("http://[::1]:9000/")));
    }

    [Fact]
    public void T_ADD_02_names_are_required_lowercase_not_built_in_and_not_in_use()
    {
        AssertOnly(Check(Program(name: "  ")), "name", "Enter a name.");
        AssertOnly(Check(Program(name: "Unity MCP")), "name", "Use up to 32 lowercase letters, digits, - and _, starting with a letter or digit.");
        AssertOnly(Check(Program(name: "-unity")), "name", "Use up to 32 lowercase letters, digits, - and _, starting with a letter or digit.");
        AssertOnly(Check(Program(name: new string('a', 33))), "name", "Use up to 32 lowercase letters, digits, - and _, starting with a letter or digit.");
        Assert.Empty(Check(Program(name: new string('a', 32))));
        foreach (var builtIn in new[] { "files", "terminal", "servers" })
        {
            AssertOnly(Check(Program(name: builtIn)), "name", "files, terminal and servers are built in. Choose another name.");
        }

        AssertOnly(Check(Program(name: "unity"), "github", "unity"), "name", "Another shared server is called unity. Choose another name.");
        Assert.Empty(Check(Program(name: "unity"), "Unity"));
    }

    [Fact]
    public void T_ADD_03_the_program_must_exist_as_a_full_path_or_be_found_on_path()
    {
        AssertOnly(Check(Program(program: "")), "program", "Choose the program to run.");
        AssertOnly(Check(Program(program: null)), "program", "Choose the program to run.");
        const string notFound = "The program wasn't found. Choose it with Browse or enter its full path.";
        AssertOnly(Check(Program(program: @"C:\Tools\missing.exe")), "program", notFound);
        AssertOnly(Check(Program(program: "uvx")), "program", notFound);
        AssertOnly(Check(Program(program: @"Tools\uvx.exe")), "program", notFound);
        Assert.Empty(Check(Program(program: "npx")));
        Assert.Empty(Check(Program(program: Node)));
        Assert.Empty(Check(Program(program: $"  \"{Node}\"  ")));
    }

    [Fact]
    public void T_ADD_04_an_address_must_be_plain_http_on_this_pc()
    {
        AssertOnly(Check(Address(null)), "address", "Enter the server's address.");
        AssertOnly(Check(Address(" ")), "address", "Enter the server's address.");
        const string notLocal = "Only servers on this PC can be shared. Use an address that starts with http://localhost, http://127.0.0.1 or http://[::1].";
        foreach (var address in new[]
        {
            "http://192.168.0.50:8080/mcp", "https://localhost/mcp", "http://user:secret@localhost/mcp", "localhost:8080/mcp",
            "http://example.org/mcp", "ftp://localhost/",
        })
        {
            AssertOnly(Check(Address(address)), "address", notLocal);
        }
    }

    [Fact]
    public void T_ADD_05_an_address_server_has_no_program_arguments_folder_or_variables()
    {
        const string message = "A server at an address has no program, arguments, folder or variables.";
        AssertOnly(Check(new ServerDraft("web", ServerKind.Address, Program: Uvx, Address: "http://localhost/mcp")), "program", message);
        AssertOnly(Check(new ServerDraft("web", ServerKind.Address, Arguments: ["x"], Address: "http://localhost/mcp")), "program", message);
        AssertOnly(Check(new ServerDraft("web", ServerKind.Address, Address: "http://localhost/mcp", WorkingDirectory: Projects)), "program", message);
        AssertOnly(Check(new ServerDraft("web", ServerKind.Address, Address: "http://localhost/mcp", Environment: [new("A", "1")])), "program", message);
        Assert.Empty(Check(new ServerDraft("web", ServerKind.Address, Arguments: [], Address: "http://localhost/mcp", WorkingDirectory: "", Environment: [])));
    }

    [Fact]
    public void T_ADD_06_the_start_in_folder_is_optional_but_must_exist()
    {
        Assert.Empty(Check(Program(folder: null)));
        Assert.Empty(Check(Program(folder: "")));
        Assert.Empty(Check(Program(folder: Projects)));
        AssertOnly(Check(Program(folder: @"D:\Nowhere")), "folder", "That folder doesn't exist.");
    }

    [Fact]
    public void T_ADD_07_variable_names_are_checked_and_listed_once()
    {
        const string badName = "Use letters, digits and _ for variable names, not starting with a digit.";
        AssertOnly(Check(Program(environment: [new("1X", "a")])), "variables", badName);
        AssertOnly(Check(Program(environment: [new("A-B", "a")])), "variables", badName);
        AssertOnly(Check(Program(environment: [new("", "a")])), "variables", badName);
        AssertOnly(Check(Program(environment: [new("Key", "a"), new("KEY", "b")])), "variables", "Key is listed twice.");
        AssertOnly(Check(Program(environment: Enumerable.Range(0, 33).Select(index => new KeyValuePair<string, string>($"V{index}", "x")).ToArray())),
            "variables", "Too many variables.");
        Assert.Empty(Check(Program(environment: Enumerable.Range(0, 32).Select(index => new KeyValuePair<string, string>($"V{index}", "x")).ToArray())));
    }

    [Fact]
    public void T_ADD_08_arguments_are_limited_and_free_of_nul()
    {
        const string message = "Too many or invalid arguments.";
        AssertOnly(Check(Program(arguments: ["ok", "bad\0value"])), "arguments", message);
        AssertOnly(Check(Program(arguments: Enumerable.Repeat("x", 101).ToArray())), "arguments", message);
        Assert.Empty(Check(Program(arguments: Enumerable.Repeat("x", 100).ToArray())));
    }

    [Fact]
    public void T_ADD_09_every_problem_is_reported_in_field_order()
    {
        var problems = Check(Program(name: "", program: @"C:\missing.exe", arguments: ["a\0"], folder: @"D:\Nowhere", environment: [new("1", "x")]));

        Assert.Equal(["name", "program", "arguments", "folder", "variables"], problems.Select(problem => problem.Field));
    }

    [Fact]
    public void T_ADD_10_drafts_become_configured_servers_and_back()
    {
        var program = AddedServerRules.ToConfiguredServer(Program(program: $" \"{Node}\" ", arguments: ["server.js"], folder: Projects,
            environment: [new("B", "2"), new("A", "1")]));
        Assert.Equal("unity", program.Name);
        Assert.Equal("stdio", program.Type);
        Assert.Equal(Node, program.Command);
        Assert.Equal(["server.js"], program.Args!);
        Assert.Equal(Projects, program.WorkingDirectory);
        Assert.Equal(new Dictionary<string, string> { ["A"] = "1", ["B"] = "2" }, program.Env);
        Assert.Null(program.Url);

        var bare = AddedServerRules.ToConfiguredServer(Program(program: "npx", arguments: [], folder: "", environment: []));
        Assert.Null(bare.Args);
        Assert.Null(bare.Env);
        Assert.Null(bare.WorkingDirectory);

        var address = AddedServerRules.ToConfiguredServer(Address("http://localhost:8080/mcp"));
        Assert.Equal(new ConfiguredServer("unity-http", "http", Url: "http://localhost:8080/mcp"), address);

        var back = AddedServerRules.ToDraft(program);
        Assert.Equal("unity", back.Name);
        Assert.Equal(ServerKind.Program, back.Kind);
        Assert.Equal(Node, back.Program);
        Assert.Equal(["server.js"], back.Arguments!);
        Assert.Equal(Projects, back.WorkingDirectory);
        Assert.Equal(["A=1", "B=2"], back.Environment!.Select(pair => $"{pair.Key}={pair.Value}").Order(StringComparer.Ordinal));
        Assert.Equal(new ServerDraft("unity-http", ServerKind.Address, Address: "http://localhost:8080/mcp"),
            AddedServerRules.ToDraft(address) with { Arguments = null, Environment = null });
    }

    [Fact]
    public void T_ADD_11_a_draft_with_problems_is_not_converted()
    {
        Assert.Throws<ArgumentException>(() => AddedServerRules.ToConfiguredServer(Program(name: "Bad Name")));
        Assert.Throws<ArgumentException>(() => AddedServerRules.ToConfiguredServer(Address("http://192.168.0.50/mcp")));
    }

    [Theory]
    [InlineData("", new string[0])]
    [InlineData("   ", new string[0])]
    [InlineData("a b", new[] { "a", "b" })]
    [InlineData("  a    b  ", new[] { "a", "b" })]
    [InlineData("\"a b\" c", new[] { "a b", "c" })]
    [InlineData("--from mcpforunityserver==10.3.0 mcp-for-unity --transport stdio", new[] { "--from", "mcpforunityserver==10.3.0", "mcp-for-unity", "--transport", "stdio" })]
    [InlineData(@"--db-path ""D:\Projects\Rover 3D\notes.db""", new[] { "--db-path", @"D:\Projects\Rover 3D\notes.db" })]
    [InlineData(@"C:\path\to\x", new[] { @"C:\path\to\x" })]
    [InlineData(@"a\""b", new[] { "a\"b" })]
    [InlineData(@"""a\\"" b", new[] { @"a\", "b" })]
    [InlineData(@"""""", new[] { "" })]
    [InlineData("x\"y z\"w", new[] { "xy zw" })]
    public void T_ADD_12_arguments_are_split_with_windows_rules(string line, string[] expected) =>
        Assert.Equal(expected, CommandLine.Split(line));

    [Fact]
    public void T_ADD_12b_an_unclosed_quote_is_an_error() =>
        Assert.Throws<FormatException>(() => CommandLine.Split("--path \"C:\\Program Files"));

    [Fact]
    public void T_ADD_13_joined_arguments_split_back_to_the_same_values()
    {
        string[][] cases =
        [
            ["plain", "with space", "quote\"inside", @"trail\", @"trail space\", "", @"C:\Program Files\x", @"a\\b", "tab\there"],
            [],
            ["--from", "mcpforunityserver==10.3.0"],
        ];
        foreach (var arguments in cases)
        {
            Assert.Equal(arguments, CommandLine.Split(CommandLine.Join(arguments)));
        }

        Assert.Equal("a \"b c\"", CommandLine.Join(["a", "b c"]));
        Assert.Equal("--from mcpforunityserver==10.3.0", CommandLine.Join(["--from", "mcpforunityserver==10.3.0"]));
    }

    [Fact]
    public void T_ADD_14_a_pasted_command_line_is_split_into_program_and_arguments()
    {
        Func<string, bool> exists = path => path is Uvx or Node;

        Assert.Equal((Node, (string?)null), CommandLine.SplitPastedProgram(Node, exists));
        Assert.Equal((Node, (string?)null), CommandLine.SplitPastedProgram($"  \"{Node}\" ", exists));
        Assert.Equal((Uvx, "--from mcpforunityserver==10.3.0 mcp-for-unity --transport stdio"),
            CommandLine.SplitPastedProgram($"{Uvx} --from mcpforunityserver==10.3.0 mcp-for-unity --transport stdio", exists));
        Assert.Equal((Node, "server.js \"my folder\""), CommandLine.SplitPastedProgram($"\"{Node}\" server.js \"my folder\"", exists));
        Assert.Equal(("npx", (string?)null), CommandLine.SplitPastedProgram("npx", exists));
        Assert.Equal(("npx", "-y server"), CommandLine.SplitPastedProgram("npx -y server", exists));
        Assert.Equal(("\"C:\\Tools\\un closed", (string?)null), CommandLine.SplitPastedProgram("\"C:\\Tools\\un closed", exists));
    }
}
