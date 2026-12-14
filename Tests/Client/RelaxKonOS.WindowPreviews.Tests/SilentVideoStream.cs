using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SkiaSharp;

internal sealed class SilentVideoStream : IAsyncDisposable
{
    private readonly WebApplication _host;
    private int _ranges;
    public int RangeRequests => Volatile.Read(ref _ranges);
    public string Url => _host.Urls.Single() + "/sample.avi";

    public SilentVideoStream()
    {
        var bytes = CreateAvi();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _host = builder.Build();
        _host.MapGet("/sample.avi", (HttpContext request) =>
        {
            if (request.Request.Headers.ContainsKey("Range")) Interlocked.Increment(ref _ranges);
            return Results.File(bytes, "video/x-msvideo", enableRangeProcessing: true);
        });
    }

    public Task StartAsync() => _host.StartAsync();
    public ValueTask DisposeAsync() => _host.DisposeAsync();

    // One indexed MJPEG stream, no audio. The second half is blue to distinguish a seek from normal playback.
    private static byte[] CreateAvi()
    {
        const int width = 320, height = 180, fps = 10, count = 240;
        static byte[] Frame(SKColor color)
        {
            using var bitmap = new SKBitmap(width, height);
            bitmap.Erase(color);
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
            return encoded.ToArray();
        }
        var red = Frame(SKColors.Red);
        var green = Frame(SKColors.Lime);
        var blue = Frame(SKColors.Blue);
        var max = Math.Max(red.Length, Math.Max(green.Length, blue.Length));
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        void Words(params int[] values)
        {
            foreach (var value in values) writer.Write(value);
        }
        void Chunk(string tag, Action content)
        {
            writer.Write(tag.ToCharArray());
            var sizeOffset = data.Position;
            writer.Write(0);
            content();
            var end = data.Position;
            data.Position = sizeOffset;
            writer.Write(checked((int)(end - sizeOffset - 4)));
            data.Position = end;
            if ((end & 1) != 0) writer.Write((byte)0);
        }

        Chunk("RIFF", () =>
        {
            writer.Write("AVI "u8);
            Chunk("LIST", () =>
            {
                writer.Write("hdrl"u8);
                Chunk("avih", () => Words(1000000 / fps, max * fps, 0, 0x10, count, 0, 1, max, width, height, 0, 0, 0, 0));
                Chunk("LIST", () =>
                {
                    writer.Write("strl"u8);
                    Chunk("strh", () =>
                    {
                        writer.Write("vidsMJPG"u8);
                        Words(0, 0, 0, 1, fps, 0, count, max, -1, 0, 0, width | height << 16);
                    });
                    Chunk("strf", () =>
                    {
                        Words(40, width, height, 1 | 24 << 16);
                        writer.Write("MJPG"u8);
                        Words(width * height * 3, 0, 0, 0, 0);
                    });
                });
            });
            var index = new List<(int Offset, int Size)>();
            Chunk("LIST", () =>
            {
                var start = data.Position;
                writer.Write("movi"u8);
                for (var i = 0; i < count; i++)
                {
                    var frame = i >= count / 2 ? blue : i % fps < fps / 2 ? red : green;
                    index.Add(((int)(data.Position - start), frame.Length));
                    Chunk("00dc", () => writer.Write(frame));
                }
            });
            Chunk("idx1", () =>
            {
                foreach (var (offset, size) in index)
                {
                    writer.Write("00dc"u8);
                    Words(0x10, offset, size);
                }
            });
        });
        return data.ToArray();
    }
}
