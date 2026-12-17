using FFmpeg.AutoGen;

namespace MirrorHub.Streaming.Decoder;

/// <summary>
/// What the FFmpeg bundled with this build can actually do.
/// </summary>
/// <param name="H264Encoder">
/// The name of an H.264 encoder that is present, or null. Combined recording
/// composes several mirrors into one picture and has to encode the result;
/// per-device recording does not, and works without this.
/// </param>
/// <param name="CanReadMp4">
/// Whether an MP4 can be opened for reading. The gallery needs it for a
/// duration or a thumbnail.
/// </param>
/// <param name="CanWriteMp4">Whether an MP4 can be written. Recording needs it.</param>
/// <param name="Problem">Why nothing could be determined, or null.</param>
public sealed record FFmpegCapabilities(
    string? H264Encoder,
    bool CanReadMp4,
    bool CanWriteMp4,
    string? Problem = null)
{
    /// <summary>Whether several mirrors can be composed into one recording.</summary>
    public bool CanRecordCombined => H264Encoder is not null && CanWriteMp4;

    /// <summary>Whether a finished recording can be inspected.</summary>
    public bool CanInspectRecordings => CanReadMp4;

    /// <summary>Nothing loaded at all.</summary>
    public bool IsUnavailable => Problem is not null;
}

/// <summary>
/// Asks FFmpeg what it has, rather than assuming.
/// </summary>
/// <remarks>
/// <para>
/// The bundles genuinely differ, and not by accident. scrcpy's Windows FFmpeg
/// is built <c>--disable-everything</c> with eleven decoders, five muxers and
/// <c>--enable-demuxer=image2</c> — no encoders at all — which is 10 MB doing
/// exactly what scrcpy needs. A general LGPL build has every codec and is
/// 125 MB. Both are correct; they are for different jobs.
/// </para>
/// <para>
/// So a feature cannot be decided at compile time, or by platform, or by which
/// script fetched the libraries. It has to be asked. The alternative is a
/// button that is present on every build and silently produces nothing on
/// some of them.
/// </para>
/// </remarks>
public static unsafe class FFmpegProbe
{
    /// <summary>
    /// H.264 encoders worth using, best first.
    /// </summary>
    /// <remarks>
    /// OpenH264 before x264 deliberately. x264 is GPL, so a build containing
    /// it would place MirrorHub under the GPL — if one ever turns up here that
    /// is a packaging mistake, and preferring it would bury the evidence.
    /// <c>mpeg4</c> is the last resort: always present, much worse, but a
    /// recording nobody can play is worth less than a mediocre one.
    /// </remarks>
    private static readonly string[] H264Encoders =
    {
        "libopenh264",
        "libx264",
        "h264_nvenc",
        "h264_qsv",
        "h264_videotoolbox",
        "h264_vaapi",
    };

    private static FFmpegCapabilities? _cached;

    /// <summary>
    /// What this build can do. Probed once — the answer cannot change while
    /// the process is running, and each call otherwise walks every codec
    /// FFmpeg has.
    /// </summary>
    public static FFmpegCapabilities Current => _cached ??= Probe();

    /// <summary>Forgets the cached answer. For tests.</summary>
    public static void Reset() => _cached = null;

    public static FFmpegCapabilities Probe()
    {
        try
        {
            var encoder = H264Encoders.FirstOrDefault(name =>
                ffmpeg.avcodec_find_encoder_by_name(name) is not null);

            return new FFmpegCapabilities(
                encoder,
                CanReadMp4: HasDemuxer("mov,mp4,m4a,3gp,3g2,mj2"),
                CanWriteMp4: HasMuxer("mp4"));
        }
        catch (Exception ex)
        {
            // A missing or mismatched native library throws on the first call
            // into it. That is a finding rather than a crash: the window says
            // so, and the rest of the app carries on with what it can.
            return new FFmpegCapabilities(null, false, false, Describe(ex));
        }
    }

    /// <summary>
    /// Whether a demuxer is present, by name.
    /// </summary>
    /// <remarks>
    /// Walked rather than looked up, because there is no by-name lookup for
    /// demuxers in the C API — <c>av_find_input_format</c> takes the short
    /// name and MP4's is the whole comma-separated list, which is easy to get
    /// subtly wrong. Matching any comma-separated part is forgiving of that.
    /// </remarks>
    private static bool HasDemuxer(string name)
    {
        void* opaque = null;
        AVInputFormat* format;

        while ((format = ffmpeg.av_demuxer_iterate(&opaque)) is not null)
        {
            var candidate = Marshal(format->name);
            if (candidate is null) continue;

            if (candidate.Split(',').Any(part =>
                    name.Split(',').Contains(part, StringComparer.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasMuxer(string name)
    {
        void* opaque = null;
        AVOutputFormat* format;

        while ((format = ffmpeg.av_muxer_iterate(&opaque)) is not null)
        {
            var candidate = Marshal(format->name);
            if (candidate is null) continue;

            if (candidate.Split(',').Contains(name, StringComparer.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    private static string? Marshal(byte* value)
        => value is null ? null : System.Runtime.InteropServices.Marshal.PtrToStringAnsi((IntPtr)value);

    /// <summary>
    /// The exception as a sentence for the window.
    /// </summary>
    /// <remarks>
    /// The inner exception carries the useful half — which library did not
    /// load — and the outer one is usually a TypeInitializationException that
    /// says nothing.
    /// </remarks>
    private static string Describe(Exception ex)
    {
        var root = ex;
        while (root.InnerException is not null) root = root.InnerException;

        return root.Message;
    }
}
