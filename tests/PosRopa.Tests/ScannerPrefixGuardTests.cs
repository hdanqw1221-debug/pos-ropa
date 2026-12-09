using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

public sealed class ScannerPrefixGuardTests
{
    [Theory]
    [InlineData("##", "##0001234567890")]
    [InlineData("POS:", "POS:00001234")]
    public void KeyboardCharactersWithCompleteVerifiedPrefixNeverEnterAnAmountOrReference(string prefix, string scan)
    {
        var guard = new ScannerPrefixGuard(prefix); var value = "125,50";
        foreach (var character in scan) value = Apply(value, character.ToString(), guard);
        Assert.Equal("125,50", value); Assert.True(guard.IsCapturing);
        Assert.True(guard.Suffix().Handled); Assert.False(guard.IsCapturing);
        Assert.False(guard.Suffix().Handled);
    }

    [Fact]
    public void MultiCharacterTextCompositionHasTheSameProtectionAsIndividualKeys()
    {
        var guard = new ScannerPrefixGuard("##");
        Assert.Equal("", Apply("", "##001234", guard)); Assert.True(guard.Suffix().Handled);
        Assert.Equal("123,45", Apply("", "123,45", guard));
    }

    [Theory]
    [InlineData("")]
    [InlineData("12")]
    [InlineData(",,")]
    [InlineData("-X")]
    public void IndistinguishableNumericPrefixRequiresExplicitScanFocusAndDoesNotDiscardManualAmounts(string prefix)
    {
        var guard = new ScannerPrefixGuard(prefix); Assert.False(guard.IsEnabled);
        Assert.Equal("1200,50", Apply("", "1200,50", guard)); Assert.False(guard.Suffix().Handled);
    }

    [Fact]
    public void HumanTextThatDoesNotCompletePrefixIsReplayedWithoutLosingCharacters()
    {
        var guard = new ScannerPrefixGuard("POS:"); var value = "";
        foreach (var character in "PO-123") value = Apply(value, character.ToString(), guard);
        Assert.Equal("PO-123", value); Assert.False(guard.Suffix().Handled);
        Assert.Equal("", Apply("", "PO", guard));
        var suffix = guard.Suffix(); Assert.False(suffix.Handled); Assert.Equal("PO", suffix.ReplayText);
    }

    [Fact]
    public void NextManualAmountIsAcceptedAfterScannerSuffix()
    {
        var guard = new ScannerPrefixGuard("##");
        foreach (var character in "##000123") _ = guard.Text(character.ToString());
        Assert.True(guard.Suffix().Handled);
        Assert.Equal("199700", Apply("", "199700", guard));
    }

    private static string Apply(string current, string text, ScannerPrefixGuard guard)
    {
        var decision = guard.Text(text); return current + (decision.Handled ? decision.ReplayText : text);
    }
}
