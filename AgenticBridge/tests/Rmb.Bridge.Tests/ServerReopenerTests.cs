using System.Threading.Channels;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol.Client;
using ModelContextProtocol.Server;
using Rmb.Bridge.App;
using Rmb.Bridge.Naming;
using Rmb.Bridge.Routing;
using Rmb.TestSupport;

namespace Rmb.Bridge.Tests;

/// <summary>R22, S19: when the Bridge tries a stopped shared server again (DEV-020). Contract M3m-C1 §1, §2.</summary>
public sealed class ServerReopenerTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(250);

    private readonly TestClock _clock = new(Start);
    private readonly Opens _opens;
    private readonly ServerReopener _reopener;

    public ServerReopenerTests()
    {
        _opens = new Opens(_clock);
        _reopener = new ServerReopener(_clock, _opens.OpenAsync);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        _opens.ReleaseAll();
        await _reopener.DisposeAsync();
    }

    [Fact]
    public async Task T_REOPEN_01_the_first_try_comes_10_seconds_after_the_drop()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), ServerReopener.FirstDelay);
        Assert.Equal(TimeSpan.FromMinutes(5), ServerReopener.MaximumDelay);
        Assert.Equal(TimeSpan.FromSeconds(30), ServerReopener.ListingInterval);

        _reopener.Dropped("unity");

        await _clock.WaitForDueAsync(At(10));
        _clock.AdvanceTo(At(9));
        await _opens.AssertNoneAsync();
        _clock.AdvanceTo(At(10));
        var call = await _opens.NextAsync();
        Assert.Equal("unity", call.Server);
        Assert.Equal(At(10), call.At);
    }

    [Fact]
    public async Task T_REOPEN_02_the_pause_doubles_up_to_5_minutes()
    {
        _reopener.Dropped("unity");

        // Pauses 10, 20, 40, 80, 160, 300, 300, 300 seconds.
        foreach (var at in new[] { 10, 30, 70, 150, 310, 610, 910, 1210 })
        {
            await _clock.WaitForDueAsync(At(at));
            _clock.AdvanceTo(At(at - 1));
            await _opens.AssertNoneAsync();
            _clock.AdvanceTo(At(at));
            var call = await _opens.NextAsync();
            Assert.Equal(At(at), call.At);
            call.Result.SetResult(false);
        }

        await _clock.WaitForDueAsync(At(1510));
    }

    [Fact]
    public async Task T_REOPEN_03_a_pause_counts_from_the_end_of_a_slow_try()
    {
        _reopener.Dropped("unity");
        await _clock.WaitForDueAsync(At(10));
        _clock.AdvanceTo(At(10));
        var slow = await _opens.NextAsync();

        // The next timed try would be due at 30 if counted from the start; a try is still running then.
        _clock.AdvanceTo(At(35));
        await _opens.AssertNoneAsync();
        slow.Result.SetResult(false);

        await _clock.WaitForDueAsync(At(55));
        _clock.AdvanceTo(At(54));
        await _opens.AssertNoneAsync();
        _clock.AdvanceTo(At(55));
        Assert.Equal(At(55), (await _opens.NextAsync()).At);
    }

    [Fact]
    public async Task T_REOPEN_04_success_stops_the_tries_and_the_next_drop_starts_at_10_seconds()
    {
        _reopener.Dropped("unity");
        foreach (var at in new[] { 10, 30 })
        {
            await _clock.WaitForDueAsync(At(at));
            _clock.AdvanceTo(At(at));
            (await _opens.NextAsync()).Result.SetResult(false);
        }

        await _clock.WaitForDueAsync(At(70));
        _clock.AdvanceTo(At(70));
        (await _opens.NextAsync()).Result.SetResult(true);

        _clock.AdvanceTo(At(70 + 3600));
        _reopener.ToolsListed();
        await _opens.AssertNoneAsync();

        _reopener.Dropped("unity");
        await _clock.WaitForDueAsync(At(3680));
        _clock.AdvanceTo(At(3680));
        var again = await _opens.NextAsync();
        Assert.Equal(At(3680), again.At);
        again.Result.SetResult(false);
        await _clock.WaitForDueAsync(At(3700));
    }

    [Fact]
    public async Task T_REOPEN_05_a_tool_listing_tries_only_30_seconds_after_the_last_start_and_keeps_the_pause()
    {
        _reopener.Dropped("unity");
        _clock.AdvanceTo(At(5));
        _reopener.ToolsListed();
        await _opens.AssertNoneAsync();

        await _clock.WaitForDueAsync(At(10));
        _clock.AdvanceTo(At(10));
        (await _opens.NextAsync()).Result.SetResult(false);

        await _clock.WaitForDueAsync(At(30));
        _clock.AdvanceTo(At(25));
        _reopener.ToolsListed();
        await _opens.AssertNoneAsync();

        _clock.AdvanceTo(At(30));
        (await _opens.NextAsync()).Result.SetResult(false);
        await _clock.WaitForDueAsync(At(70));

        _clock.AdvanceTo(At(59));
        _reopener.ToolsListed();
        await _opens.AssertNoneAsync();

        // 30 s after the last start: a try at once, which doesn't change the 40-s pause.
        _clock.AdvanceTo(At(60));
        _reopener.ToolsListed();
        var listed = await _opens.NextAsync();
        Assert.Equal(At(60), listed.At);
        _reopener.ToolsListed();
        await _opens.AssertNoneAsync();
        listed.Result.SetResult(false);

        await _clock.WaitForDueAsync(At(100));
        _clock.AdvanceTo(At(99));
        await _opens.AssertNoneAsync();
        _clock.AdvanceTo(At(100));
        var timed = await _opens.NextAsync();
        Assert.Equal(At(100), timed.At);
        timed.Result.SetResult(false);
        await _clock.WaitForDueAsync(At(180));
    }

    [Fact]
    public async Task T_REOPEN_05_a_tool_listing_during_a_try_starts_nothing_and_one_after_it_moves_the_timed_try()
    {
        _reopener.Dropped("unity");
        await _clock.WaitForDueAsync(At(10));
        _clock.AdvanceTo(At(10));
        var running = await _opens.NextAsync();

        // A listing while the try runs starts nothing.
        _clock.AdvanceTo(At(45));
        _reopener.ToolsListed();
        await _opens.AssertNoneAsync();
        running.Result.SetResult(false);
        await _clock.WaitForDueAsync(At(65));

        // 40 s after the last start: a listing tries at once; the next timed try moves to its end + 20 s.
        _clock.AdvanceTo(At(50));
        _reopener.ToolsListed();
        var listed = await _opens.NextAsync();
        Assert.Equal(At(50), listed.At);
        listed.Result.SetResult(false);

        await _clock.WaitForDueAsync(At(70));
        _clock.AdvanceTo(At(69));
        await _opens.AssertNoneAsync();
        _clock.AdvanceTo(At(70));
        Assert.Equal(At(70), (await _opens.NextAsync()).At);
    }

    [Fact]
    public async Task T_REOPEN_06_one_try_at_a_time_per_server_and_servers_are_independent()
    {
        _reopener.Dropped("unity");
        _reopener.Dropped("blender");
        await _clock.WaitForDueAsync(At(10));
        _clock.AdvanceTo(At(10));
        var first = new[] { await _opens.NextAsync(), await _opens.NextAsync() };
        Assert.Equal(["blender", "unity"], first.Select(call => call.Server).Order());
        var unity = first.Single(call => call.Server == "unity");
        first.Single(call => call.Server == "blender").Result.SetResult(false);

        await _clock.WaitForDueAsync(At(30));
        _clock.AdvanceTo(At(30));
        var blender = await _opens.NextAsync();
        Assert.Equal("blender", blender.Server);
        Assert.Equal(At(30), blender.At);
        blender.Result.SetResult(false);
        await _clock.WaitForDueAsync(At(70));

        _clock.AdvanceTo(At(41));
        _reopener.ToolsListed();
        await _opens.AssertNoneAsync();

        unity.Result.SetResult(false);
        await _clock.WaitForDueAsync(At(61));
        _clock.AdvanceTo(At(61));
        var next = await _opens.NextAsync();
        Assert.Equal("unity", next.Server);
        Assert.Equal(At(61), next.At);
        await _opens.AssertNoneAsync();
    }

    [Fact]
    public async Task T_REOPEN_07_dispose_cancels_and_waits_for_a_running_try_and_nothing_is_tried_after()
    {
        _reopener.Dropped("unity");
        await _clock.WaitForDueAsync(At(10));
        _clock.AdvanceTo(At(10));
        var running = await _opens.NextAsync();
        Assert.False(running.Token.IsCancellationRequested);
        _reopener.Dropped("blender");

        var disposing = _reopener.DisposeAsync().AsTask();
        await WaitUntilAsync(() => running.Token.IsCancellationRequested, "the running try's token to be cancelled");
        await Task.Delay(Quiet, Ct);
        Assert.False(disposing.IsCompleted, "DisposeAsync returned while a try was still running");

        running.Result.SetCanceled(running.Token);
        await disposing.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        _reopener.Dropped("unity");
        _reopener.ToolsListed();
        _clock.AdvanceTo(At(10 + 3600));
        _reopener.ToolsListed();
        await _opens.AssertNoneAsync();
        await _reopener.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
    }

    [Fact]
    public async Task T_REOPEN_08_an_exception_from_open_counts_as_a_failure()
    {
        _reopener.Dropped("unity");
        await _clock.WaitForDueAsync(At(10));
        _clock.AdvanceTo(At(10));
        (await _opens.NextAsync()).Result.SetException(new IOException("The server isn't running."));

        await _clock.WaitForDueAsync(At(30));
        _opens.ThrowOnNextCall(new InvalidOperationException("Thrown before a task was returned."));
        _clock.AdvanceTo(At(30));
        Assert.Equal(At(30), (await _opens.NextAsync()).At);

        await _clock.WaitForDueAsync(At(70));
        _clock.AdvanceTo(At(70));
        Assert.Equal(At(70), (await _opens.NextAsync()).At);
    }

    [Fact]
    public async Task T_REOPEN_09_dropped_while_waiting_is_ignored_and_dropped_during_a_try_that_succeeds_waits_again()
    {
        _reopener.Dropped("unity");
        _clock.AdvanceTo(At(5));
        _reopener.Dropped("unity");

        await _clock.WaitForDueAsync(At(10));
        _clock.AdvanceTo(At(10));
        var call = await _opens.NextAsync();
        Assert.Equal(At(10), call.At);

        // The connection the try made ends before the try reports back.
        _clock.AdvanceTo(At(12));
        _reopener.Dropped("unity");
        call.Result.SetResult(true);

        await _clock.WaitForDueAsync(At(22));
        _clock.AdvanceTo(At(21));
        await _opens.AssertNoneAsync();
        _clock.AdvanceTo(At(22));
        Assert.Equal(At(22), (await _opens.NextAsync()).At);
    }

    [Fact]
    public async Task T_REOPEN_10_tools_listed_is_invoked_once_per_tool_listing_of_an_ai_app_only()
    {
        var directory = Directory.CreateTempSubdirectory("rmb-reopen-").FullName;
        await using var backend = await InMemoryMcp.StartAsync(
            InMemoryMcp.ServerWithTools(McpServerTool.Create((string text) => $"echo: {text}", new() { Name = "echo" })), Ct);
        var bridge = new BridgeServer(new ToolNameRegistry(new JsonFileAliasStore(Path.Combine(directory, "aliases.json"))));
        var listed = 0;
        bridge.ToolsListed = () => Interlocked.Increment(ref listed);
        bridge.AddRemoteServer("annapc", "unity", backend.Client, Ct);
        var front = await InMemoryMcp.StartAsync(bridge.CreateServerOptions(), Ct);
        try
        {
            var tools = await front.Client.ListToolsAsync(cancellationToken: Ct);
            Assert.Contains("annapc_unity_echo", tools.Select(tool => tool.Name));
            Assert.Equal(1, Volatile.Read(ref listed));

            await front.Client.CallToolAsync("annapc_unity_echo", new Dictionary<string, object?> { ["text"] = "hi" }, cancellationToken: Ct);
            await front.Client.ListResourcesAsync(cancellationToken: Ct);
            await front.Client.ListResourceTemplatesAsync(cancellationToken: Ct);
            await front.Client.ListPromptsAsync(cancellationToken: Ct);
            Assert.Equal(1, Volatile.Read(ref listed));

            await front.Client.ListToolsAsync(cancellationToken: Ct);
            Assert.Equal(2, Volatile.Read(ref listed));

            bridge.ToolsListed = null;
            Assert.Contains("annapc_unity_echo", (await front.Client.ListToolsAsync(cancellationToken: Ct)).Select(tool => tool.Name));
            Assert.Equal(2, Volatile.Read(ref listed));
        }
        finally
        {
            await front.DisposeAsync();
            await bridge.DisposeAsync();
            Directory.Delete(directory, recursive: true);
        }
    }

    private static DateTimeOffset At(int seconds) => Start + TimeSpan.FromSeconds(seconds);

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {what}.");
            await Task.Delay(10, Ct);
        }
    }

    private sealed record Call(string Server, DateTimeOffset At, TaskCompletionSource<bool> Result, CancellationToken Token);

    /// <summary>Records each call of the reopener's open delegate; the test decides each result.</summary>
    private sealed class Opens(TimeProvider clock)
    {
        private readonly Channel<Call> _calls = Channel.CreateUnbounded<Call>();
        private readonly List<Call> _all = [];
        private Exception? _throwNext;

        public Task<bool> OpenAsync(string server, CancellationToken token)
        {
            var call = new Call(server, clock.GetUtcNow(), new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously), token);
            Exception? toThrow;
            lock (_all)
            {
                _all.Add(call);
                toThrow = _throwNext;
                _throwNext = null;
            }

            _calls.Writer.TryWrite(call);
            if (toThrow is not null)
            {
                call.Result.TrySetException(toThrow);
                throw toThrow;
            }

            return call.Result.Task;
        }

        public void ThrowOnNextCall(Exception exception)
        {
            lock (_all)
            {
                _throwNext = exception;
            }
        }

        public async Task<Call> NextAsync()
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                return await _calls.Reader.ReadAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
            {
                throw new Xunit.Sdk.XunitException($"The reopener didn't try to open a server within 5 s (clock at {clock.GetUtcNow() - Start}).");
            }
        }

        public async Task AssertNoneAsync()
        {
            await Task.Delay(Quiet, Ct);
            Assert.False(_calls.Reader.TryRead(out var call),
                call is null ? null : $"Unexpected try for '{call.Server}' at {call.At - Start}.");
        }

        public void ReleaseAll()
        {
            lock (_all)
            {
                foreach (var call in _all)
                {
                    call.Result.TrySetResult(false);
                }
            }
        }
    }

    /// <summary>A fake clock that also tells which timers are armed and when they are due.</summary>
    private sealed class TestClock(DateTimeOffset start) : TimeProvider
    {
        private readonly FakeTimeProvider _fake = new(start);
        private readonly Dictionary<TrackedTimer, DateTimeOffset> _armed = [];

        public override DateTimeOffset GetUtcNow() => _fake.GetUtcNow();

        public override long GetTimestamp() => _fake.GetTimestamp();

        public override long TimestampFrequency => _fake.TimestampFrequency;

        public override TimeZoneInfo LocalTimeZone => _fake.LocalTimeZone;

        public void AdvanceTo(DateTimeOffset at)
        {
            var step = at - _fake.GetUtcNow();
            Assert.True(step >= TimeSpan.Zero, $"The test clock can't go back to {at - Start}.");
            _fake.Advance(step);
        }

        /// <summary>Waits until a timer is armed to fire at exactly <paramref name="at"/>.</summary>
        public async Task WaitForDueAsync(DateTimeOffset at)
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (true)
            {
                lock (_armed)
                {
                    if (_armed.ContainsValue(at))
                    {
                        return;
                    }

                    if (DateTime.UtcNow >= deadline)
                    {
                        var due = string.Join(", ", _armed.Values.Order().Select(value => (value - Start).ToString()));
                        throw new Xunit.Sdk.XunitException(
                            $"No timer due at {at - Start} (clock at {_fake.GetUtcNow() - Start}; timers due at: {(due.Length == 0 ? "none" : due)}).");
                    }
                }

                await Task.Delay(10, Ct);
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new TrackedTimer(this);
            timer.Arm(dueTime, period);
            timer.Inner = _fake.CreateTimer(value =>
            {
                timer.Fired();
                callback(value);
            }, state, dueTime, period);
            return timer;
        }

        private sealed class TrackedTimer(TestClock clock) : ITimer
        {
            private TimeSpan _period = Timeout.InfiniteTimeSpan;

            public ITimer? Inner { get; set; }

            public void Arm(TimeSpan dueTime, TimeSpan period)
            {
                _period = period;
                lock (clock._armed)
                {
                    if (dueTime == Timeout.InfiniteTimeSpan)
                    {
                        clock._armed.Remove(this);
                    }
                    else
                    {
                        clock._armed[this] = clock._fake.GetUtcNow() + dueTime;
                    }
                }
            }

            public void Fired()
            {
                lock (clock._armed)
                {
                    if (_period == Timeout.InfiniteTimeSpan || _period == TimeSpan.Zero)
                    {
                        clock._armed.Remove(this);
                    }
                    else
                    {
                        clock._armed[this] = clock._fake.GetUtcNow() + _period;
                    }
                }
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Arm(dueTime, period);
                return Inner!.Change(dueTime, period);
            }

            public void Dispose()
            {
                Disarm();
                Inner?.Dispose();
            }

            public ValueTask DisposeAsync()
            {
                Disarm();
                return Inner?.DisposeAsync() ?? ValueTask.CompletedTask;
            }

            private void Disarm()
            {
                lock (clock._armed)
                {
                    clock._armed.Remove(this);
                }
            }
        }
    }
}
