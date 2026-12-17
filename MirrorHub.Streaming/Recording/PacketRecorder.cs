using FFmpeg.AutoGen;
using MirrorHub.Streaming.Protocol;

namespace MirrorHub.Streaming.Recording;

/// <summary>
/// Writes the device's own encoded video to an MP4, without re-encoding it.
/// </summary>
/// <remarks>
/// <para>
/// The plan said "FFmpeg encode". Remuxing is strictly better here and is what
/// scrcpy itself does for <c>--record</c>: the phone has already produced
/// H.264, so decoding it and encoding it again would cost a core per device
/// and lose quality for nothing. The packets we hand to the decoder are
/// written to the container unchanged.
/// </para>
/// <para>
/// It is also the only option available. scrcpy's bundled FFmpeg is
/// decode-only — there is no H.264 encoder in it at all, on any platform —
/// while the MP4 and Matroska muxers are present. Anything that genuinely
/// needs an encoder, such as compositing several devices into one file, needs
/// a different FFmpeg build first.
/// </para>
/// </remarks>
public sealed unsafe class PacketRecorder : IPacketSink
{
    private AVFormatContext* _format;
    private AVStream* _stream;
    private AVPacket* _packet;

    private long _firstPts = -1;
    private bool _started;
    private bool _disposed;

    /// <summary>Where this segment is being written.</summary>
    public string Path { get; }

    /// <summary>Packets written so far. Zero means nothing playable yet.</summary>
    public long PacketsWritten { get; private set; }

    /// <summary>Duration covered so far, from the packet timestamps.</summary>
    public TimeSpan Duration { get; private set; }

    /// <summary>scrcpy timestamps packets in microseconds.</summary>
    private static readonly AVRational ScrcpyTimeBase = new() { num = 1, den = 1_000_000 };

    /// <summary>
    /// The time base the muxer settled on, read back after the header is
    /// written.
    /// </summary>
    /// <remarks>
    /// Not the one we asked for. <c>avformat_write_header</c> replaces
    /// <c>stream->time_base</c> with whatever the container wants — MP4 picks
    /// its own — so timestamps written afterwards must be rescaled into it.
    /// Writing microseconds into a stream that is now counting in 1/90000
    /// produces a file that parses as MP4 and then fails to open.
    /// </remarks>
    private AVRational _muxerTimeBase;

    /// <summary>Last timestamp written, to keep the sequence increasing.</summary>
    private long _lastPts = long.MinValue;

    public PacketRecorder(string path) => Path = path;

    /// <summary>
    /// Opens the file and declares the video stream.
    /// </summary>
    /// <param name="codecId">The scrcpy FourCC from the stream header.</param>
    /// <param name="extradata">
    /// The config packet (SPS/PPS). Required: without it the file has no
    /// parameter sets and no player can decode it, even though every frame is
    /// present.
    /// </param>
    public bool Start(uint codecId, int width, int height, ReadOnlySpan<byte> extradata)
    {
        if (_started) return true;

        var avCodecId = codecId switch
        {
            ScrcpyProtocol.CodecH264 => AVCodecID.AV_CODEC_ID_H264,
            ScrcpyProtocol.CodecH265 => AVCodecID.AV_CODEC_ID_HEVC,
            ScrcpyProtocol.CodecAv1  => AVCodecID.AV_CODEC_ID_AV1,
            _                        => AVCodecID.AV_CODEC_ID_NONE,
        };

        if (avCodecId == AVCodecID.AV_CODEC_ID_NONE) return false;

        fixed (AVFormatContext** format = &_format)
        {
            if (ffmpeg.avformat_alloc_output_context2(format, null, "mp4", Path) < 0) return false;
        }

        _stream = ffmpeg.avformat_new_stream(_format, null);
        if (_stream is null) { Cleanup(); return false; }

        var par = _stream->codecpar;
        par->codec_type = AVMediaType.AVMEDIA_TYPE_VIDEO;
        par->codec_id = avCodecId;
        par->width = width;
        par->height = height;

        if (!extradata.IsEmpty)
        {
            // av_malloc, not a managed array: avformat takes ownership and
            // frees it with av_free when the context goes.
            par->extradata = (byte*)ffmpeg.av_malloc((ulong)extradata.Length + ffmpeg.AV_INPUT_BUFFER_PADDING_SIZE);
            if (par->extradata is null) { Cleanup(); return false; }

            extradata.CopyTo(new Span<byte>(par->extradata, extradata.Length));
            new Span<byte>(par->extradata + extradata.Length, (int)ffmpeg.AV_INPUT_BUFFER_PADDING_SIZE).Clear();
            par->extradata_size = extradata.Length;
        }

        _stream->time_base = ScrcpyTimeBase;

        if ((_format->oformat->flags & ffmpeg.AVFMT_NOFILE) == 0)
        {
            // _format is already an unmanaged pointer, so its field is not
            // something `fixed` may pin again.
            AVIOContext* pb = null;
            if (ffmpeg.avio_open(&pb, Path, ffmpeg.AVIO_FLAG_WRITE) < 0) { Cleanup(); return false; }
            _format->pb = pb;
        }

        if (ffmpeg.avformat_write_header(_format, null) < 0) { Cleanup(); return false; }

        // Read back, do not assume: the muxer has just overwritten it.
        _muxerTimeBase = _stream->time_base;

        _packet = ffmpeg.av_packet_alloc();
        if (_packet is null) { Cleanup(); return false; }

        _started = true;
        return true;
    }

    /// <summary>
    /// Writes one encoded packet.
    /// </summary>
    /// <remarks>
    /// Config packets are skipped: their contents are already the stream's
    /// extradata, and writing them again as frames confuses players that take
    /// the parameter sets from the container.
    /// </remarks>
    public void Write(VideoPacket packet)
    {
        if (!_started || _disposed || packet.IsConfig || packet.Data.Length == 0) return;

        // Rebase to zero. The device's clock starts wherever it happens to be,
        // and a file whose first frame is at t=4days makes players seek to the
        // end or show nothing at all.
        if (_firstPts < 0) _firstPts = packet.Pts;

        var pts = ffmpeg.av_rescale_q(packet.Pts - _firstPts, ScrcpyTimeBase, _muxerTimeBase);

        // MP4 requires strictly increasing decode timestamps, and a device that
        // stalls can repeat one. Nudging by a tick keeps the file valid at a
        // cost of a fraction of a frame, where dropping the packet would lose
        // picture.
        if (pts <= _lastPts) pts = _lastPts + 1;
        _lastPts = pts;

        fixed (byte* data = packet.Data)
        {
            _packet->data = data;
            _packet->size = packet.Data.Length;
            _packet->stream_index = _stream->index;
            _packet->pts = pts;
            _packet->dts = pts;
            _packet->duration = 0;
            _packet->flags = packet.IsKeyFrame ? ffmpeg.AV_PKT_FLAG_KEY : 0;

            // Interleaved, so the muxer orders by timestamp rather than trusting
            // arrival order.
            if (ffmpeg.av_interleaved_write_frame(_format, _packet) >= 0)
            {
                PacketsWritten++;

                var micros = ffmpeg.av_rescale_q(pts, _muxerTimeBase, ScrcpyTimeBase);
                Duration = TimeSpan.FromTicks(micros * (TimeSpan.TicksPerSecond / 1_000_000));
            }
        }
    }

    /// <summary>
    /// Finishes the file.
    /// </summary>
    /// <remarks>
    /// Writing the trailer is what puts the MP4 index in place. Skip it — by
    /// crashing, or by just deleting the object — and the file has every byte
    /// of video in it and will not open in anything.
    /// </remarks>
    public void Stop()
    {
        if (!_started || _disposed) return;

        // Only if something was written: an empty MP4 with a trailer is a valid
        // file containing nothing, which is a worse answer than no file.
        if (PacketsWritten > 0) ffmpeg.av_write_trailer(_format);

        Cleanup();
        _started = false;
    }

    private void Cleanup()
    {
        if (_packet is not null)
        {
            fixed (AVPacket** packet = &_packet) ffmpeg.av_packet_free(packet);
        }

        if (_format is not null)
        {
            if (_format->pb is not null && (_format->oformat->flags & ffmpeg.AVFMT_NOFILE) == 0)
                ffmpeg.avio_closep(&_format->pb);

            ffmpeg.avformat_free_context(_format);
            _format = null;
        }

        _stream = null;
    }

    public void Dispose()
    {
        if (_disposed) return;

        Stop();
        _disposed = true;
    }
}
