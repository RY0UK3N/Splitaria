using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;

namespace Splitaria.Core;

/// <summary>Lê a data de gravação e a duração de vídeos MP4, MOV, M4V e 3GP, sem decodificar o vídeo.</summary>
public static class VideoDateReader
{
    private const string AppleCreationKey = "com.apple.quicktime.creationdate";
    private const int MaximumMetadataSize = 1024 * 1024;
    private static readonly DateTime MovieEpoch = new(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly record struct Box(string Type, long Start, long End);

    /// <param name="Capture">Horário local gravado pelo iPhone, que sobrevive à exportação do original.</param>
    /// <param name="Encoded">Data do arquivo de vídeo, que muda se ele for convertido ou reenviado.</param>
    public readonly record struct VideoDates(DateTime? Capture, DateTime? Encoded);

    public static VideoDates Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (Find(stream, 0, stream.Length, "moov") is not { } movie) return default;
            var encoded = Find(stream, movie.Start, movie.End, "mvhd") is { } header ? ReadHeaderDate(stream, header) : null;
            var metadata = Find(stream, movie.Start, movie.End, "meta");
            if (metadata is null && Find(stream, movie.Start, movie.End, "udta") is { } userData)
                metadata = Find(stream, userData.Start, userData.End, "meta");
            var capture = metadata is { } found ? ReadAppleDate(stream, found) : null;
            return new VideoDates(capture, encoded);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return default; }
    }

    /// <summary>Duração do vídeo; nulo quando o formato não a informa no início ou no fim do arquivo.</summary>
    public static TimeSpan? ReadDuration(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (Find(stream, 0, stream.Length, "moov") is not { } movie || Find(stream, movie.Start, movie.End, "mvhd") is not { } header) return null;
            stream.Position = header.Start;
            Span<byte> buffer = stackalloc byte[32];
            stream.ReadExactly(buffer);
            var isLong = buffer[0] == 1;
            var unitsPerSecond = BinaryPrimitives.ReadUInt32BigEndian(buffer[(isLong ? 20 : 12)..]);
            var units = isLong ? BinaryPrimitives.ReadUInt64BigEndian(buffer[24..]) : BinaryPrimitives.ReadUInt32BigEndian(buffer[16..]);
            if (unitsPerSecond == 0 || units == 0) return null;
            var seconds = units / (double)unitsPerSecond;
            return seconds < TimeSpan.FromDays(1).TotalSeconds ? TimeSpan.FromSeconds(seconds) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static DateTime? ReadHeaderDate(Stream stream, Box header)
    {
        stream.Position = header.Start;
        Span<byte> buffer = stackalloc byte[12];
        stream.ReadExactly(buffer);
        var seconds = buffer[0] == 1
            ? BinaryPrimitives.ReadUInt64BigEndian(buffer[4..])
            : BinaryPrimitives.ReadUInt32BigEndian(buffer[4..]);
        // Zero ou valores absurdos indicam uma câmera ou um programa que não preencheu a data.
        if (seconds > (ulong)TimeSpan.FromDays(366 * 200).TotalSeconds) return null;
        var date = MovieEpoch.AddSeconds(seconds);
        return IsPlausible(date) ? date.ToLocalTime() : null;
    }

    private static DateTime? ReadAppleDate(Stream stream, Box metadata)
    {
        // Em MP4 a caixa "meta" tem 4 bytes extras no início; em MOV, não.
        foreach (var start in new[] { metadata.Start, metadata.Start + 4 })
        {
            if (Find(stream, start, metadata.End, "keys") is not { } keys || Find(stream, start, metadata.End, "ilst") is not { } values) continue;
            var index = FindKeyIndex(ReadContent(stream, keys));
            if (index == 0) return null;
            var item = Children(stream, values.Start, values.End).FirstOrDefault(box => KeyIndexOf(box.Type) == index);
            if (item.End == 0 || Find(stream, item.Start, item.End, "data") is not { } data) return null;
            var content = ReadContent(stream, data);
            if (content.Length <= 8) return null;
            var text = Encoding.UTF8.GetString(content, 8, content.Length - 8).Trim('\0', ' ');
            string[] formats = ["yyyy-MM-ddTHH:mm:sszzz", "yyyy-MM-ddTHH:mm:ssK"];
            // Usa o horário do lugar da gravação, sem converter para o fuso deste computador.
            return DateTimeOffset.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date)
                && IsPlausible(date.UtcDateTime) ? date.DateTime : null;
        }
        return null;
    }

    private static int FindKeyIndex(byte[] keys)
    {
        var position = 8;
        for (var index = 1; position + 8 <= keys.Length; index++)
        {
            var size = BinaryPrimitives.ReadInt32BigEndian(keys.AsSpan(position));
            if (size < 8 || size > keys.Length - position) return 0;
            if (Encoding.UTF8.GetString(keys, position + 8, size - 8) == AppleCreationKey) return index;
            position += size;
        }
        return 0;
    }

    private static uint KeyIndexOf(string type) => BinaryPrimitives.ReadUInt32BigEndian(Encoding.Latin1.GetBytes(type));

    private static byte[] ReadContent(Stream stream, Box box)
    {
        var size = box.End - box.Start;
        if (size > MaximumMetadataSize) return [];
        var content = new byte[size];
        stream.Position = box.Start;
        stream.ReadExactly(content);
        return content;
    }

    private static Box? Find(Stream stream, long start, long end, string type)
    {
        foreach (var box in Children(stream, start, end)) if (box.Type == type) return box;
        return null;
    }

    private static IEnumerable<Box> Children(Stream stream, long start, long end)
    {
        var header = new byte[16];
        while (start + 8 <= end)
        {
            stream.Position = start;
            stream.ReadExactly(header, 0, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = Encoding.Latin1.GetString(header, 4, 4);
            var headerSize = 8;
            if (size == 1)
            {
                if (start + 16 > end) yield break;
                stream.ReadExactly(header, 8, 8);
                size = BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(8));
                headerSize = 16;
            }
            else if (size == 0) size = end - start;
            if (size < headerSize || size > end - start) yield break;
            yield return new Box(type, start + headerSize, start + size);
            start += size;
        }
    }

    private static bool IsPlausible(DateTime utc) => utc.Year >= 1990 && utc <= DateTime.UtcNow.AddDays(1);
}
