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
}
