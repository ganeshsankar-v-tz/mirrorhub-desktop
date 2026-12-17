namespace MirrorHub.Streaming.Decoder;

/// <summary>
/// Which YUV → RGB matrix to use, as 16-bit fixed point.
/// </summary>
/// <remarks>
/// This is not a detail that can be defaulted away. Decoding HD video with the
/// SD matrix, or limited-range video as if it were full-range, produces a
/// picture that is recognisably correct but visibly off — washed-out blacks and
/// shifted skin tones — which is the kind of wrong that ships, because nobody
/// can point at a single pixel and call it a bug. The encoder tells us which it
/// used; we read it rather than assume.
/// </remarks>
public readonly record struct YuvCoefficients(
    int LumaCoefficient,
    int LumaOffset,
    int RedV,
    int GreenU,
    int GreenV,
    int BlueU)
{
    /// <summary>Fixed-point fraction bits. Q16 keeps the whole matrix exact in 32-bit ints.</summary>
    public const int FractionBits = 16;
    public const int One = 1 << FractionBits;

    /// <summary>
    /// Added before the shift so the result rounds to nearest instead of
    /// truncating.
    /// </summary>
    /// <remarks>
    /// Not cosmetic. 255/219 is 76309.29 in Q16 and stores as 76309, so
    /// limited-range white (Y=235) truncates to 254 — peak white is never
    /// reached, and every white area in the mirror is off by one. Rounding
    /// costs an add and puts both ends of the range where they belong.
    /// </remarks>
    public const int Rounding = 1 << (FractionBits - 1);

    /// <summary>BT.601, limited range (16–235). SD, and what most encoders fall back to.</summary>
    public static readonly YuvCoefficients Bt601Limited = new(
        LumaCoefficient: 76309,  // 255/219
        LumaOffset: 16,
        RedV: 104597,
        GreenU: 25674,
        GreenV: 53279,
        BlueU: 132201);

    /// <summary>BT.709, limited range. HD, and what phone encoders emit at 720p and above.</summary>
    public static readonly YuvCoefficients Bt709Limited = new(
        LumaCoefficient: 76309,
        LumaOffset: 16,
        RedV: 117489,
        GreenU: 13975,
        GreenV: 34925,
        BlueU: 138438);

    /// <summary>BT.601, full range (0–255). The "JPEG" matrix.</summary>
    public static readonly YuvCoefficients Bt601Full = new(
        LumaCoefficient: One,
        LumaOffset: 0,
        RedV: 91881,
        GreenU: 22554,
        GreenV: 46802,
        BlueU: 116129);

    /// <summary>BT.709, full range.</summary>
    public static readonly YuvCoefficients Bt709Full = new(
        LumaCoefficient: One,
        LumaOffset: 0,
        RedV: 103206,
        GreenU: 12276,
        GreenV: 30679,
        BlueU: 121609);

    /// <summary>
    /// Picks a matrix from what the stream declared.
    /// </summary>
    /// <param name="isRec709">
    /// True for BT.709 / BT.2020-ish content. When the stream says nothing,
    /// resolution is the usual tiebreak — and every device we mirror is HD.
    /// </param>
    public static YuvCoefficients For(bool isRec709, bool isFullRange) => (isRec709, isFullRange) switch
    {
        (true,  false) => Bt709Limited,
        (true,  true)  => Bt709Full,
        (false, false) => Bt601Limited,
        (false, true)  => Bt601Full,
    };
}
