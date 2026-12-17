namespace MirrorHub.Streaming.Frames;

public enum FramePixelFormat
{
    Bgra32,
    Rgba32,
    I420,
    Nv12,
}

public sealed class DecodedFrame
{
    public int Width { get; }
    public int Height { get; }
    public int Stride { get; }
    public FramePixelFormat Format { get; }
    public byte[] Data { get; }
    public long Pts { get; }
    public DateTime Timestamp { get; }

    public DecodedFrame(
        int width,
        int height,
        int stride,
        FramePixelFormat format,
        byte[] data,
        long pts,
        DateTime? timestamp = null)
    {
        Width = width;
        Height = height;
        Stride = stride;
        Format = format;
        Data = data;
        Pts = pts;
        Timestamp = timestamp ?? DateTime.UtcNow;
    }
}
