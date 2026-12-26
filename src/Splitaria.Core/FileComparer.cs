using System.IO;
using System.Security.Cryptography;

namespace Splitaria.Core;

internal static class FileComparer
{
    private const int BufferSize = 1024 * 1024;

    public static string ComputeHash(string path, CancellationToken cancellationToken)
    {
        using var stream = Open(path);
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
    /// é tratado como diferente, para nunca descartar a origem.
    /// </summary>
    public static bool AreEqual(string source, string existing, CancellationToken cancellationToken)
    {
        using var sourceStream = Open(source);
        FileStream existingStream;
        try { existingStream = Open(existing); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        using (existingStream)
        {
            if (sourceStream.Length != existingStream.Length) return false;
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

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 0, FileOptions.SequentialScan);
}
