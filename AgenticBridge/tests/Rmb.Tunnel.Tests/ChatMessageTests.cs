using System.Text;
using System.Text.Json;
using Rmb.Tunnel.Security;

namespace Rmb.Tunnel.Tests;

/// <summary>FS §3.8 and I5: the chat message, its feature and negotiation. Contract M3j-C1 §1.</summary>
public sealed class ChatMessageTests : IDisposable
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset At = new(2026, 12, 7, 14, 2, 0, TimeSpan.FromHours(1));

    private readonly TestIdentities _identities = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TunnelMessage Parse(string json) => TunnelMessage.Parse(Encoding.UTF8.GetBytes(json));

    public static TheoryData<ChatEntry> AllowedEntries() => new(
        new ChatEntry("a1", At, ChatFrom.Ai, ChatKind.Message, "I'm going to tidy Downloads.", ChatState.Shown),
        new ChatEntry("q-1", At, ChatFrom.Ai, ChatKind.Question, "Delete the copies?", ChatState.Open),
        new ChatEntry("q-2", At, ChatFrom.Ai, ChatKind.Question, "Which one?", ChatState.Answered) { Choices = ["Yes", "No", "Keep newest", new string('c', 40)] },
        new ChatEntry("q-3", At, ChatFrom.Ai, ChatKind.Question, "Still there?", ChatState.Closed),
        new ChatEntry("o1", At, ChatFrom.Owner, ChatKind.Message, "Please stop for now.", ChatState.Waiting),
        new ChatEntry("o2", At, ChatFrom.Owner, ChatKind.Message, "Thanks", ChatState.Seen),
        new ChatEntry("o3", At, ChatFrom.Owner, ChatKind.Message, "Hello?", ChatState.NotDelivered),
        new ChatEntry("o4", At, ChatFrom.Owner, ChatKind.Answer, "Yes", ChatState.Waiting) { QuestionId = "q-1" },
        new ChatEntry("o5", At, ChatFrom.Owner, ChatKind.Answer, "No", ChatState.Seen) { QuestionId = "q-2" },
        new ChatEntry("o6", At, ChatFrom.Owner, ChatKind.Answer, "Later", ChatState.NotDelivered) { QuestionId = "q-3" },
        new ChatEntry(new string('A', 64), At, ChatFrom.Ai, ChatKind.Message, new string('x', 2000), ChatState.Shown));

    [Theory]
    [MemberData(nameof(AllowedEntries))]
    public async Task T_CHAT_01_every_allowed_entry_survives_the_round_trip(ChatEntry entry)
    {
        var (bridge, host) = await ConnectAsync();

        await new TunnelPeer(host).SendChatAsync(entry, Ct);
        var received = Assert.IsType<TunnelMessage.Chat>(await new TunnelPeer(bridge).ReceiveAsync(Ct).WaitAsync(Window, Ct));

        Assert.Equal(entry.Id, received.Entry.Id);
        Assert.Equal(entry.Time, received.Entry.Time);
        Assert.Equal(entry.Time.Offset, received.Entry.Time.Offset);
        Assert.Equal(entry.From, received.Entry.From);
        Assert.Equal(entry.Kind, received.Entry.Kind);
        Assert.Equal(entry.Text, received.Entry.Text);
        Assert.Equal(entry.State, received.Entry.State);
        Assert.Equal(entry.Choices, received.Entry.Choices);
        Assert.Equal(entry.QuestionId, received.Entry.QuestionId);
    }

    [Fact]
    public async Task T_CHAT_02_the_wire_uses_lower_case_names_and_writes_choices_and_question_id_only_where_they_belong()
    {
        var (bridge, host) = await ConnectAsync();
        var sender = new TunnelPeer(host);

        await sender.SendChatAsync(new ChatEntry("o9", At, ChatFrom.Owner, ChatKind.Message, "Hi", ChatState.NotDelivered), Ct);
        using (var raw = await ReceiveJsonAsync(bridge))
        {
            Assert.Equal("chat", raw.RootElement.GetProperty("type").GetString());
            var entry = raw.RootElement.GetProperty("entry");
            Assert.Equal("o9", entry.GetProperty("id").GetString());
            Assert.Equal("owner", entry.GetProperty("from").GetString());
            Assert.Equal("message", entry.GetProperty("kind").GetString());
            Assert.Equal("Hi", entry.GetProperty("text").GetString());
            Assert.Equal("not_delivered", entry.GetProperty("state").GetString());
            Assert.Equal(At, DateTimeOffset.Parse(entry.GetProperty("time").GetString()!, System.Globalization.CultureInfo.InvariantCulture));
            Assert.False(entry.TryGetProperty("choices", out _));
            Assert.False(entry.TryGetProperty("questionId", out _));
        }

        await sender.SendChatAsync(new ChatEntry("q9", At, ChatFrom.Ai, ChatKind.Question, "Ok?", ChatState.Open) { Choices = ["Yes", "No"] }, Ct);
        using (var raw = await ReceiveJsonAsync(bridge))
        {
            var entry = raw.RootElement.GetProperty("entry");
            Assert.Equal("ai", entry.GetProperty("from").GetString());
            Assert.Equal("question", entry.GetProperty("kind").GetString());
            Assert.Equal("open", entry.GetProperty("state").GetString());
            Assert.Equal(["Yes", "No"], entry.GetProperty("choices").EnumerateArray().Select(choice => choice.GetString()!).ToArray());
            Assert.False(entry.TryGetProperty("questionId", out _));
        }

        await sender.SendChatAsync(new ChatEntry("q10", At, ChatFrom.Ai, ChatKind.Question, "Ok?", ChatState.Open), Ct);
        using (var raw = await ReceiveJsonAsync(bridge))
        {
            Assert.False(raw.RootElement.GetProperty("entry").TryGetProperty("choices", out _));
        }

        await sender.SendChatAsync(new ChatEntry("a9", At, ChatFrom.Owner, ChatKind.Answer, "Yes", ChatState.Seen) { QuestionId = "q9" }, Ct);
        using (var raw = await ReceiveJsonAsync(bridge))
        {
            var entry = raw.RootElement.GetProperty("entry");
            Assert.Equal("answer", entry.GetProperty("kind").GetString());
            Assert.Equal("seen", entry.GetProperty("state").GetString());
            Assert.Equal("q9", entry.GetProperty("questionId").GetString());
            Assert.False(entry.TryGetProperty("choices", out _));
        }

        foreach (var (state, name) in new[] { (ChatState.Answered, "answered"), (ChatState.Closed, "closed") })
        {
            await sender.SendChatAsync(new ChatEntry("q11", At, ChatFrom.Ai, ChatKind.Question, "Ok?", state), Ct);
            using var raw = await ReceiveJsonAsync(bridge);
            Assert.Equal(name, raw.RootElement.GetProperty("entry").GetProperty("state").GetString());
        }

        foreach (var (state, name) in new[] { (ChatState.Shown, "shown"), (ChatState.Waiting, "waiting") })
        {
            var entry = state == ChatState.Shown
                ? new ChatEntry("m1", At, ChatFrom.Ai, ChatKind.Message, "x", state)
                : new ChatEntry("m2", At, ChatFrom.Owner, ChatKind.Message, "x", state);
            await sender.SendChatAsync(entry, Ct);
            using var raw = await ReceiveJsonAsync(bridge);
            Assert.Equal(name, raw.RootElement.GetProperty("entry").GetProperty("state").GetString());
        }
    }

    [Fact]
    public void T_CHAT_03_parse_reads_a_written_message_and_ignores_unknown_properties()
    {
        var message = Assert.IsType<TunnelMessage.Chat>(Parse(
            """{"type":"chat","later":1,"entry":{"id":"a-1","time":"2026-12-07T14:02:00.0000000+01:00","from":"ai","kind":"question","text":"Ok?","state":"open","choices":["Yes","No"],"extra":"x"}}"""));

        Assert.Equal("a-1", message.Entry.Id);
        Assert.Equal(At, message.Entry.Time);
        Assert.Equal(ChatFrom.Ai, message.Entry.From);
        Assert.Equal(ChatKind.Question, message.Entry.Kind);
        Assert.Equal(ChatState.Open, message.Entry.State);
        Assert.Equal(["Yes", "No"], message.Entry.Choices);
        Assert.Null(message.Entry.QuestionId);
    }

    public static TheoryData<string> InvalidMessages()
    {
        const string time = "\"time\":\"2026-12-07T14:02:00.0000000+01:00\"";
        string Entry(string body) => """{"type":"chat","entry":{""" + body + "}}";
        var data = new TheoryData<string>
        {
            """{"type":"chat"}""",
            """{"type":"chat","entry":"x"}""",
            Entry($"\"from\":\"ai\",\"kind\":\"message\",\"text\":\"x\",\"state\":\"shown\",{time}"),
            Entry($"\"id\":\"\",\"from\":\"ai\",\"kind\":\"message\",\"text\":\"x\",\"state\":\"shown\",{time}"),
            Entry($"\"id\":\"{new string('a', 65)}\",\"from\":\"ai\",\"kind\":\"message\",\"text\":\"x\",\"state\":\"shown\",{time}"),
            Entry($"\"id\":\"a b\",\"from\":\"ai\",\"kind\":\"message\",\"text\":\"x\",\"state\":\"shown\",{time}"),
            Entry($"\"id\":\"a_b\",\"from\":\"ai\",\"kind\":\"message\",\"text\":\"x\",\"state\":\"shown\",{time}"),
            Entry($"\"id\":7,\"from\":\"ai\",\"kind\":\"message\",\"text\":\"x\",\"state\":\"shown\",{time}"),
            Entry("\"id\":\"a\",\"from\":\"ai\",\"kind\":\"message\",\"text\":\"x\",\"state\":\"shown\""),
            Entry("\"id\":\"a\",\"from\":\"ai\",\"kind\":\"message\",\"text\":\"x\",\"state\":\"shown\",\"time\":\"yesterday\""),
            Entry("\"id\":\"a\",\"from\":\"ai\",\"kind\":\"message\",\"text\":\"x\",\"state\":\"shown\",\"time\":5"),
            Entry($"\"id\":\"a\",\"from\":\"AI\",\"kind\":\"message\",\"text\":\"x\",\"state\":\"shown\",{time}"),
            Entry($"\"id\":\"a\",\"from\":\"user\",\"kind\":\"message\",\"text\":\"x\",\"state\":\"shown\",{time}"),
            Entry($"\"id\":\"a\",\"from\":\"ai\",\"kind\":\"note\",\"text\":\"x\",\"state\":\"shown\",{time}"),
            Entry($"\"id\":\"a\",\"from\":\"ai\",\"kind\":\"message\",\"text\":\"x\",\"state\":\"NotDelivered\",{time}"),
            Entry($"\"id\":\"a\",\"from\":\"ai\",\"kind\":\"message\",\"text\":\"\",\"state\":\"shown\",{time}"),
            Entry($"\"id\":\"a\",\"from\":\"ai\",\"kind\":\"message\",\"text\":\"{new string('x', 2001)}\",\"state\":\"shown\",{time}"),
            Entry($"\"id\":\"a\",\"from\":\"ai\",\"kind\":\"message\",\"text\":null,\"state\":\"shown\",{time}"),
            // Wrong combinations.
            Entry($"\"id\":\"a\",\"from\":\"ai\",\"kind\":\"message\",\"text\":\"x\",\"state\":\"open\",{time}"),
            Entry($"\"id\":\"a\",\"from\":\"ai\",\"kind\":\"question\",\"text\":\"x\",\"state\":\"shown\",{time}"),
            Entry($"\"id\":\"a\",\"from\":\"ai\",\"kind\":\"question\",\"text\":\"x\",\"state\":\"seen\",{time}"),
            Entry($"\"id\":\"a\",\"from\":\"ai\",\"kind\":\"answer\",\"text\":\"x\",\"state\":\"seen\",\"questionId\":\"q\",{time}"),
            Entry($"\"id\":\"a\",\"from\":\"owner\",\"kind\":\"question\",\"text\":\"x\",\"state\":\"open\",{time}"),
            Entry($"\"id\":\"a\",\"from\":\"owner\",\"kind\":\"message\",\"text\":\"x\",\"state\":\"shown\",{time}"),
            Entry($"\"id\":\"a\",\"from\":\"owner\",\"kind\":\"message\",\"text\":\"x\",\"state\":\"answered\",{time}"),
            Entry($"\"id\":\"a\",\"from\":\"owner\",\"kind\":\"answer\",\"text\":\"x\",\"state\":\"seen\",{time}"),
            Entry($"\"id\":\"a\",\"from\":\"owner\",\"kind\":\"answer\",\"text\":\"x\",\"state\":\"seen\",\"questionId\":\"\",{time}"),
            Entry($"\"id\":\"a\",\"from\":\"owner\",\"kind\":\"answer\",\"text\":\"x\",\"state\":\"seen\",\"questionId\":\"q q\",{time}"),
            Entry($"\"id\":\"a\",\"from\":\"owner\",\"kind\":\"message\",\"text\":\"x\",\"state\":\"seen\",\"questionId\":\"q\",{time}"),
            Entry($"\"id\":\"a\",\"from\":\"ai\",\"kind\":\"question\",\"text\":\"x\",\"state\":\"open\",\"questionId\":\"q\",{time}"),
            Entry($"\"id\":\"a\",\"from\":\"ai\",\"kind\":\"message\",\"text\":\"x\",\"state\":\"shown\",\"choices\":[\"Yes\"],{time}"),
            Entry($"\"id\":\"a\",\"from\":\"owner\",\"kind\":\"answer\",\"text\":\"x\",\"state\":\"seen\",\"questionId\":\"q\",\"choices\":[\"Yes\"],{time}"),
            // Bad choices.
            Entry($"\"id\":\"a\",\"from\":\"ai\",\"kind\":\"question\",\"text\":\"x\",\"state\":\"open\",\"choices\":[\"1\",\"2\",\"3\",\"4\",\"5\"],{time}"),
            Entry($"\"id\":\"a\",\"from\":\"ai\",\"kind\":\"question\",\"text\":\"x\",\"state\":\"open\",\"choices\":[\"\"],{time}"),
            Entry($"\"id\":\"a\",\"from\":\"ai\",\"kind\":\"question\",\"text\":\"x\",\"state\":\"open\",\"choices\":[\"{new string('c', 41)}\"],{time}"),
            Entry($"\"id\":\"a\",\"from\":\"ai\",\"kind\":\"question\",\"text\":\"x\",\"state\":\"open\",\"choices\":[1],{time}"),
            Entry($"\"id\":\"a\",\"from\":\"ai\",\"kind\":\"question\",\"text\":\"x\",\"state\":\"open\",\"choices\":\"Yes\",{time}"),
        };
        return data;
    }

    [Theory]
    [MemberData(nameof(InvalidMessages))]
    public async Task T_CHAT_04_invalid_chat_messages_break_the_session(string json)
    {
        var (bridge, host) = await ConnectAsync();
        var receiver = new TunnelPeer(bridge);

        await host.SendAsync(Encoding.UTF8.GetBytes(json), Ct);

        var failure = await Assert.ThrowsAsync<IOException>(() => receiver.ReceiveAsync(Ct).WaitAsync(Window, Ct));
        Assert.Equal("Invalid secure tunnel message.", failure.Message);
    }

    public static TheoryData<ChatEntry> RefusedEntries() => new(
        new ChatEntry("", At, ChatFrom.Ai, ChatKind.Message, "x", ChatState.Shown),
        new ChatEntry("a b", At, ChatFrom.Ai, ChatKind.Message, "x", ChatState.Shown),
        new ChatEntry("a", At, ChatFrom.Ai, ChatKind.Message, "", ChatState.Shown),
        new ChatEntry("a", At, ChatFrom.Ai, ChatKind.Message, new string('x', 2001), ChatState.Shown),
        new ChatEntry("a", At, ChatFrom.Ai, ChatKind.Message, "x", ChatState.Waiting),
        new ChatEntry("a", At, ChatFrom.Owner, ChatKind.Question, "x", ChatState.Open),
        new ChatEntry("a", At, ChatFrom.Owner, ChatKind.Answer, "x", ChatState.Seen),
        new ChatEntry("a", At, ChatFrom.Owner, ChatKind.Message, "x", ChatState.Seen) { QuestionId = "q" },
        new ChatEntry("a", At, ChatFrom.Ai, ChatKind.Message, "x", ChatState.Shown) { Choices = ["Yes"] },
        new ChatEntry("a", At, ChatFrom.Ai, ChatKind.Question, "x", ChatState.Open) { Choices = ["1", "2", "3", "4", "5"] },
        new ChatEntry("a", At, ChatFrom.Ai, ChatKind.Question, "x", ChatState.Open) { Choices = [new string('c', 41)] });

    [Theory]
    [MemberData(nameof(RefusedEntries))]
    public async Task T_CHAT_05_send_refuses_an_entry_the_receiver_would_reject(ChatEntry entry)
    {
        var (_, host) = await ConnectAsync();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => new TunnelPeer(host).SendChatAsync(entry, Ct));
    }

    [Fact]
    public void T_CHAT_06_chat_is_used_only_when_both_sides_list_it_and_no_server_is_named_chat()
    {
        Assert.Equal("chat", TunnelFeatures.Chat);

        Assert.True(ChatNegotiation.HostOffersChat(["approvals", "chat"], ["files", "terminal"]));
        Assert.False(ChatNegotiation.HostOffersChat(["approvals"], ["files"]));
        Assert.False(ChatNegotiation.HostOffersChat([], ["files"]));
        Assert.False(ChatNegotiation.HostOffersChat(["chat"], ["files", "chat"]));
        Assert.True(ChatNegotiation.HostOffersChat(["chat"], ["Chat"]));
        Assert.False(ChatNegotiation.HostOffersChat(["Chat"], ["files"]));

        Assert.True(ChatNegotiation.BridgeUsesChat(true, ["chat"]));
        Assert.False(ChatNegotiation.BridgeUsesChat(false, ["chat"]));
        Assert.False(ChatNegotiation.BridgeUsesChat(true, []));
        Assert.False(ChatNegotiation.BridgeUsesChat(true, ["approvals"]));
    }

    public void Dispose() => _identities.Dispose();

    private async Task<(SecureConnection Bridge, SecureConnection Host)> ConnectAsync()
    {
        var bridgeIdentity = _identities.Create();
        var hostIdentity = _identities.Create();
        var bridgeCertificate = bridgeIdentity.CreateCertificate();
        var hostCertificate = hostIdentity.CreateCertificate();
        var relay = new FramedDuplex();
        var accept = SecureChannel.AcceptAsync(relay.B, hostCertificate, bridgeIdentity.PublicKey, Ct);
        var connect = SecureChannel.ConnectAsync(relay.A, bridgeCertificate, hostIdentity.PublicKey, Ct);
        await Task.WhenAll(accept, connect).WaitAsync(Window, Ct);
        return (await connect, await accept);
    }

    private static async Task<JsonDocument> ReceiveJsonAsync(SecureConnection connection)
    {
        var message = await connection.ReceiveAsync(Ct).WaitAsync(Window, Ct);
        Assert.NotNull(message);
        return JsonDocument.Parse(message.Value);
    }
}
