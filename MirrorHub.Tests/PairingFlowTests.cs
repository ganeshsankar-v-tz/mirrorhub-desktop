using MirrorHub.App;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// Pairing is strictly sequential and the dialog showed all of it at once:
/// three text boxes, two QR modes, and two paragraphs of instructions.
///
/// Worse, it mixed two mutually exclusive routes. The "Generate" button, which
/// picks a random six-digit code, sat directly beside the manual pairing-code
/// box — and in the manual route the *phone* chooses the code, so generating
/// one and typing it in cannot ever work. Its own tooltip said "use with
/// native QR only".
/// </summary>
public class PairingFlowTests
{
    private static PairingFlow AtPair(PairingRoute route)
    {
        var f = new PairingFlow();
        f.Advance();          // Prepare -> Choose
        f.Choose(route);
        return f;
    }

    [Fact]
    public void ItStartsAtTheOnlyStepThatMattersFirst()
    {
        var f = new PairingFlow();

        Assert.Equal(PairingStep.Prepare, f.Step);
        Assert.Equal("Step 1 of 4", f.Position);
    }

    /// <summary>
    /// Nothing works until wireless debugging is on, so that step never blocks
    /// — there is nothing for the user to get wrong yet.
    /// </summary>
    [Fact]
    public void ThePreparationStepAlwaysLetsYouContinue()
    {
        Assert.True(new PairingFlow().CanAdvance);
    }

    [Fact]
    public void AChoiceIsRequiredBeforePairing()
    {
        var f = new PairingFlow();
        f.Advance();

        Assert.Equal(PairingStep.Choose, f.Step);
        Assert.False(f.CanAdvance);

        f.Choose(PairingRoute.Qr);
        Assert.Equal(PairingStep.Pair, f.Step);
    }

    /// <summary>
    /// The QR route has nothing to type: the phone scanning the code is what
    /// finishes it. A "Next" button that does nothing would be worse than no
    /// button.
    /// </summary>
    [Fact]
    public void TheQrRouteIsNotAdvancedByAButton()
    {
        var f = AtPair(PairingRoute.Qr);

        Assert.False(f.CanAdvance);
    }

    [Fact]
    public void TheCodeRouteNeedsBothFieldsBeforeItWillPair()
    {
        var f = AtPair(PairingRoute.Code);
        Assert.False(f.CanAdvance);

        f.Address = "192.168.1.42:37541";
        Assert.False(f.CanAdvance);

        f.Code = "123456";
        Assert.True(f.CanAdvance);
    }

    /// <summary>
    /// The complaint names the field. "Invalid input" on a two-field form
    /// makes the user check both.
    /// </summary>
    [Fact]
    public void TheProblemNamesWhichFieldIsWrong()
    {
        var f = AtPair(PairingRoute.Code);

        Assert.Contains("pairing address", f.Problem);

        f.Address = "192.168.1.42:37541";
        Assert.Contains("six-digit code", f.Problem);

        f.Code = "12345";
        Assert.Contains("exactly six digits", f.Problem);

        f.Code = "123456";
        Assert.Null(f.Problem);
    }

    /// <summary>The address rules come from T8's parser, not a second copy of them.</summary>
    [Fact]
    public void ABadAddressGetsTheParsersOwnExplanation()
    {
        var f = AtPair(PairingRoute.Code);
        f.Address = "not an address";
        f.Code = "123456";

        Assert.NotNull(f.Problem);
        Assert.False(f.IsReady);
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12 456")]
    [InlineData("abcdef")]
    public void OnlySixDigitsIsASixDigitCode(string code)
    {
        var f = AtPair(PairingRoute.Code);
        f.Address = "192.168.1.42:37541";
        f.Code = code;

        Assert.False(f.IsReady);
    }

    /// <summary>
    /// Back from pairing returns to the choice and forgets the route, because
    /// "I picked the wrong one" is the most likely reason to press it.
    /// </summary>
    [Fact]
    public void BackFromPairingUnpicksTheRoute()
    {
        var f = AtPair(PairingRoute.Qr);
        f.Back();

        Assert.Equal(PairingStep.Choose, f.Step);
        Assert.Equal(PairingRoute.Undecided, f.Route);
    }

    [Fact]
    public void BackFromTheFirstStepStaysPut()
    {
        var f = new PairingFlow();
        f.Back();

        Assert.Equal(PairingStep.Prepare, f.Step);
    }

    [Fact]
    public void EveryStepHasAPositionAndATitle()
    {
        foreach (PairingStep step in Enum.GetValues<PairingStep>())
        {
            var title = PairingFlow.TitleOf(step);

            Assert.False(string.IsNullOrWhiteSpace(title));
            Assert.Equal(title, title.Trim());
        }

        var f = new PairingFlow();
        Assert.Equal("Step 1 of 4", f.Position);
        f.Advance();
        Assert.Equal("Step 2 of 4", f.Position);
    }

    /// <summary>
    /// The QR route never exposes the manual fields, which is what makes
    /// generating a code impossible to combine with typing one.
    /// </summary>
    [Fact]
    public void TheQrRouteHasNoFieldProblemsBecauseItHasNoFields()
    {
        var f = AtPair(PairingRoute.Qr);

        Assert.Null(f.Problem);
    }
}
