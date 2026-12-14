internal static class SilentPlaybackSample
{
    public static void Write(string path)
    {
        // Twelve seconds of silent, mono PCM. Exercise the packaged native player without a server.
        using (var file = new BinaryWriter(File.Create(path)))
        {
            const int bytes = 192000;
            file.Write("RIFF"u8);
            file.Write(36 + bytes);
            file.Write("WAVEfmt "u8);
            file.Write(16);
            file.Write((short)1);
            file.Write((short)1);
            file.Write(8000);
            file.Write(16000);
            file.Write((short)2);
            file.Write((short)16);
            file.Write("data"u8);
            file.Write(bytes);
            file.Write(new byte[bytes]);
        }
    }

    // Planar 4:2:0 at ten frames per second, alternating solid colors every half second.
    internal static void WriteFrames(string path)
    {
        using var file = File.Create(path);
        file.Write("YUV4MPEG2 W160 H90 F10:1 Ip A1:1 C420jpeg\n"u8);
        const int area = 160 * 90;
        var frame = new byte[area * 3 / 2];
        for (var i = 0; i < 240; i++)
        {
            var red = i % 10 < 5;
            Array.Fill(frame, (byte)(red ? 81 : 145), 0, area);
            Array.Fill(frame, (byte)(red ? 90 : 54), area, area / 4);
            Array.Fill(frame, (byte)(red ? 240 : 34), area + area / 4, area / 4);
            file.Write("FRAME\n"u8);
            file.Write(frame);
        }
    }
}
