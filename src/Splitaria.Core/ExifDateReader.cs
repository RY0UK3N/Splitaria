using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;

namespace Splitaria.Core;

/// <summary>
/// Lê a data de captura no começo de fotos JPEG, HEIC e TIFF embutido, sem abrir a imagem nem precisar de extensões do Windows.
/// </summary>
internal static class ExifDateReader
{
    private const int ChunkSize = 64 * 1024;
    private const int MaximumJpegSearch = 128 * 1024;
    private const int MaximumSearch = 1024 * 1024;
    private const ushort ExifFolderTag = 0x8769;
    private const ushort OriginalDateTag = 0x9003;
    private const ushort DigitizedDateTag = 0x9004;
    private static readonly byte[] Marker = "Exif\0\0"u8.ToArray();

    public static DateTime? Read(Stream stream)
    {
        var buffer = new byte[ChunkSize];
        var length = 0;
        while (true)
        {
            var read = stream.ReadAtLeast(buffer.AsSpan(length), buffer.Length - length, throwOnEndOfStream: false);
            length += read;
            if (Find(buffer.AsSpan(0, length)) is { } date) return date;
            var isJpeg = length > 2 && buffer[0] == 0xFF && buffer[1] == 0xD8;
            if (length < buffer.Length || length >= (isJpeg ? MaximumJpegSearch : MaximumSearch)) return null;
            Array.Resize(ref buffer, buffer.Length * 2);
        }
    }

    private static DateTime? Find(ReadOnlySpan<byte> data)
    {
        while (data.IndexOf(Marker) is var index and >= 0)
        {
            data = data[(index + Marker.Length)..];
            if (ReadDate(data) is { } date) return date;
        }
        return null;
    }

    private static DateTime? ReadDate(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8) return null;
        var isLittleEndian = tiff[0] == 'I' && tiff[1] == 'I';
        if (!isLittleEndian && !(tiff[0] == 'M' && tiff[1] == 'M') || Number16(tiff[2..], isLittleEndian) != 42) return null;
        if (FindValue(tiff, Number32(tiff[4..], isLittleEndian), ExifFolderTag, isLittleEndian) is not { } folder) return null;
        return ReadText(tiff, FindValue(tiff, folder, OriginalDateTag, isLittleEndian)) ?? ReadText(tiff, FindValue(tiff, folder, DigitizedDateTag, isLittleEndian));
    }

    /// <summary>Procura uma etiqueta e devolve o valor dela, que nas datas é a posição do texto.</summary>
    private static uint? FindValue(ReadOnlySpan<byte> tiff, uint folder, ushort tag, bool isLittleEndian)
    {
        if (folder + 2L > tiff.Length) return null;
        var entries = tiff[(int)folder..];
        var count = Number16(entries, isLittleEndian);
        for (var index = 0; index < count && 2 + (index + 1) * 12 <= entries.Length; index++)
        {
            var entry = entries.Slice(2 + index * 12, 12);
            if (Number16(entry, isLittleEndian) == tag) return Number32(entry[8..], isLittleEndian);
        }
        return null;
    }

    private static DateTime? ReadText(ReadOnlySpan<byte> tiff, uint? position)
    {
        const int dateLength = 19;
        if (position is not { } start || start + (long)dateLength > tiff.Length) return null;
        return DateTime.TryParseExact(Encoding.ASCII.GetString(tiff.Slice((int)start, dateLength)), "yyyy:MM:dd HH:mm:ss",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
    }

    private static ushort Number16(ReadOnlySpan<byte> data, bool isLittleEndian) =>
        isLittleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(data) : BinaryPrimitives.ReadUInt16BigEndian(data);

    private static uint Number32(ReadOnlySpan<byte> data, bool isLittleEndian) =>
        isLittleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(data) : BinaryPrimitives.ReadUInt32BigEndian(data);
}
