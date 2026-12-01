using Rmb.Bridge.Presentation;

namespace Rmb.Bridge.Tests;

/// <summary>The PC list status, including the approval badge. Contract M3e-C1 §1.3.</summary>
public sealed class PcStatusTests
{
    [Theory]
    [InlineData(true, 0, "Online")]
    [InlineData(true, 1, "Waiting for approval")]
    [InlineData(true, 7, "Waiting for approval")]
    [InlineData(false, 0, "Offline")]
    [InlineData(false, 2, "Offline")]
    public void T_BADGE_06_the_status_text_shows_a_waiting_approval_only_while_online(bool online, int pending, string expected)
    {
        Assert.Equal(expected, PcStatus.Text(online, pending));
    }
}
