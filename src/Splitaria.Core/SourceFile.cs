using System.IO;

namespace Splitaria.Core;

/// <summary>Arquivo de origem, no computador ou em um celular. Só é lido, nunca alterado.</summary>
public abstract class SourceFile(string path)
{
    /// <summary>Caminho completo; em celulares, começa pelo nome do aparelho e serve só para mostrar na tela.</summary>
    public string Path { get; } = path;
    public abstract DateTime? LastWriteTime { get; }
    public abstract Stream OpenRead();
}

public sealed class LocalFile(string path) : SourceFile(path)
{
    public override DateTime? LastWriteTime => File.GetLastWriteTime(Path);
    public override Stream OpenRead() => new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.Read, 0, FileOptions.SequentialScan);
}

/// <summary>Foto ou vídeo em um celular ligado pelo cabo, lido do início ao fim: não dá para saltar para o meio.</summary>
public abstract class PortableFile(string path, long length, DateTime? lastWriteTime, DateTime? captureTime) : SourceFile(path)
{
    public long Length { get; } = length;
    public override DateTime? LastWriteTime { get; } = lastWriteTime;
    /// <summary>Data em que a foto ou o vídeo foi feito, quando o aparelho a informa.</summary>
    public DateTime? CaptureTime { get; } = captureTime;
    /// <summary>Miniatura pronta do aparelho; nulo quando ele não a oferece.</summary>
    public abstract Stream? OpenThumbnail();
}

/// <param name="IsIncomplete">Parte do conteúdo não pôde ser lida.</param>
public sealed record PortableListing(IReadOnlyList<PortableFolder> Folders, IReadOnlyList<PortableFile> Files, bool IsIncomplete = false);

public abstract class PortableFolder(string path)
{
    public string Path { get; } = path;
    public abstract PortableListing Read(CancellationToken cancellationToken);
}

/// <summary>Celular ou câmera ligado pelo cabo.</summary>
public interface IPortableSource
{
    /// <summary>Conecta ao aparelho e devolve a raiz dele.</summary>
    /// <exception cref="PortableSourceException">O aparelho não está ligado ou não liberou os arquivos.</exception>
    PortableFolder Open();
}

/// <summary>Falha de comunicação com um celular; a mensagem é mostrada ao usuário.</summary>
public sealed class PortableSourceException(string message, Exception? innerException = null) : IOException(message, innerException)
{
    /// <summary>O aparelho parou de responder, e insistir nos outros arquivos não adianta.</summary>
    public bool IsConnectionLost { get; init; }
}
