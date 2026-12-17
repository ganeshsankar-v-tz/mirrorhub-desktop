using FFmpeg.AutoGen;
using MirrorHub.Streaming.Decoder;
using MirrorHub.Streaming.Frames;

namespace MirrorHub.Streaming.Recording;

/// <summary>What a finished recording turns out to contain.</summary>
/// <param name="Duration">How long it runs, or null if the file did not say.</param>
/// <param name="Problem">Why nothing could be read, or null.</param>
public sealed record RecordingDetails(
    TimeSpan? Duration,
    int Width,
    int Height,
    string? Codec,
    string? Problem = null)
{
    public bool IsUnavailable => Problem is not null;

    public static RecordingDetails Unavailable(string problem) => new(null, 0, 0, null, problem);
}

/// <summary>
/// Reads a finished recording back — how long it is, and what it looks like.
/// </summary>
/// <remarks>
/// <para>
/// Needs a demuxer, which is exactly what the compact FFmpeg bundled with
/// scrcpy does not have: it is built <c>--enable-demuxer=image2</c> and
/// nothing else, because scrcpy only ever writes files and never reads them.
/// So the gallery can show a name, a size and a date on every build, and a
/// duration and a thumbnail only where the libraries allow it.
/// </para>
/// <para>
/// Everything here opens the file, reads, and closes. A gallery of fifty
/// recordings must not hold fifty open format contexts, and the answers do not
/// change once a recording is finished.
/// </para>
/// </remarks>
public static unsafe class RecordingProbe
{
    /// <summary>Whether a recording can be read back at all on this build.</summary>
    public static bool IsSupported => FFmpegProbe.Current.CanInspectRecordings;

    /// <summary>
    /// Reads the duration and dimensions without decoding anything.
    /// </summary>
    /// <remarks>
    /// The container header carries both, so this costs a seek and a parse
    /// rather than a decode — which matters when it runs once per row of a
    /// gallery.
    /// </remarks>
    public static RecordingDetails Read(string path)
    {
        if (!IsSupported)
            return RecordingDetails.Unavailable("This build cannot read MP4 files back.");

        if (!File.Exists(path))
            return RecordingDetails.Unavailable("The file is no longer there.");

        AVFormatContext* format = null;

        try
        {
            if (ffmpeg.avformat_open_input(&format, path, null, null) < 0)
                return RecordingDetails.Unavailable("The file could not be opened.");

            if (ffmpeg.avformat_find_stream_info(format, null) < 0)
                return RecordingDetails.Unavailable("The file has no readable streams.");

            var index = ffmpeg.av_find_best_stream(
                format, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, null, 0);

            if (index < 0) return RecordingDetails.Unavailable("The file has no video.");

            var stream = format->streams[index];
            var par = stream->codecpar;

            // AV_NOPTS_VALUE means the header does not say. A recording cut
            // short by a crash has no trailer and lands here, and reporting
            // zero would claim it is empty when it is merely unfinished.
            TimeSpan? duration = format->duration == ffmpeg.AV_NOPTS_VALUE
                ? null
                : TimeSpan.FromSeconds((double)format->duration / ffmpeg.AV_TIME_BASE);

            return new RecordingDetails(
                duration,
                par->width,
                par->height,
                ffmpeg.avcodec_get_name(par->codec_id));
        }
        catch (Exception ex)
        {
            return RecordingDetails.Unavailable(ex.Message);
        }
        finally
        {
            if (format is not null) ffmpeg.avformat_close_input(&format);
        }
    }

    /// <summary>
    /// Decodes one frame for a thumbnail.
    /// </summary>
    /// <param name="atSeconds">
    /// How far in to take it. Not the first frame: a recording usually opens
    /// on a lock screen or a black device, and a wall of identical black
    /// thumbnails tells the user nothing about which file is which.
    /// </param>
    /// <returns>A BGRA frame, or null when the file could not be read.</returns>
    public static DecodedFrame? ReadThumbnail(string path, double atSeconds = 1.0)
    {
        if (!IsSupported || !File.Exists(path)) return null;

        AVFormatContext* format = null;
        AVCodecContext* decoder = null;
        AVFrame* frame = null;
        AVPacket* packet = null;

        try
        {
            if (ffmpeg.avformat_open_input(&format, path, null, null) < 0) return null;
            if (ffmpeg.avformat_find_stream_info(format, null) < 0) return null;

            var index = ffmpeg.av_find_best_stream(
                format, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, null, 0);

            if (index < 0) return null;

            var stream = format->streams[index];
            var codec = ffmpeg.avcodec_find_decoder(stream->codecpar->codec_id);
            if (codec is null) return null;

            decoder = ffmpeg.avcodec_alloc_context3(codec);
            if (decoder is null) return null;

            if (ffmpeg.avcodec_parameters_to_context(decoder, stream->codecpar) < 0) return null;
            if (ffmpeg.avcodec_open2(decoder, codec, null) < 0) return null;

            // Seeking lands on the nearest key frame before the target, which
            // is what we want — decoding forward from anywhere else produces a
            // frame built on references we never fed it.
            var target = (long)(atSeconds / ffmpeg.av_q2d(stream->time_base));
            if (ffmpeg.av_seek_frame(format, index, target, ffmpeg.AVSEEK_FLAG_BACKWARD) < 0)
            {
                // A recording shorter than the target, which is ordinary.
                // Start from the beginning rather than giving up.
                ffmpeg.av_seek_frame(format, index, 0, ffmpeg.AVSEEK_FLAG_BACKWARD);
            }

            frame = ffmpeg.av_frame_alloc();
            packet = ffmpeg.av_packet_alloc();
            if (frame is null || packet is null) return null;

            // Decoded forward from the key frame to the moment actually asked
            // for, rather than stopping at the first frame that comes out.
            //
            // Seeking only ever lands on a key frame at or before the target,
            // and this writes one every two seconds — so asking for 1.5s and
            // taking what the decoder first produced returned frame zero,
            // which is precisely the lock-screen-black-rectangle the offset
            // exists to skip past. Measured, not theorised: a thumbnail of a
            // recording whose colour ramps over time came back the colour of
            // its first frame.
            DecodedFrame? best = null;

            // Bounded. A file whose video stream is present but undecodable
            // would otherwise read to the end looking for a frame it will
            // never get, once per gallery row.
            for (var attempts = 0; attempts < 512; attempts++)
            {
                if (ffmpeg.av_read_frame(format, packet) < 0) break;

                if (packet->stream_index != index) { ffmpeg.av_packet_unref(packet); continue; }

                var sent = ffmpeg.avcodec_send_packet(decoder, packet);
                ffmpeg.av_packet_unref(packet);

                if (sent < 0) continue;
                if (ffmpeg.avcodec_receive_frame(decoder, frame) != 0) continue;

                // Kept as we go, so a recording shorter than the target still
                // yields its last frame instead of nothing.
                best = ToBgra(frame) ?? best;

                var timestamp = frame->best_effort_timestamp == ffmpeg.AV_NOPTS_VALUE
                    ? frame->pts
                    : frame->best_effort_timestamp;

                if (timestamp != ffmpeg.AV_NOPTS_VALUE && timestamp >= target) break;
            }

            return best;
        }
        catch
        {
            // A thumbnail is decoration. Nothing here is worth interrupting
            // someone looking through their recordings.
            return null;
        }
        finally
        {
            if (frame is not null) ffmpeg.av_frame_free(&frame);
            if (packet is not null) ffmpeg.av_packet_free(&packet);
            if (decoder is not null) ffmpeg.avcodec_free_context(&decoder);
            if (format is not null) ffmpeg.avformat_close_input(&format);
        }
    }

    /// <summary>
    /// Turns a decoded frame into the packed form the UI can draw.
    /// </summary>
    /// <remarks>
    /// The same managed converter the live path uses, so a thumbnail and the
    /// mirror it came from are the same colours — and so this needs no swscale
    /// either.
    /// </remarks>
    private static DecodedFrame? ToBgra(AVFrame* frame)
    {
        if (frame->width <= 0 || frame->height <= 0) return null;
        if (!ManagedPixelConverter.Supports((AVPixelFormat)frame->format)) return null;

        var stride = frame->width * 4;
        var data = new byte[stride * frame->height];

        using var converter = new ManagedPixelConverter();
        if (!converter.TryConvert(frame, data, stride)) return null;

        return new DecodedFrame(
            frame->width, frame->height, stride, FramePixelFormat.Bgra32, data, 0);
    }
}
