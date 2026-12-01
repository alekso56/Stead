using System.Collections.Concurrent;
using System.ComponentModel;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.RelayClient;

namespace Rmb.Host.Tests;

/// <summary>DEV-013: Activity is read off the UI thread. Contract M3h-C1 §1.</summary>
public sealed class ActivityLoadingTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    [Fact]
    public Task T_ACT_20_refresh_reads_on_another_thread_and_updates_rows_on_the_callers_context() => UiThread.RunAsync(async ui =>
    {
        var engine = new Engine();
        var read = engine.Next([Entry("Get-Date")]);
        var activity = new ActivityViewModel(engine);
        var rowsChangedOn = new List<int>();
        var loading = new List<bool>();
        ((INotifyPropertyChanged)activity).PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ActivityViewModel.Rows))
            {
                rowsChangedOn.Add(Environment.CurrentManagedThreadId);
            }
            else if (args.PropertyName == nameof(ActivityViewModel.IsLoading))
            {
                loading.Add(activity.IsLoading);
            }
        };

        var refresh = activity.RefreshAsync();

        // The UI thread is free while the entries are read.
        Assert.False(refresh.IsCompleted);
        Assert.True(activity.IsLoading);
        Assert.True(read.Started.Wait(Wait), "ReadActivity was never called");
        Assert.NotEqual(ui, read.Thread);

        read.Release.Set();
        await refresh;

        Assert.False(activity.IsLoading);
        Assert.Equal("Get-Date", Assert.Single(activity.Rows).Details);
        Assert.NotEmpty(rowsChangedOn);
        Assert.All(rowsChangedOn, thread => Assert.Equal(ui, thread));
        Assert.Equal([true, false], loading);
    });

    [Fact]
    public Task T_ACT_21_when_refreshes_overlap_the_last_one_started_wins() => UiThread.RunAsync(async _ =>
    {
        var engine = new Engine();
        var first = engine.Next([Entry("old")]);
        var second = engine.Next([Entry("new"), Entry("newer")]);
        var activity = new ActivityViewModel(engine);

        var older = activity.RefreshAsync();
        Assert.True(first.Started.Wait(Wait));
        var newer = activity.RefreshAsync();
        Assert.True(second.Started.Wait(Wait));

        second.Release.Set();
        await newer;
        Assert.Equal(["newer", "new"], activity.Rows.Select(row => row.Details).OrderByDescending(text => text, StringComparer.Ordinal));
        // The newest rows are on screen, so loading has ended even though the ignored older read still runs (M3h-C2).
        Assert.False(older.IsCompleted);
        Assert.False(activity.IsLoading);

        first.Release.Set();
        await older;
        Assert.Equal(2, activity.Rows.Count);
        Assert.DoesNotContain(activity.Rows, row => row.Details == "old");
        Assert.False(activity.IsLoading);
    });

    [Fact]
    public Task T_ACT_22_a_failed_read_keeps_the_rows_and_reaches_the_caller() => UiThread.RunAsync(async _ =>
    {
        var engine = new Engine();
        var good = engine.Next([Entry("kept")]);
        good.Release.Set();
        var activity = new ActivityViewModel(engine);
        await activity.RefreshAsync();

        var bad = engine.Next(null);
        bad.Release.Set();
        await Assert.ThrowsAsync<IOException>(activity.RefreshAsync);

        Assert.Equal("kept", Assert.Single(activity.Rows).Details);
        Assert.False(activity.IsLoading);
    });

    private static ActivityEntry Entry(string command) => new(
        DateTimeOffset.UtcNow, "0123456789abcdef0123456789abcdef", "Anna's laptop", "terminal", "run_command",
        System.Text.Json.JsonSerializer.Serialize(new { command }), "allowed", "owner", "ok", 5);

    private sealed class Read(IReadOnlyList<ActivityEntry>? entries)
    {
        public IReadOnlyList<ActivityEntry>? Entries { get; } = entries;

        public ManualResetEventSlim Started { get; } = new();

        public ManualResetEventSlim Release { get; } = new();

        public int Thread { get; set; }
    }

    private sealed class Engine : IHostEngine
    {
        private readonly ConcurrentQueue<Read> _reads = new();

        public HostSnapshot Current { get; } = new(true, false, [], null, [], [], 0, false, []);

        public event Action<HostSnapshot>? Changed
        {
            add { }
            remove { }
        }

        // A null list makes that read fail.
        public Read Next(IReadOnlyList<ActivityEntry>? entries)
        {
            var read = new Read(entries);
            _reads.Enqueue(read);
            return read;
        }

        public IReadOnlyList<ActivityEntry> ReadActivity()
        {
            Assert.True(_reads.TryDequeue(out var read), "unexpected ReadActivity call");
            read!.Thread = Environment.CurrentManagedThreadId;
            read.Started.Set();
            Assert.True(read.Release.Wait(Wait), "the test never released ReadActivity");
            return read.Entries ?? throw new IOException("The activity database is locked.");
        }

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

        public void RemoveRule(string id)
        {
        }
    }

    // A single thread with its own SynchronizationContext, standing in for the WPF dispatcher.
    private sealed class UiThread : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = [];

        public static Task RunAsync(Func<int, Task> test)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var context = new UiThread();
            var thread = new Thread(() =>
            {
                SetSynchronizationContext(context);
                context.Post(async _ =>
                {
                    try
                    {
                        await test(Environment.CurrentManagedThreadId);
                        done.SetResult();
                    }
                    catch (Exception exception)
                    {
                        done.SetException(exception);
                    }
                    finally
                    {
                        context._queue.CompleteAdding();
                    }
                }, null);
                foreach (var (callback, state) in context._queue.GetConsumingEnumerable())
                {
                    callback(state);
                }
            });
            thread.Start();
            return done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            if (!_queue.IsAddingCompleted)
            {
                _queue.Add((d, state));
            }
        }

        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();
    }
}
