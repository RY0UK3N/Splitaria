using System.IO;

namespace Splitaria.Core;

public enum DuplicateAction { Skip, KeepBoth, Replace }
public sealed record OrganizationResult(int CopiedPhotos, int CopiedVideos, int Skipped, IReadOnlyList<FileIssue> Failures,
    bool WasCanceled = false)
{
    public int Failed => Failures.Count;
    public int Copied => CopiedPhotos + CopiedVideos;
    public int Processed => Copied + Skipped + Failed;
}

public sealed class MediaOrganizer
{
    private const int CopyBufferSize = 1024 * 1024;

    /// <summary>Ao cancelar, devolve o que já foi copiado em vez de lançar uma exceção.</summary>
    public async Task<OrganizationResult> CopyAsync(IReadOnlyList<MediaItem> items, DuplicateAction duplicateAction,
        IProgress<(int Current, int Total)>? progress = null, CancellationToken cancellationToken = default)
    {
        var selected = items.Where(item => item.IsSelected).ToArray();
        // Nomes já prometidos a outros itens do lote: uma cópia numerada não pode ocupá-los.
        var planned = selected.Where(item => !item.HasDuplicateIssue).Select(item => item.DestinationPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var failures = new List<FileIssue>();
        var copiedPhotos = 0; var copiedVideos = 0; var skipped = 0;
        for (var index = 0; index < selected.Length; index++)
        {
            var item = selected[index];
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = await Task.Run(() => ResolveTarget(item, duplicateAction, planned, written, cancellationToken), cancellationToken);
                if (target is not { } resolved) skipped++;
                else
                {
                    await CopyFileAsync(item.Source, resolved.Path, resolved.Overwrite, cancellationToken);
                    written.Add(resolved.Path);
                    if (item.Kind == MediaKind.Photo) copiedPhotos++;
                    else copiedVideos++;
                }
            }
            catch (OperationCanceledException)
            {
                return new OrganizationResult(copiedPhotos, copiedVideos, skipped, failures, WasCanceled: true);
            }
            catch (Exception ex) when (FileIssue.IsFileError(ex)) { failures.Add(FileIssue.From(item.SourcePath, ex)); }
            progress?.Report((index + 1, selected.Length));
        }
        return new OrganizationResult(copiedPhotos, copiedVideos, skipped, failures);
    }

    /// <summary>Decide onde gravar o item; nulo significa ignorar.</summary>
    private static (string Path, bool Overwrite)? ResolveTarget(MediaItem item, DuplicateAction action,
        HashSet<string> planned, HashSet<string> written, CancellationToken cancellationToken)
    {
        if (item.HasDuplicateIssue && action == DuplicateAction.Skip) return null;
        var destination = item.DestinationPath;
        if (!File.Exists(destination)) return (destination, false);
        if (item.HasDuplicateIssue && action == DuplicateAction.KeepBoth) return (GetAvailableName(destination, planned), false);

        // Só substitui o que o usuário viu na revisão, nunca um arquivo gravado neste mesmo lote.
        var approvedReplacement = action == DuplicateAction.Replace && !written.Contains(destination)
            && item.DuplicateKind is DuplicateKind.IdenticalAtDestination or DuplicateKind.NameConflictAtDestination;
        if (approvedReplacement)
            return item.Source is LocalFile && Path.GetFullPath(item.SourcePath).Equals(Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase)
                ? null : (destination, true);

        // O destino foi ocupado depois da análise: ignora se for o mesmo conteúdo, senão preserva os dois.
        return FileComparer.AreEqual(item.Source, destination, cancellationToken) ? null : (GetAvailableName(destination, planned), false);
    }

    /// <summary>Grava em um arquivo temporário e só assume o nome final quando a cópia está completa.</summary>
    private static async Task CopyFileAsync(SourceFile file, string destinationPath, bool overwrite, CancellationToken cancellationToken)
    {
        var folder = Path.GetDirectoryName(destinationPath)!;
        Directory.CreateDirectory(folder);
        var temporaryPath = Path.Combine(folder, $".splitaria-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var source = await Task.Run(file.OpenRead, cancellationToken))
            await using (var temporary = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                await source.CopyToAsync(temporary, CopyBufferSize, cancellationToken);
                if (file is PortableFile portable && temporary.Length < portable.Length)
                    throw new PortableSourceException("o celular enviou o arquivo incompleto");
                // Antes de descartar o arquivo antigo, garante que o novo chegou ao disco.
                if (overwrite) temporary.Flush(true);
            }
            if (file.LastWriteTime is { } lastWriteTime) File.SetLastWriteTime(temporaryPath, lastWriteTime);
            File.Move(temporaryPath, destinationPath, overwrite);
        }
        catch
        {
            try { File.Delete(temporaryPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static string GetAvailableName(string path, HashSet<string> planned)
    {
        for (var index = 2; ; index++)
        {
            var candidate = FileComparer.NumberedName(path, index);
            if (!File.Exists(candidate) && !planned.Contains(candidate)) return candidate;
        }
    }
}
