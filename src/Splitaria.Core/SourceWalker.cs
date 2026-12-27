using System.IO;

namespace Splitaria.Core;

/// <summary>
/// Percorre as origens pasta por pasta, para que um erro em uma delas não esconda o conteúdo das outras.
/// Em um disco ou celular inteiro, deixa de fora a lixeira, o Windows, os programas e as miniaturas de aplicativos.
/// </summary>
internal sealed class SourceWalker(ScanOptions options, List<FileIssue> issues, IProgress<int>? found, CancellationToken cancellationToken)
{
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x400000;

    /// <summary>Pastas do Windows na raiz de um disco. "Windows.old" fica de fora da lista: ela guarda arquivos do usuário.</summary>
    private static readonly HashSet<string> SystemRootFolders = new(StringComparer.OrdinalIgnoreCase)
        { "Windows", "Program Files", "Program Files (x86)", "ProgramData", "PerfLogs", "Recovery", "MSOCache" };

    /// <summary>Pastas de programas, cheias de imagens que não são fotos do usuário.</summary>
    private static readonly HashSet<string> ProgramFolders = new(StringComparer.OrdinalIgnoreCase)
        { "AppData", "node_modules", "steamapps", "WhatsApp Stickers", "WhatsApp Business Stickers" };

    private readonly HashSet<string> _visited = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _destinations = new[] { options.PhotoDestination, options.VideoDestination }
        .Select(folder => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private int _found;

    public IEnumerable<SourceFile> EnumerateFiles() => options.SourceFolders.SelectMany(EnumerateFiles)
        .Distinct(StringComparer.OrdinalIgnoreCase).Select(path => (SourceFile)new LocalFile(path))
        .Concat((options.PortableSources ?? []).SelectMany(EnumerateFiles));

    private IEnumerable<SourceFile> EnumerateFiles(IPortableSource source)
    {
        var pending = new Queue<PortableFolder>([source.Open()]);
        while (pending.TryDequeue(out var folder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            PortableListing listing;
            try { listing = folder.Read(cancellationToken); }
            catch (Exception ex) when (FileIssue.IsFileError(ex))
            {
                issues.Add(FileIssue.From(folder.Path, ex));
                continue;
            }
            if (listing.IsIncomplete) issues.Add(new FileIssue(folder.Path, "parte desta pasta não pôde ser lida"));
            foreach (var child in listing.Folders)
                if (!IsAppFolder(Path.GetFileName(child.Path), Path.GetFileName(folder.Path))) pending.Enqueue(child);
            foreach (var file in listing.Files)
            {
                if (IsMacMetadata(file.Path) || !MediaScanner.TryGetKind(file.Path, out _)) continue;
                found?.Report(++_found);
                yield return file;
            }
        }
    }

    private IEnumerable<string> EnumerateFiles(string source)
    {
        var root = new DirectoryInfo(source);
        var isWholeDrive = ScanOptions.IsWholeDrive(root.FullName);
        var pending = new Queue<DirectoryInfo>();
        pending.Enqueue(root);
        while (pending.TryDequeue(out var folder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileInfo[] files;
            try
            {
                // Resolver atalhos de pasta evita voltas infinitas e leituras repetidas.
                var realPath = folder.LinkTarget is null ? folder.FullName : folder.ResolveLinkTarget(true)?.FullName ?? folder.FullName;
                if (!_visited.Add(Path.TrimEndingDirectorySeparator(realPath))) continue;
                files = folder.GetFiles();
                if (options.IncludeSubfolders)
                    foreach (var child in folder.GetDirectories())
                        if (!IsDestination(child) && !(isWholeDrive && IsSystemOrProgram(child, folder == root))) pending.Enqueue(child);
            }
            catch (Exception ex) when (FileIssue.IsFileError(ex))
            {
                if (!IsSystemFolder(folder)) issues.Add(FileIssue.From(folder.FullName, ex));
                continue;
            }
            foreach (var file in files)
            {
                if (IsMacMetadata(file.Name) || !MediaScanner.TryGetKind(file.Name, out _)) continue;
                // Ler um disco inteiro não pode baixar a nuvem toda sem o usuário pedir.
                if (isWholeDrive && file.Attributes.HasFlag(RecallOnDataAccess))
                    issues.Add(new FileIssue(file.FullName, "está só na nuvem; para incluir, adicione a pasta dele"));
                else yield return file.FullName;
            }
        }
    }

    /// <summary>Os destinos não são relidos quando ficam dentro de uma origem: o que está neles já foi organizado.</summary>
    private bool IsDestination(DirectoryInfo folder) => _destinations.Contains(folder.FullName);

    private static bool IsSystemOrProgram(DirectoryInfo folder, bool isAtRoot)
    {
        if (IsAppFolder(folder.Name, folder.Parent?.Name)) return true;
        if (isAtRoot && SystemRootFolders.Contains(folder.Name)) return true;
        // Oculta e de sistema ao mesmo tempo: lixeira, "System Volume Information" e atalhos internos do Windows.
        return folder.Attributes.HasFlag(FileAttributes.System | FileAttributes.Hidden);
    }

    private static bool IsAppFolder(string name, string? parentName)
    {
        // Pontos escondem miniaturas e lixeiras de celulares e do macOS, como ".thumbnails" e ".Trashes".
        if (name.StartsWith('.') || ProgramFolders.Contains(name)) return true;
        // Dados internos de aplicativos; "Android\media" guarda as fotos do WhatsApp e continua.
        return name.ToLowerInvariant() is "data" or "obb" && string.Equals(parentName, "Android", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>O macOS cria um "._foto.jpg" ao lado de cada foto em pen-drives e cartões; ele não contém imagem.</summary>
    private static bool IsMacMetadata(string path) => Path.GetFileName(path).StartsWith("._", StringComparison.Ordinal);

    // Pastas internas do Windows, como "System Volume Information", são sempre bloqueadas e não têm fotos do usuário.
    private static bool IsSystemFolder(DirectoryInfo folder)
    {
        try { return folder.Parent is not null && folder.Exists && folder.Attributes.HasFlag(FileAttributes.System); }
        catch (Exception ex) when (FileIssue.IsFileError(ex)) { return false; }
    }
}
