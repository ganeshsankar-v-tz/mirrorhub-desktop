using FFmpeg.AutoGen;
using MirrorHub.Streaming.Decoder;

namespace MirrorHub.Streaming.Recording;

/// <summary>
/// Encodes the composed picture into one MP4.
/// </summary>
/// <remarks>
/// <para>
/// The opposite of <see cref="PacketRecorder"/> and for the opposite reason.
/// Recording one device remuxes the packets the phone already produced, which
/// costs nothing and loses nothing. There is no such shortcut here: the
/// combined picture does not exist on any device, so it has to be encoded —
/// and that needs an H.264 encoder, which the compact FFmpeg bundled with
/// scrcpy does not have. <see cref="FFmpegProbe"/> answers whether this build
/// can, and <see cref="IsSupported"/> is the check to make before offering the
/// feature.
/// </para>
/// <para>
/// A fixed frame rate, written at a fixed size, both chosen once. Devices
/// deliver frames when they feel like it and rotate mid-recording; a file
/// whose dimensions or rate change partway through is not one players handle.
/// </para>
/// </remarks>
public sealed unsafe class CombinedRecorder : IDisposable
{
    private AVFormatContext* _format;
    private AVStream* _stream;
    private AVCodecContext* _encoder;
    private AVFrame* _frame;
    private AVPacket* _packet;

    private AVRational _muxerTimeBase;
    private long _nextPts;
    private bool _started;
    private bool _disposed;

    /// <summary>Where the file is being written.</summary>
    public string Path { get; }

    /// <summary>Frames encoded so far. Zero means nothing playable yet.</summary>
    public long FramesWritten { get; private set; }

    /// <summary>The encoder in use, once started.</summary>
    public string? EncoderName { get; private set; }

    /// <summary>Why the recording could not start, or null.</summary>
    public string? Problem { get; private set; }

    public int Width { get; private set; }
    public int Height { get; private set; }
    public int FrameRate { get; private set; }

    public CombinedRecorder(string path) => Path = path;

    /// <summary>
    /// Whether this build can record a combined video at all.
    /// </summary>
    /// <remarks>
    /// Checked before the button is offered rather than after it is pressed.
    /// A control that is present everywhere and silently produces nothing on
    /// some builds is worse than one that is absent with a reason.
    /// </remarks>
    public static bool IsSupported => FFmpegProbe.Current.CanRecordCombined;

    /// <summary>
    /// Opens the file and the encoder.
    /// </summary>
    /// <param name="frameRate">
    /// Frames per second written to the file. The composer is driven at this
    /// rate and repeats the last picture when a device has not sent one,
    /// because a variable rate here would need every tile's timeline
    /// reconciled and gains nothing a viewer would notice.
    /// </param>
    public bool Start(int width, int height, int frameRate = 30, int bitRate = 8_000_000)
    {
        if (_started) return true;

        if ((width & 1) != 0 || (height & 1) != 0)
        {
            Problem = $"The picture is {width}x{height}; 4:2:0 needs even dimensions.";
            return false;
        }

        var encoderName = FFmpegProbe.Current.H264Encoder;
        if (encoderName is null)
        {
            Problem = "This build has no H.264 encoder, so several devices cannot be "
                    + "combined into one video. Recording each device separately is unaffected.";
            return false;
        }

        Width = width;
        Height = height;
        FrameRate = frameRate;

        var codec = ffmpeg.avcodec_find_encoder_by_name(encoderName);
        if (codec is null) { Problem = $"Encoder '{encoderName}' disappeared between the probe and now."; return false; }

        fixed (AVFormatContext** format = &_format)
        {
            if (ffmpeg.avformat_alloc_output_context2(format, null, "mp4", Path) < 0)
            {
                Problem = $"Could not open {Path} for writing.";
                return false;
            }
        }

        _encoder = ffmpeg.avcodec_alloc_context3(codec);
        if (_encoder is null) { Fail("Could not allocate the encoder."); return false; }

        _encoder->width = width;
        _encoder->height = height;
        _encoder->pix_fmt = AVPixelFormat.AV_PIX_FMT_YUV420P;
        _encoder->bit_rate = bitRate;

        // Milliseconds, so a frame's timestamp is just its wall-clock offset
        // and no accumulating rational arithmetic is needed to place it.
        _encoder->time_base = new AVRational { num = 1, den = 1000 };
        _encoder->framerate = new AVRational { num = frameRate, den = 1 };

        // A key frame every two seconds. Long enough not to cost much, short
        // enough that seeking in the result is not miserable.
        _encoder->gop_size = frameRate * 2;
        _encoder->max_b_frames = 0;

        // Limited range BT.709, matching what BgraToYuv produces. Declared
        // rather than left unset: a player that guesses differently shows a
        // washed-out or crushed picture, and they do guess.
        _encoder->color_range = AVColorRange.AVCOL_RANGE_MPEG;
        _encoder->colorspace = AVColorSpace.AVCOL_SPC_BT709;
        _encoder->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709;
        _encoder->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_BT709;

        // MP4 keeps the parameter sets in the container rather than in the
        // stream. Without this flag they are written inline and some players
        // find no codec configuration at all.
        if ((_format->oformat->flags & ffmpeg.AVFMT_GLOBALHEADER) != 0)
            _encoder->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;

        if (ffmpeg.avcodec_open2(_encoder, codec, null) < 0)
        {
            Fail($"Encoder '{encoderName}' refused {width}x{height}.");
            return false;
        }

        _stream = ffmpeg.avformat_new_stream(_format, null);
        if (_stream is null) { Fail("Could not create the video stream."); return false; }

        if (ffmpeg.avcodec_parameters_from_context(_stream->codecpar, _encoder) < 0)
        {
            Fail("Could not describe the stream to the muxer.");
            return false;
        }

        _stream->time_base = _encoder->time_base;

        if ((_format->oformat->flags & ffmpeg.AVFMT_NOFILE) == 0)
        {
            AVIOContext* pb = null;
            if (ffmpeg.avio_open(&pb, Path, ffmpeg.AVIO_FLAG_WRITE) < 0)
            {
                Fail($"Could not create {Path}.");
                return false;
            }
            _format->pb = pb;
        }

        if (ffmpeg.avformat_write_header(_format, null) < 0)
        {
            Fail("Could not write the MP4 header.");
            return false;
        }

        // Read back rather than assume. avformat_write_header replaces
        // stream->time_base with whatever the container chose — the same trap
        // PacketRecorder documents, and it produces a file that parses and
        // then refuses to play.
        _muxerTimeBase = _stream->time_base;

        _frame = ffmpeg.av_frame_alloc();
        _packet = ffmpeg.av_packet_alloc();
        if (_frame is null || _packet is null) { Fail("Could not allocate the frame buffers."); return false; }

        _frame->format = (int)AVPixelFormat.AV_PIX_FMT_YUV420P;
        _frame->width = width;
        _frame->height = height;

        if (ffmpeg.av_frame_get_buffer(_frame, 0) < 0) { Fail("Could not allocate the picture."); return false; }

        EncoderName = encoderName;
        _started = true;
        return true;
    }

    /// <summary>
    /// Encodes one composed picture.
    /// </summary>
    /// <param name="canvas">BGRA32, <paramref name="stride"/> bytes per row.</param>
    /// <param name="timestamp">
    /// Milliseconds since the recording began. Used as given rather than
    /// counted, so a dropped or late composition lands where it actually
    /// happened instead of shortening the file.
    /// </param>
    public bool Write(ReadOnlySpan<byte> canvas, int stride, long timestamp)
    {
        if (!_started || _disposed) return false;
        if (canvas.Length < stride * Height) return false;

        // The frame's buffer may be shared with the encoder from the previous
        // call. Writing into it then would corrupt a picture still being
        // compressed.
        if (ffmpeg.av_frame_make_writable(_frame) < 0) return false;

        BgraToYuv.ConvertBgraToI420(
            canvas, stride,
            Width, Height,
            new Span<byte>(_frame->data[0], _frame->linesize[0] * Height), _frame->linesize[0],
            new Span<byte>(_frame->data[1], _frame->linesize[1] * (Height / 2)), _frame->linesize[1],
            new Span<byte>(_frame->data[2], _frame->linesize[2] * (Height / 2)), _frame->linesize[2],
            RgbToYuvCoefficients.Bt709Limited);

        // Strictly increasing, as the muxer requires. A composition that
        // arrives late enough to share a millisecond with the last one is
        // nudged rather than dropped — losing a frame is worse than a
        // millisecond of drift.
        if (timestamp <= _nextPts) timestamp = _nextPts + 1;
        _nextPts = timestamp;
        _frame->pts = timestamp;

        if (ffmpeg.avcodec_send_frame(_encoder, _frame) < 0) return false;

        Drain();
        return true;
    }

    /// <summary>
    /// Takes whatever the encoder has finished and writes it.
    /// </summary>
    /// <remarks>
    /// An encoder holds frames back — it is deciding how to compress them
    /// against their neighbours — so one frame in is not one packet out, and
    /// a loop is the only correct shape.
    /// </remarks>
    private void Drain()
    {
        while (true)
        {
            var result = ffmpeg.avcodec_receive_packet(_encoder, _packet);

            if (result == ffmpeg.AVERROR(ffmpeg.EAGAIN) || result == ffmpeg.AVERROR_EOF) return;
            if (result < 0) return;

            ffmpeg.av_packet_rescale_ts(_packet, _encoder->time_base, _muxerTimeBase);
            _packet->stream_index = _stream->index;

            if (ffmpeg.av_interleaved_write_frame(_format, _packet) >= 0) FramesWritten++;

            ffmpeg.av_packet_unref(_packet);
        }
    }

    /// <summary>
    /// Finishes the file.
    /// </summary>
    /// <remarks>
    /// Two things have to happen and both are easy to miss. The encoder is
    /// flushed with a null frame, or the last second or two of held-back
    /// frames never reach the file. Then the trailer is written, which is what
    /// puts the MP4 index in place — without it the file holds every byte of
    /// video and no player will open it.
    /// </remarks>
    public void Stop()
    {
        if (!_started || _disposed) return;

        if (ffmpeg.avcodec_send_frame(_encoder, null) >= 0) Drain();

        ffmpeg.av_write_trailer(_format);
        _started = false;
    }

    private void Fail(string problem)
    {
        Problem = problem;
        Cleanup();
    }

    private void Cleanup()
    {
        if (_frame is not null) fixed (AVFrame** frame = &_frame) ffmpeg.av_frame_free(frame);
        if (_packet is not null) fixed (AVPacket** packet = &_packet) ffmpeg.av_packet_free(packet);
        if (_encoder is not null) fixed (AVCodecContext** encoder = &_encoder) ffmpeg.avcodec_free_context(encoder);

        if (_format is not null)
        {
            if (_format->pb is not null && (_format->oformat->flags & ffmpeg.AVFMT_NOFILE) == 0)
                ffmpeg.avio_closep(&_format->pb);

            ffmpeg.avformat_free_context(_format);
            _format = null;
        }

        _stream = null;
        _started = false;
    }

    public void Dispose()
    {
        if (_disposed) return;

        Stop();
        Cleanup();
        _disposed = true;
    }
}
