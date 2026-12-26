using System.IO;
using System.Security.Cryptography;

namespace Splitaria.Core;

internal static class FileComparer
{
    public static string ComputeHash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public static bool AreEqual(string first, string second) => IsSameContent(first, null, second);

    /// <summary>Um arquivo existente que não pode ser lido é tratado como diferente, para nunca descartar a origem.</summary>
    public static bool IsSameContent(string source, string? sourceHash, string existing)
    {
        if (new FileInfo(source).Length != new FileInfo(existing).Length) return false;
        sourceHash ??= ComputeHash(source);
        try { return sourceHash == ComputeHash(existing); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Nome original na posição 1; depois "nome (2)", "nome (3)"…</summary>
    public static string NumberedName(string path, int index) => index == 1 ? path : Path.Combine(
        Path.GetDirectoryName(path)!, $"{Path.GetFileNameWithoutExtension(path)} ({index}){Path.GetExtension(path)}");
}
