using System.IO;
using System.Security.Cryptography;

namespace Splitaria.Core;

internal static class FileComparer
{
    private const int BufferSize = 1024 * 1024;
    /// <summary>Pen-drives e cartões guardam a data com precisão de dois segundos.</summary>
    private static readonly TimeSpan DateTolerance = TimeSpan.FromSeconds(2);

    public static string ComputeHash(SourceFile file, CancellationToken cancellationToken)
    {
        using var stream = file.OpenRead();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>
    /// Compara byte a byte e para na primeira diferença. Um arquivo existente que não pode ser lido
    /// é tratado como diferente, para nunca descartar a origem. De um celular, uma cópia com o mesmo tamanho
    /// e a mesma data de modificação basta: ler tudo pelo cabo demoraria tanto quanto copiar de novo.
    /// </summary>
    public static bool AreEqual(SourceFile source, string existing, CancellationToken cancellationToken)
    {
        FileStream existingStream;
        try { existingStream = new FileStream(existing, FileMode.Open, FileAccess.Read, FileShare.Read, 0, FileOptions.SequentialScan); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        using (existingStream)
        {
            var portable = source as PortableFile;
            if (portable is not null && portable.Length != existingStream.Length) return false;
            if (portable?.LastWriteTime is { } modified && (File.GetLastWriteTime(existing) - modified).Duration() <= DateTolerance) return true;
            using var sourceStream = source.OpenRead();
            if (portable is null && sourceStream.Length != existingStream.Length) return false;
            var sourceBuffer = new byte[BufferSize];
            var existingBuffer = new byte[BufferSize];
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sourceRead = sourceStream.ReadAtLeast(sourceBuffer, BufferSize, throwOnEndOfStream: false);
                int existingRead;
                try { existingRead = existingStream.ReadAtLeast(existingBuffer, BufferSize, throwOnEndOfStream: false); }
                catch (IOException) { return false; }
                if (!sourceBuffer.AsSpan(0, sourceRead).SequenceEqual(existingBuffer.AsSpan(0, existingRead))) return false;
                if (sourceRead < BufferSize) return true;
            }
        }
    }

    /// <summary>Nome original na posição 1; depois "nome (2)", "nome (3)"…</summary>
    public static string NumberedName(string path, int index) => index == 1 ? path : Path.Combine(
        Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)} ({index}){Path.GetExtension(path)}");
}
