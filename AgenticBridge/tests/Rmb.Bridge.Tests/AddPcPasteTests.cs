using Rmb.Bridge.Presentation;

namespace Rmb.Bridge.Tests;

/// <summary>F10: a pasted pairing code is accepted. Contract M3bG-C1 §4.2.</summary>
public sealed class AddPcPasteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("48210937")]
    [InlineData("4821 0937")]
    [InlineData(" 4821 0937 ")]
    [InlineData("4821\t0937")]
    [InlineData("48210937\r\n")]
    [InlineData("4 8 2 1 0 9 3 7")]
    public async Task T_F10_03_white_space_in_a_pasted_code_is_ignored(string pasted)
    {
        string? claimed = null;
        var addPc = new AddPcViewModel((code, _, _, _) =>
        {
            claimed = code;
            return Task.FromResult(new PairOutcome(true, null));
        })
        {
            Code = pasted,
            Alias = "mumpc",
        };

        Assert.True(addPc.CanPair);
        await addPc.PairAsync(Ct);
        Assert.Equal("48210937", claimed);
    }

    [Theory]
    [InlineData("4821093")]
    [InlineData("482109371")]
    [InlineData("4821-0937")]
    [InlineData("abcd efgh")]
    [InlineData("")]
    [InlineData("   ")]
    public void T_F10_04_anything_but_eight_digits_is_still_refused(string pasted)
    {
        var addPc = new AddPcViewModel((_, _, _, _) => Task.FromResult(new PairOutcome(true, null)))
        {
            Code = pasted,
            Alias = "mumpc",
        };

        Assert.False(addPc.CanPair);
    }
}
