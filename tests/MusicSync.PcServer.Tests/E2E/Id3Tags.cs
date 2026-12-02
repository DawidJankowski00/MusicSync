using System.Text;

namespace MusicSync.PcServer.Tests.E2E;

/// <summary>
/// Minimalny odczyt i zapis znaczników ID3v2.3/ID3v2.4 (ramki tekstowe T***) na potrzeby testów:
/// sprawdza, że MP3 pobrany z serwera ma tytuł i wykonawcę, bez zewnętrznej biblioteki tagów.
/// </summary>
internal static class Id3Tags
{
    /// <summary>Ramki tekstowe (np. TIT2 - tytuł, TPE1 - wykonawca) z nagłówka ID3v2 albo null, gdy go nie ma.</summary>
    public static IReadOnlyDictionary<string, string>? ReadTextFrames(byte[] file)
    {
        if (file.Length < 10 || file[0] != 'I' || file[1] != 'D' || file[2] != '3')
        {
            return null;
        }

        var major = file[3];
        if (major is not (3 or 4))
        {
            return null;
        }

        var flags = file[5];
        var tagEnd = Math.Min(file.Length, 10 + SyncSafe(file, 6));
        var position = 10;

        if ((flags & 0x40) != 0)
        {
            // Nagłówek rozszerzony: w v2.4 rozmiar obejmuje sam siebie (syncsafe), w v2.3 - bez 4 bajtów rozmiaru.
            position += major == 4 ? SyncSafe(file, position) : 4 + BigEndian(file, position);
        }

        var frames = new Dictionary<string, string>(StringComparer.Ordinal);
        while (position + 10 <= tagEnd && file[position] != 0)
        {
            var id = Encoding.ASCII.GetString(file, position, 4);
            var size = major == 4 ? SyncSafe(file, position + 4) : BigEndian(file, position + 4);
            var dataStart = position + 10;
            if (size <= 0 || dataStart + size > tagEnd)
            {
                break;
            }

            if (id[0] == 'T' && id != "TXXX")
            {
                frames[id] = DecodeText(file.AsSpan(dataStart, size));
            }

            position = dataStart + size;
        }

        return frames;
    }

    /// <summary>MP3 z tagiem ID3v2.4 (TIT2, TPE1, TALB w UTF-8) i jedną ramką ciszy MPEG-1 Layer III.</summary>
    public static byte[] CreateTaggedMp3(string title, string artist, string album)
    {
        using var frames = new MemoryStream();
        WriteTextFrame(frames, "TIT2", title);
        WriteTextFrame(frames, "TPE1", artist);
        WriteTextFrame(frames, "TALB", album);

        using var file = new MemoryStream();
        file.Write("ID3"u8);
        file.WriteByte(4);
        file.WriteByte(0);
        file.WriteByte(0);
        file.Write(ToSyncSafe((int)frames.Length));
        frames.WriteTo(file);

        // 128 kb/s, 44,1 kHz, stereo: ramka ma 417 bajtów (4 bajty nagłówka + 413 bajtów danych).
        file.Write([0xFF, 0xFB, 0x90, 0x00]);
        file.Write(new byte[413]);
        return file.ToArray();
    }

    private static void WriteTextFrame(Stream stream, string id, string value)
    {
        var text = Encoding.UTF8.GetBytes(value);
        stream.Write(Encoding.ASCII.GetBytes(id));
        stream.Write(ToSyncSafe(text.Length + 1));
        stream.WriteByte(0);
        stream.WriteByte(0);
        stream.WriteByte(3); // UTF-8
        stream.Write(text);
    }

    private static string DecodeText(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return string.Empty;
        }

        var encoding = data[0] switch
        {
            0 => Encoding.Latin1,
            1 => Encoding.Unicode, // UTF-16 z BOM - GetString niżej pomija BOM przez Trim
            2 => Encoding.BigEndianUnicode,
            _ => Encoding.UTF8
        };

        var payload = data[1..];
        if (data[0] == 1 && payload.Length >= 2 && payload[0] == 0xFE && payload[1] == 0xFF)
        {
            encoding = Encoding.BigEndianUnicode;
        }

        // Wiele wartości (v2.4) jest rozdzielonych znakiem NUL - pierwsza wystarcza do sprawdzenia.
        var text = encoding.GetString(payload).TrimStart('﻿', '￾');
        var nul = text.IndexOf('\0');
        return nul >= 0 ? text[..nul] : text;
    }

    private static int SyncSafe(byte[] data, int offset) =>
        (data[offset] & 0x7F) << 21 | (data[offset + 1] & 0x7F) << 14 | (data[offset + 2] & 0x7F) << 7 | (data[offset + 3] & 0x7F);

    private static int BigEndian(byte[] data, int offset) =>
        data[offset] << 24 | data[offset + 1] << 16 | data[offset + 2] << 8 | data[offset + 3];

    private static byte[] ToSyncSafe(int value) =>
        [(byte)((value >> 21) & 0x7F), (byte)((value >> 14) & 0x7F), (byte)((value >> 7) & 0x7F), (byte)(value & 0x7F)];
}
