using System.Text;

namespace Rmb.Tunnel.Tests;

/// <summary>F3: the paused notice frame next to the TLS frames of I5 v2. Contract M3bF-C1 §4.1.</summary>
public sealed class SessionNoticeTests
{
    [Fact]
    public void T_F3_01_a_notice_has_type_3_the_session_number_big_endian_and_the_reason()
    {
        var notice = RelayTlsStream.CreateNotice(0x01020304, "paused");

        Assert.Equal(new byte[] { 0x03, 0x01, 0x02, 0x03, 0x04 }.Concat(Encoding.ASCII.GetBytes("paused")), notice.ToArray());
        Assert.True(RelayTlsStream.TryReadNotice(notice, out var number, out var reason));
        Assert.Equal(0x01020304u, number);
        Assert.Equal("paused", reason);
    }

    [Fact]
    public void T_F3_02_notices_and_tls_frames_are_never_mistaken_for_each_other()
    {
        var notice = RelayTlsStream.CreateNotice(7, "paused");
        byte[] tls = [0x02, 0, 0, 0, 7, 0x16, 0x03, 0x01];

        Assert.False(RelayTlsStream.TryReadFrame(notice, out _, out _));
        Assert.False(RelayTlsStream.TryReadNotice(tls, out _, out _));
        Assert.True(RelayTlsStream.TryReadFrame(tls, out var number, out _));
        Assert.Equal(7u, number);
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 0x03 })]
    [InlineData(new byte[] { 0x03, 0, 0, 0, 7 })]
    [InlineData(new byte[] { 0x03, 0, 0, 0, 0, (byte)'p' })]
    [InlineData(new byte[] { 0x03, 0, 0, 0, 7, 0xC3, 0xA6 })]
    [InlineData(new byte[] { 0x03, 0, 0, 0, 7, (byte)'a', 0x0A })]
    public void T_F3_03_malformed_notices_are_rejected(byte[] payload)
    {
        Assert.False(RelayTlsStream.TryReadNotice(payload, out _, out _));
    }

    [Fact]
    public void T_F3_04_a_reason_over_32_bytes_is_rejected_both_ways()
    {
        var tooLong = new string('a', 33);
        byte[] payload = [0x03, 0, 0, 0, 7, .. Encoding.ASCII.GetBytes(tooLong)];

        Assert.False(RelayTlsStream.TryReadNotice(payload, out _, out _));
        Assert.Throws<ArgumentException>(() => RelayTlsStream.CreateNotice(7, tooLong));
        Assert.Throws<ArgumentException>(() => RelayTlsStream.CreateNotice(7, ""));
        Assert.Throws<ArgumentException>(() => RelayTlsStream.CreateNotice(7, "pausé"));
        Assert.ThrowsAny<ArgumentException>(() => RelayTlsStream.CreateNotice(0, "paused"));
        Assert.True(RelayTlsStream.TryReadNotice(RelayTlsStream.CreateNotice(uint.MaxValue, new string('z', 32)), out _, out _));
    }

    [Fact]
    public void T_F3_05_a_refused_session_is_an_io_failure_that_carries_its_reason()
    {
        var refused = new SessionRefusedException("paused");

        Assert.IsAssignableFrom<IOException>(refused);
        Assert.Equal("paused", refused.Reason);
    }
}
