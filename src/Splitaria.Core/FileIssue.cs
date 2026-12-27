using System.IO;

namespace Splitaria.Core;

/// <summary>Arquivo ou pasta que não pôde ser lido ou copiado, com um motivo legível.</summary>
public sealed record FileIssue(string Path, string Reason)
{
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);
    private const int DiskFull = unchecked((int)0x80070070);

    internal static bool IsFileError(Exception exception) => exception is IOException or UnauthorizedAccessException
        or System.Security.SecurityException or NotSupportedException or ArgumentException;

    internal static FileIssue From(string path, Exception exception) => new(path, exception switch
    {
        PortableSourceException => exception.Message,
        UnauthorizedAccessException or System.Security.SecurityException => "sem permissão de acesso",
        FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException => "não encontrado",
        IOException { HResult: SharingViolation or LockViolation } => "em uso por outro programa",
        IOException { HResult: DiskFull } => "espaço insuficiente no destino",
        _ => "erro de leitura ou gravação"
    });
}

public sealed record ScanResult(IReadOnlyList<MediaItem> Items, IReadOnlyList<FileIssue> Issues);
