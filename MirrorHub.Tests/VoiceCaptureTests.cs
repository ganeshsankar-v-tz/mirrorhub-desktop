using MirrorHub.App.Recording;
using Xunit;

namespace MirrorHub.Tests;

/// <summary>
/// The shape of the narration track.
///
/// These constants are not decoration: the encoder declares the MP4's audio
/// stream from <see cref="VoiceCapture.PcmEncoding"/> while the capture writes
/// buffers to match, and the recorder converts byte counts to timestamps from
/// the same three numbers. Changing one of them without the others produces a
/// file that plays at the wrong speed, or drifts out of step with the picture
/// over the length of the recording — neither of which fails loudly.
/// </summary>
public class VoiceCaptureTests
{
    [Fact]
    public void NarrationIsMono48kHz16Bit()
    {
        Assert.Equal(48_000u, VoiceCapture.SampleRate);
        Assert.Equal(1u, VoiceCapture.Channels);
        Assert.Equal(16u, VoiceCapture.BitsPerSample);
    }

    /// <summary>
    /// And the declared stream agrees with them, which is what the encoder is
    /// told and what the buffers are actually written as.
    /// </summary>
    [Fact]
    public void TheDeclaredStreamMatchesWhatIsCaptured()
    {
        var pcm = VoiceCapture.PcmEncoding();

        Assert.Equal(VoiceCapture.SampleRate, pcm.SampleRate);
        Assert.Equal(VoiceCapture.Channels, pcm.ChannelCount);
        Assert.Equal(VoiceCapture.BitsPerSample, pcm.BitsPerSample);
    }

    /// <summary>
    /// One second of audio is one second of bytes.
    ///
    /// The recorder times the audio track by counting the bytes it has handed
    /// over rather than by reading a clock, so that the track is exactly as
    /// long as the sound in it. That only holds while this arithmetic does.
    /// </summary>
    [Fact]
    public void ASecondOfAudioIsTheExpectedNumberOfBytes()
    {
        var bytesPerSecond =
            VoiceCapture.SampleRate * VoiceCapture.Channels * (VoiceCapture.BitsPerSample / 8);

        Assert.Equal(96_000u, bytesPerSecond);
    }
}
