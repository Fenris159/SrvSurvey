using SrvSurvey.Desktop.Input;

namespace SrvSurvey.Desktop.Tests.Input;

public sealed class InputChordTests
{
    [Theory]
    [InlineData("ctrl alt s", "ALT CTRL S")]
    [InlineData("SHIFT ctrl Backspace", "CTRL SHIFT Backspace")]
    [InlineData("b10 b2", "B10 B2")]
    [InlineData("povur b1", "B1 PovUR")]
    [InlineData("rt lt", "LT RT")]
    [InlineData("vrlx", "VrLX")]
    [InlineData("vrlx vrlgrip", "VrLGrip VrLX")]
    [InlineData("vrrtrigger vrra", "VrRA VrRTrigger")]
    public void NormalizesLegacyKeyboardAndControllerChords(string value, string expected)
    {
        Assert.True(InputChord.TryNormalize(value, out string? normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("CTRL")]
    [InlineData("CTRL A B")]
    [InlineData("B129")]
    [InlineData("B1 B1")]
    [InlineData("B1 VrLX")]
    [InlineData("CTRL VrLX")]
    [InlineData("VrLX VrLX")]
    public void RejectsDisabledOrInvalidChords(string? value)
    {
        Assert.False(InputChord.TryNormalize(value, out _));
    }

    [Fact]
    public void ClassifiesSdlAndVrControllerChordsSeparately()
    {
        foreach (VrControllerButton button in Enum.GetValues<VrControllerButton>())
        {
            string token = VrControllerTokens.ToToken(button);
            Assert.True(VrControllerTokens.TryParse(token.ToLowerInvariant(), out VrControllerButton parsed));
            Assert.Equal(button, parsed);
            Assert.True(InputChord.IsVrControllerChord(token));
            Assert.True(InputChord.IsControllerToken(token));
            Assert.False(InputChord.IsSdlControllerChord(token));
        }

        Assert.False(VrControllerTokens.TryParse("0", out _));
        Assert.False(VrControllerTokens.TryParse("+1", out _));
        Assert.False(VrControllerTokens.TryParse("-1", out _));
        Assert.False(VrControllerTokens.TryParse("VrLY,VrLMenu", out _));
        Assert.False(InputChord.IsVrControllerChord("0"));
        Assert.False(InputChord.IsVrControllerChord("+1"));
        Assert.False(InputChord.IsVrControllerChord("VrLY,VrLMenu"));

        Assert.True(InputChord.IsSdlControllerChord("B1 B4"));
        Assert.True(InputChord.IsControllerToken("B1"));
        Assert.False(InputChord.IsVrControllerChord("B1 B4"));
        Assert.False(InputChord.IsSdlControllerChord("ALT CTRL X"));
        Assert.False(InputChord.IsVrControllerChord("ALT CTRL X"));
        Assert.False(InputChord.IsSdlControllerChord(null));
        Assert.False(InputChord.IsVrControllerChord(null));
    }
}
