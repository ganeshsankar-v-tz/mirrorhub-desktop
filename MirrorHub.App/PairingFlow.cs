using MirrorHub.Core.Adb;

namespace MirrorHub.App;

/// <summary>How the phone is going to be paired.</summary>
public enum PairingRoute
{
    /// <summary>Not chosen yet.</summary>
    Undecided,

    /// <summary>
    /// The phone scans a QR code. MirrorHub picks the pairing code and
    /// advertises the service, so nothing has to be typed.
    /// </summary>
    Qr,

    /// <summary>
    /// The phone shows an address and a six-digit code, and the user types
    /// them in. The <em>phone</em> chooses the code here.
    /// </summary>
    Code,
}

/// <summary>One step of the pairing flow.</summary>
public enum PairingStep
{
    /// <summary>Turn on Wireless debugging. Nothing works before this.</summary>
    Prepare,

    /// <summary>Scan a code, or type one.</summary>
    Choose,

    /// <summary>Doing it.</summary>
    Pair,

    /// <summary>It worked, and here is what that means.</summary>
    Done,
}

/// <summary>
/// The pairing flow, as a state machine.
///
/// The dialog used to show everything at once: three text boxes, two QR modes,
/// and two paragraphs of instructions, for a task that is strictly sequential
/// and where most of the fields do not apply to most users.
///
/// Worse, it mixed two routes that are mutually exclusive. The "Generate"
/// button — which picks a random six-digit code — sat directly beside the
/// manual pairing-code box, and its own tooltip said "use with native QR
/// only". In the manual route the *phone* chooses the code, so generating one
/// and typing it in cannot ever work. The control most likely to be pressed
/// was the one guaranteed to fail.
///
/// Separating the routes is what makes that impossible rather than merely
/// discouraged.
/// </summary>
public sealed class PairingFlow
{
    public PairingStep Step { get; private set; } = PairingStep.Prepare;
    public PairingRoute Route { get; private set; } = PairingRoute.Undecided;

    /// <summary>The address the phone shows, in the manual route.</summary>
    public string Address { get; set; } = string.Empty;

    /// <summary>The six digits the phone shows, in the manual route.</summary>
    public string Code { get; set; } = string.Empty;

    public void Choose(PairingRoute route)
    {
        Route = route;
        Step = PairingStep.Pair;
    }

    /// <summary>Moves on when the current step allows it.</summary>
    public bool Advance()
    {
        if (!CanAdvance) return false;

        Step = Step switch
        {
            PairingStep.Prepare => PairingStep.Choose,
            PairingStep.Choose => PairingStep.Pair,
            PairingStep.Pair => PairingStep.Done,
            _ => PairingStep.Done,
        };
        return true;
    }

    /// <summary>
    /// Back goes to the previous step, and from Pair it returns to the choice
    /// — because "I picked the wrong route" is the most likely reason to press
    /// it.
    /// </summary>
    public void Back()
    {
        Step = Step switch
        {
            PairingStep.Done => PairingStep.Pair,
            PairingStep.Pair => PairingStep.Choose,
            PairingStep.Choose => PairingStep.Prepare,
            _ => PairingStep.Prepare,
        };

        if (Step == PairingStep.Choose) Route = PairingRoute.Undecided;
    }

    public bool CanAdvance => Step switch
    {
        PairingStep.Prepare => true,
        PairingStep.Choose => Route != PairingRoute.Undecided,

        // The QR route has nothing to type: the phone scanning it is what
        // advances, so the button is not the way forward and says so.
        PairingStep.Pair => Route == PairingRoute.Code && IsReady,
        _ => false,
    };

    /// <summary>
    /// Whether the manual route has what it needs. Reuses the address parser
    /// built in T8, so "what counts as an address" is answered in one place.
    /// </summary>
    public bool IsReady =>
        DeviceAddress.TryParse(Address, out _, out _) && IsSixDigits(Code);

    /// <summary>
    /// The problem with what has been typed, or null.
    ///
    /// Specific, because "invalid input" on a form with two fields makes the
    /// user check both.
    /// </summary>
    public string? Problem
    {
        get
        {
            if (Route != PairingRoute.Code) return null;

            if (string.IsNullOrWhiteSpace(Address))
                return "Enter the pairing address the phone is showing.";

            if (!DeviceAddress.TryParse(Address, out _, out var why))
                return why;

            if (string.IsNullOrWhiteSpace(Code))
                return "Enter the six-digit code the phone is showing.";

            return IsSixDigits(Code)
                ? null
                : "The pairing code is exactly six digits.";
        }
    }

    private static bool IsSixDigits(string? s) =>
        s is { Length: 6 } && s.All(char.IsAsciiDigit);

    /// <summary>The heading for a step. One short sentence, in the imperative.</summary>
    public static string TitleOf(PairingStep step) => step switch
    {
        PairingStep.Prepare => "Turn on wireless debugging",
        PairingStep.Choose => "Scan a code, or type one",
        PairingStep.Pair => "Pair the device",
        _ => "Paired",
    };

    /// <summary>"Step 2 of 4" — a flow with no position is a flow with no end.</summary>
    public string Position => $"Step {(int)Step + 1} of 4";
}
