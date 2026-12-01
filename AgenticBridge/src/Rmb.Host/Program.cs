using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rmb.Host;
using Rmb.Host.Control;
using Rmb.Host.Core;
using Rmb.RelayClient;

if (args is not ["--settings", var settingsFile])
{
    Console.Error.WriteLine("Usage: Rmb.Host --settings <file>");
    return 1;
}

using var stopping = new CancellationTokenSource();
ConsoleCancelEventHandler cancel = (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    stopping.Cancel();
};
Console.CancelKeyPress += cancel;
try
{
    var settings = DeviceStorage.Read<HostSettings>(settingsFile);
    var prompts = new ConsoleHostPrompts();
    await using var engine = new HostEngine(settings, prompts, TimeProvider.System);
    engine.Output += Console.WriteLine;
    engine.Error += Console.Error.WriteLine;
    await engine.StartAsync(stopping.Token);
    await engine.WaitUntilConnectedAsync(stopping.Token);
    Console.WriteLine(engine.Current.SharingPaused ? $"READY{Environment.NewLine}SHARING PAUSED" : "READY");
    await ReadCommandsAsync(engine, prompts, stopping.Token);
    return 0;
}
catch (OperationCanceledException) when (stopping.IsCancellationRequested)
{
    return 0;
}
catch (Exception exception) when (exception is IOException or JsonException or ArgumentException
    or InvalidDataException or UnauthorizedAccessException or CryptographicException or SqliteException)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}
finally
{
    Console.CancelKeyPress -= cancel;
}

static async Task ReadCommandsAsync(HostEngine engine, ConsoleHostPrompts prompts, CancellationToken cancellationToken)
{
    while (await Task.Run(Console.ReadLine).WaitAsync(cancellationToken) is { } line)
    {
        var command = line.Trim();
        if (command == "quit")
        {
            return;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            switch (command)
            {
                case "pair":
                    var code = await engine.CreatePairingCodeAsync(deadline.Token);
                    Console.WriteLine($"PAIRING CODE: {code.Code}");
                    break;
                case "accept":
                case "deny":
                    var answer = engine.PairingAnswer;
                    if (prompts.AnswerPairing(command == "accept"))
                    {
                        await answer.WaitAsync(deadline.Token);
                    }

                    break;
                case "status":
                    Console.WriteLine(engine.RelayConnected ? "ONLINE" : "OFFLINE");
                    break;
                case "no-ask on":
                    if (!engine.SetRunWithoutAsking(true))
                    {
                        Console.WriteLine("NO ASK PROBLEM Share Terminal first.");
                    }

                    break;
                case "no-ask off":
                    engine.SetRunWithoutAsking(false);
                    break;
                case "no-ask":
                    Console.WriteLine(engine.Current.RunWithoutAsking ? "NO ASK STATE on" : "NO ASK STATE off");
                    break;
                case "disconnect":
                    await engine.PauseAsync();
                    Console.WriteLine("SHARING PAUSED");
                    break;
                case "resume":
                    engine.Resume();
                    Console.WriteLine("SHARING RESUMED");
                    break;
                case "scan":
                    PrintScan(engine);
                    break;
                case var addServer when addServer.StartsWith("add-server ", StringComparison.Ordinal):
                    PrintServerProblems(engine.AddServer(ReadDraft(addServer["add-server ".Length..])));
                    break;
                case var changeServer when changeServer.StartsWith("change-server ", StringComparison.Ordinal):
                    var change = changeServer["change-server ".Length..].Trim();
                    var split = change.IndexOf(' ');
                    if (split < 0)
                    {
                        throw new ArgumentException("Expected change-server <name> <json>.");
                    }

                    PrintServerProblems(engine.ChangeServer(change[..split], ReadDraft(change[(split + 1)..])));
                    break;
                case var removeServer when removeServer.StartsWith("remove-server ", StringComparison.Ordinal):
                    PrintServerProblems(engine.RemoveServer(removeServer["remove-server ".Length..].Trim()));
                    break;
                case "servers":
                    var servers = engine.ListAddedServers();
                    foreach (var server in servers)
                    {
                        var kind = server.Server.Type == "stdio" ? "program" : "address";
                        Console.WriteLine($"SERVER {server.Server.Name} {server.AddedBy} {kind} {server.DeviceId ?? "-"}");
                    }

                    Console.WriteLine($"SERVERS {servers.Count}");
                    break;
                case var share when share.StartsWith("share ", StringComparison.Ordinal):
                    await engine.ShareAndWaitAsync(share["share ".Length..].Trim());
                    break;
                case var unshare when unshare.StartsWith("unshare ", StringComparison.Ordinal):
                    await engine.UnshareAndWaitAsync(unshare["unshare ".Length..].Trim());
                    break;
                case var export when export.StartsWith("export ", StringComparison.Ordinal):
                    var path = export["export ".Length..].Trim();
                    Console.WriteLine($"EXPORTED {engine.ExportActivity(path)} {path}");
                    break;
                case var approval when approval.StartsWith("allow ", StringComparison.Ordinal)
                    || approval.StartsWith("always ", StringComparison.Ordinal)
                    || approval.StartsWith("remember ", StringComparison.Ordinal)
                    || approval.StartsWith("deny ", StringComparison.Ordinal):
                    await AnswerApprovalAsync(approval, prompts);
                    break;
                case "rules":
                    var rules = engine.Current.Rules;
                    foreach (var rule in rules)
                    {
                        Console.WriteLine($"RULE {rule.Id} {rule.DeviceId} {rule.Server} {rule.Tool} {rule.Command ?? "*"}");
                    }

                    Console.WriteLine($"RULES {rules.Count}");
                    break;
                case var forget when forget.StartsWith("forget ", StringComparison.Ordinal):
                    var id = forget["forget ".Length..].Trim();
                    Console.WriteLine(engine.TryRemoveRule(id) ? $"RULE REMOVED {id}" : $"RULE UNKNOWN {id}");
                    break;
                case var remove when remove.StartsWith("remove ", StringComparison.Ordinal):
                    await engine.RemoveDeviceAsync(remove["remove ".Length..].Trim(), deadline.Token);
                    break;
                default:
                    Console.Error.WriteLine("Commands: pair, accept, deny, remove <deviceId>, status, quit, "
                        + "allow <n>, always <n>, deny <n>, disconnect, resume, export <path>, scan, share <id>, unshare <id>, "
                        + "add-server <json>, change-server <name> <json>, remove-server <name>, servers, no-ask [on|off]");
                    break;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or SqliteException or JsonException)
        {
            Console.Error.WriteLine(exception.Message);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Console.Error.WriteLine("Timed out waiting for the relay.");
        }
    }
}

static ServerDraft ReadDraft(string json)
{
    using var document = JsonDocument.Parse(json);
    return ServerDraftJson.Read(document.RootElement);
}

static void PrintServerProblems(ServerChangeResult result)
{
    foreach (var problem in result.Problems)
    {
        Console.WriteLine($"SERVER PROBLEM {problem.Field} {problem.Message}");
    }
}

static Task AnswerApprovalAsync(string command, ConsoleHostPrompts prompts)
{
    var separator = command.IndexOf(' ');
    if (!long.TryParse(command.AsSpan(separator + 1), out var number) || number <= 0)
    {
        Console.Error.WriteLine("Expected a positive approval number.");
        return Task.CompletedTask;
    }

    var decision = command[..separator] switch
    {
        "allow" => ApprovalDecision.AllowOnce,
        "always" => ApprovalDecision.AllowUntilDisconnect,
        "remember" => ApprovalDecision.AllowAlways,
        _ => ApprovalDecision.Deny,
    };
    return prompts.AnswerAsync(number, decision);
}

static void PrintScan(HostEngine engine)
{
    var result = engine.Scan();
    var shared = engine.Current.Discovered.Where(candidate => candidate.Shared).Select(candidate => candidate.Id)
        .ToHashSet(StringComparer.Ordinal);
    foreach (var candidate in result.Servers)
    {
        if (candidate.NotShareableReason is { } reason)
        {
            Console.WriteLine($"NOT SHAREABLE {candidate.Id} {candidate.Name} {reason}");
            continue;
        }

        var sources = string.Join(", ", candidate.Sources);
        var marker = shared.Contains(candidate.Id) ? " [shared]" : "";
        Console.WriteLine($"FOUND {candidate.Id} {candidate.Name} {candidate.Server.Type} {sources}{marker}");
    }

    foreach (var problem in result.Problems)
    {
        Console.WriteLine($"PROBLEM {problem.File} {problem.Reason}");
    }

    Console.WriteLine($"SCAN DONE {result.Servers.Count} {result.Problems.Count}");
}
