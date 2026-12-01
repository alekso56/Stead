using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;

namespace Rmb.Host.Tests;

/// <summary>DEV-008 and DEV-010: the Add a server window and the Home rows. Contract M3f-C1 §5.</summary>
public sealed class AddedServerViewModelTests
{
    private const string Uvx = @"C:\Tools\uvx.exe";
    private const string Projects = @"D:\Projects";

    private static readonly ServerProbe Probe = new(path => path == Uvx, path => path == Projects, _ => null);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void T_ADD_20_adding_a_program_pasted_as_one_line_sends_the_split_draft_and_closes()
    {
        var engine = new ServersEngine(Snapshot());
        var model = new AddServerViewModel(engine, null, Probe);
        var closed = 0;
        model.Closed += () => closed++;

        Assert.False(model.IsEdit);
        Assert.Equal("Add a server", model.Title);
        Assert.Equal("Add and share", model.SubmitLabel);
        Assert.Equal(ServerKind.Program, model.Kind);
        Assert.Equal(HomeViewModel.AddedServerWarning, model.Warning);
        Assert.False(model.CanSubmit);
        Assert.Null(model.ProblemFor("name"));
        Assert.Null(model.ProblemFor("program"));

        model.Name = "unity";
        model.Program = $"{Uvx} --from mcpforunityserver==10.3.0 mcp-for-unity --transport stdio";
        Assert.Equal(Uvx, model.Program);
        Assert.Equal("--from mcpforunityserver==10.3.0 mcp-for-unity --transport stdio", model.Arguments);
        model.AddVariable.Execute(null);
        model.Variables[0].Name = "UNITY_PORT";
        model.Variables[0].Value = "6400";
        model.AddVariable.Execute(null);
        model.Variables[1].Remove.Execute(null);
        Assert.Single(model.Variables);
        Assert.True(model.CanSubmit);

        model.Submit.Execute(null);

        var draft = Assert.Single(engine.Added);
        Assert.Equal("unity", draft.Name);
        Assert.Equal(ServerKind.Program, draft.Kind);
        Assert.Equal(Uvx, draft.Program);
        Assert.Equal(["--from", "mcpforunityserver==10.3.0", "mcp-for-unity", "--transport", "stdio"], draft.Arguments!);
        Assert.Equal(["UNITY_PORT=6400"], draft.Environment!.Select(pair => $"{pair.Key}={pair.Value}"));
        Assert.Null(draft.Address);
        Assert.Equal(1, closed);
    }

    [Fact]
    public void T_ADD_20b_an_address_server_sends_only_its_address()
    {
        var engine = new ServersEngine(Snapshot());
        var model = new AddServerViewModel(engine, null, Probe)
        {
            Name = "web",
            Program = Uvx,
            Arguments = "x y",
        };
        model.Kind = ServerKind.Address;
        model.Address = "http://localhost:8080/mcp";

        model.Submit.Execute(null);

        var draft = Assert.Single(engine.Added);
        Assert.Equal(("web", ServerKind.Address, "http://localhost:8080/mcp"), (draft.Name, draft.Kind, draft.Address));
        Assert.True(draft is { Program: null, Arguments: null or [], WorkingDirectory: null or "", Environment: null or [] },
            "an address draft carries no program, arguments, folder or variables");
    }

    [Fact]
    public void T_ADD_21_problems_show_after_a_field_is_edited_or_submit_is_tried()
    {
        var engine = new ServersEngine(Snapshot());
        var model = new AddServerViewModel(engine, null, Probe);

        model.Name = "Unity MCP";
        Assert.Equal("Use up to 32 lowercase letters, digits, - and _, starting with a letter or digit.", model.ProblemFor("name"));
        Assert.Null(model.ProblemFor("program"));
        Assert.False(model.CanSubmit);

        model.Submit.Execute(null);
        Assert.Empty(engine.Added);
        Assert.Equal("Choose the program to run.", model.ProblemFor("program"));

        model.Name = "unity";
        model.Program = Uvx;
        model.Arguments = "--path \"C:\\Program Files";
        Assert.Equal("A quote isn't closed.", model.ProblemFor("arguments"));
        Assert.False(model.CanSubmit);

        model.Arguments = "--path \"C:\\Program Files\"";
        model.WorkingDirectory = @"D:\Nowhere";
        Assert.Equal("That folder doesn't exist.", model.ProblemFor("folder"));
        model.WorkingDirectory = Projects;
        Assert.Null(model.ProblemFor("folder"));
        Assert.True(model.CanSubmit);
    }

    [Fact]
    public void T_ADD_22_problems_from_the_engine_are_shown_and_the_window_stays_open()
    {
        var engine = new ServersEngine(Snapshot())
        {
            Answer = new ServerChangeResult(false, [new ServerProblem("name", "Another shared server is called unity. Choose another name.")]),
        };
        var model = new AddServerViewModel(engine, null, Probe) { Name = "unity", Program = Uvx };
        var closed = false;
        model.Closed += () => closed = true;

        model.Submit.Execute(null);

        Assert.Single(engine.Added);
        Assert.Equal("Another shared server is called unity. Choose another name.", model.ProblemFor("name"));
        Assert.False(closed);
    }

    [Fact]
    public void T_ADD_23_editing_loads_the_server_and_saves_the_changes_under_its_old_name()
    {
        var engine = new ServersEngine(Snapshot())
        {
            Drafts =
            {
                ["unity"] = new ServerDraft("unity", ServerKind.Program, Uvx, ["--from", "my server"], WorkingDirectory: Projects,
                    Environment: [new("FAL_KEY", "secret-value")]),
            },
        };
        var model = new AddServerViewModel(engine, "unity", Probe);

        Assert.True(model.IsEdit);
        Assert.Equal("unity", model.Title);
        Assert.Equal("Save changes", model.SubmitLabel);
        Assert.Equal("unity", model.Name);
        Assert.Equal(Uvx, model.Program);
        Assert.Equal("--from \"my server\"", model.Arguments);
        Assert.Equal(Projects, model.WorkingDirectory);
        Assert.True(model.ShowMoreOptions);
        var variable = Assert.Single(model.Variables);
        Assert.Equal(("FAL_KEY", "secret-value"), (variable.Name, variable.Value));
        Assert.True(model.CanSubmit);

        model.Name = "unity2";
        model.Submit.Execute(null);

        var (name, draft) = Assert.Single(engine.ChangedServers);
        Assert.Equal("unity", name);
        Assert.Equal("unity2", draft.Name);
        Assert.Equal(["--from", "my server"], draft.Arguments!);
        Assert.Empty(engine.Added);
    }

    [Fact]
    public void T_ADD_24_remove_asks_once_in_the_window_then_removes()
    {
        var engine = new ServersEngine(Snapshot())
        {
            Drafts = { ["unity"] = new ServerDraft("unity", ServerKind.Program, Uvx) },
        };
        var model = new AddServerViewModel(engine, "unity", Probe);
        var closed = 0;
        model.Closed += () => closed++;
        Assert.False(model.ShowMoreOptions);
        Assert.False(model.IsConfirmingRemove);

        model.AskRemove.Execute(null);
        Assert.True(model.IsConfirmingRemove);
        Assert.Equal("Remove unity?", model.RemoveQuestion);
        Assert.Equal("People connected to this PC lose its tools now. Its saved settings, including environment variables, are deleted.",
            model.RemoveDetails);
        model.CancelRemove.Execute(null);
        Assert.False(model.IsConfirmingRemove);
        Assert.Empty(engine.Removed);

        model.AskRemove.Execute(null);
        model.ConfirmRemove.Execute(null);
        Assert.Equal(["unity"], engine.Removed);
        Assert.Equal(1, closed);

        Assert.False(new AddServerViewModel(engine, null, Probe).AskRemove.CanExecute(null));
    }

    [Fact]
    public void T_ADD_25_home_lists_added_servers_with_who_added_them_and_an_edit_button()
    {
        var engine = new ServersEngine(Snapshot(shared:
        [
            new SharedItem("files", "files", "Documents · read only", null),
            new SharedItem("terminal", "terminal", "On", null),
            new SharedItem("unity", "added", "Shared", null) { Origin = "owner" },
            new SharedItem("sqlite", "added", "Shared", "the program stopped at start (exit code 1)") { Origin = "ai", AddedBy = "Anna's laptop" },
        ]));
        var home = new HomeViewModel(engine);
        var requested = new List<string?>();
        home.EditServerRequested += requested.Add;

        var unity = home.Rows.Single(row => row.Name == "unity");
        var sqlite = home.Rows.Single(row => row.Name == "sqlite");
        Assert.Equal("Added by you · Shared", unity.StateText);
        Assert.Equal("Added by AI · Anna's laptop · Not available: the program stopped at start (exit code 1)", sqlite.StateText);
        Assert.Null(home.Rows.Single(row => row.Name == "files").Edit);
        Assert.Null(home.Rows.Single(row => row.Name == "terminal").Edit);

        unity.Edit!.Execute(null);
        sqlite.Edit!.Execute(null);
        home.AddServer.Execute(null);

        Assert.Equal(["unity", "sqlite", null], requested);
    }

    [Fact]
    public async Task T_ADD_26_the_ai_tick_box_needs_terminal_asks_first_and_requests_the_setting()
    {
        var engine = new ServersEngine(Snapshot(terminalOn: false));
        var home = new HomeViewModel(engine);
        var requests = new List<bool>();
        var warnings = new List<string>();
        var confirm = true;
        home.ConfirmShare += warning =>
        {
            warnings.Add(warning);
            return Task.FromResult(confirm);
        };
        home.SetAiCanAddServersRequested += on =>
        {
            requests.Add(on);
            return Task.CompletedTask;
        };

        Assert.False(home.AiCanAddServers);
        Assert.False(home.CanToggleAiCanAddServers);
        Assert.Equal("Share Terminal first.", home.AiCanAddServersHint);

        engine.Publish(Snapshot(terminalOn: true));
        Assert.True(home.CanToggleAiCanAddServers);
        Assert.Equal("It asks you before it adds, changes or removes one.", home.AiCanAddServersHint);

        confirm = false;
        home.ToggleAiCanAddServers.Execute(null);
        await WaitUntilAsync(() => warnings.Count == 1);
        Assert.Empty(requests);

        confirm = true;
        home.ToggleAiCanAddServers.Execute(null);
        await WaitUntilAsync(() => requests.Count == 1);
        Assert.Equal([HomeViewModel.AiServersWarning, HomeViewModel.AiServersWarning], warnings);
        Assert.Equal([true], requests);

        engine.Publish(Snapshot(terminalOn: true) with { AiCanAddServers = true });
        Assert.True(home.AiCanAddServers);
        home.ToggleAiCanAddServers.Execute(null);
        await WaitUntilAsync(() => requests.Count == 2);
        Assert.Equal([true, false], requests);
        Assert.Equal(2, warnings.Count);

        Assert.False(new HomeViewModel(new ServersEngine(Snapshot(terminalOn: true))).CanToggleAiCanAddServers);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            await Task.Delay(10, Ct);
        }
    }

    private static HostSnapshot Snapshot(bool terminalOn = true, IReadOnlyList<SharedItem>? shared = null) => new(
        true, false, [], null,
        shared ??
        [
            new SharedItem("files", "files", "Documents · read only", null),
            new SharedItem("terminal", "terminal", terminalOn ? "On" : "Off · when on, asks you before every command", null),
        ],
        [], 0, false, []);

    private sealed class ServersEngine(HostSnapshot initial) : IHostEngine
    {
        public HostSnapshot Current { get; private set; } = initial;

        public event Action<HostSnapshot>? Changed;

        public List<ServerDraft> Added { get; } = [];

        public List<(string Name, ServerDraft Draft)> ChangedServers { get; } = [];

        public List<string> Removed { get; } = [];

        public Dictionary<string, ServerDraft> Drafts { get; } = new(StringComparer.Ordinal);

        public ServerChangeResult Answer { get; init; } = new(true, []);

        public void Publish(HostSnapshot snapshot)
        {
            Current = snapshot;
            Changed?.Invoke(snapshot);
        }

        public ServerChangeResult AddServer(ServerDraft draft)
        {
            Added.Add(draft);
            return Answer;
        }

        public ServerChangeResult ChangeServer(string name, ServerDraft draft)
        {
            ChangedServers.Add((name, draft));
            return Answer;
        }

        public ServerChangeResult RemoveServer(string name)
        {
            Removed.Add(name);
            return Answer;
        }

        public ServerDraft? GetServerDraft(string name) => Drafts.GetValueOrDefault(name);

        public Task<PairingCode> CreatePairingCodeAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new PairingCode("48210937", DateTimeOffset.UtcNow.AddMinutes(10)));

        public Task PauseAsync() => Task.CompletedTask;

        public void Resume()
        {
        }

        public Task RemoveDeviceAsync(string deviceId) => Task.CompletedTask;

        public Rmb.Host.Discovery.DiscoveryResult Scan() => new([], []);

        public void Share(string id)
        {
        }

        public void Unshare(string id)
        {
        }

        public int ExportActivity(string path) => 0;

        public IReadOnlyList<ActivityEntry> ReadActivity() => [];

        public void RemoveRule(string id)
        {
        }
    }
}
