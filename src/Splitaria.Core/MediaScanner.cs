using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace Splitaria.Core;

public sealed partial class MediaScanner
{
    private static readonly HashSet<string> PhotoExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".webp", ".heic", ".heif", ".bmp", ".gif", ".tif", ".tiff" };
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mov", ".m4v", ".avi", ".mkv", ".wmv", ".webm", ".3gp", ".mts", ".m2ts" };
    private static readonly string[] MonthNames =
        { "01 - Janeiro", "02 - Fevereiro", "03 - Março", "04 - Abril", "05 - Maio", "06 - Junho",
          "07 - Julho", "08 - Agosto", "09 - Setembro", "10 - Outubro", "11 - Novembro", "12 - Dezembro" };

    public Task<ScanResult> ScanAsync(ScanOptions options, IProgress<int>? progress = null,
        CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        Validate(options);
        var issues = new List<FileIssue>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = options.SourceFolders
            .SelectMany(folder => EnumerateFiles(folder, options.IncludeSubfolders, visited, issues, cancellationToken))
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(path => TryGetKind(path, out _)).ToArray();
        var reporter = new PercentReporter(progress, files.Length * 2);
        var prepared = Prepare(files, issues, reporter, cancellationToken);

        // Só arquivos do mesmo tamanho podem ser iguais; os demais nem precisam ser lidos por inteiro.
        var repeatedLengths = prepared.CountBy(file => file.Length).Where(pair => pair.Value > 1)
            .Select(pair => pair.Key).ToHashSet();
        var result = new List<MediaItem>(prepared.Count);
        var sourceHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in prepared)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var sourceHash = repeatedLengths.Contains(file.Length) ? FileComparer.ComputeHash(file.Path, cancellationToken) : null;
                var destinationRoot = file.Kind == MediaKind.Photo ? options.PhotoDestination : options.VideoDestination;
                var destination = BuildDestination(destinationRoot, file.Date, Path.GetFileName(file.Path), options.FolderPattern);
                var duplicateKind = DuplicateKind.None;
                string? duplicateOf = null;

                if (sourceHash is not null && sourceHashes.TryGetValue(sourceHash, out var firstSource))
                {
                    duplicateKind = DuplicateKind.InSource;
                    duplicateOf = firstSource;
                }
                else
                {
                    (destination, duplicateKind, duplicateOf) = PlanDestination(file.Path, destination, reserved, cancellationToken);
                    if (sourceHash is not null) sourceHashes[sourceHash] = file.Path;
                    reserved.Add(destination);
                }

                result.Add(new MediaItem(file.Path, file.Kind, file.Length, file.Date, file.DateSource, destination, duplicateKind, duplicateOf));
            }
            catch (Exception ex) when (FileIssue.IsFileError(ex)) { issues.Add(FileIssue.From(file.Path, ex)); }
            reporter.Step();
        }
        return new ScanResult(result, issues);
    }, cancellationToken);

    private sealed record PreparedFile(string Path, MediaKind Kind, long Length, DateTime Date, string DateSource);

    /// <summary>Lê tamanho e data de vários arquivos ao mesmo tempo, mantendo a ordem original.</summary>
    private static List<PreparedFile> Prepare(string[] files, List<FileIssue> issues, PercentReporter reporter,
        CancellationToken cancellationToken)
    {
        var prepared = new PreparedFile?[files.Length];
        var failures = new FileIssue?[files.Length];
        // Poucas leituras simultâneas: ajudam em SSD sem sobrecarregar um HD externo.
        var parallelism = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken };
        Parallel.For(0, files.Length, parallelism, index =>
        {
            var path = files[index];
            try
            {
                TryGetKind(path, out var kind);
                long length;
                // Abrir o arquivo revela já na análise se ele está bloqueado.
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1)) length = stream.Length;
                var (date, dateSource) = ResolveDate(path, kind);
                prepared[index] = new PreparedFile(path, kind, length, date, dateSource);
            }
            catch (Exception ex) when (FileIssue.IsFileError(ex)) { failures[index] = FileIssue.From(path, ex); }
            reporter.Step();
        });
        issues.AddRange(failures.OfType<FileIssue>());
        return prepared.OfType<PreparedFile>().ToList();
    }

    /// <summary>Informa o progresso só quando a porcentagem muda, para não inundar a tela.</summary>
    private sealed class PercentReporter(IProgress<int>? progress, int total)
    {
        private readonly Lock _lock = new();
        private int _done;
        private int _lastPercent;

        public void Step()
        {
            lock (_lock)
            {
                var percent = (int)(++_done * 100L / Math.Max(total, 1));
                if (percent == _lastPercent) return;
                _lastPercent = percent;
                progress?.Report(percent);
            }
        }
    }

    public static bool TryGetKind(string path, out MediaKind kind)
    {
        var extension = Path.GetExtension(path);
        if (PhotoExtensions.Contains(extension)) { kind = MediaKind.Photo; return true; }
        if (VideoExtensions.Contains(extension)) { kind = MediaKind.Video; return true; }
        kind = default; return false;
    }

    public static (DateTime Date, string Source) ResolveDate(string path, MediaKind kind)
    {
        if (kind == MediaKind.Photo && TryReadPhotoTakenDate(path, out var captured)) return (captured, "Data de captura");
        var match = DateInNameRegex().Match(Path.GetFileNameWithoutExtension(path));
        if (match.Success && DateTime.TryParseExact(
            $"{match.Groups["year"].Value}-{match.Groups["month"].Value}-{match.Groups["day"].Value}",
            "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return (parsed, "Nome do arquivo");
        return (File.GetLastWriteTime(path), "Data de modificação");
    }

    private static bool TryReadPhotoTakenDate(string path, out DateTime date)
    {
        date = default;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder.Frames.FirstOrDefault()?.Metadata is not BitmapMetadata metadata) return false;
            var candidates = new object?[] { metadata.DateTaken, metadata.GetQuery("/app1/ifd/exif/{uint=36867}"), metadata.GetQuery("/app1/ifd/exif/{uint=36868}") };
            foreach (var text in candidates.Select(value => value?.ToString()).Where(value => !string.IsNullOrWhiteSpace(value)))
            {
                foreach (var format in new[] { "yyyy:MM:dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss" })
                    if (DateTime.TryParseExact(text, format, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out date)) return true;
                if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out date)) return true;
            }
        }
        // Metadados danificados geram erros variados do Windows; nesse caso a data vem do nome ou da modificação.
        catch (Exception) { }
        return false;
    }

    private static string BuildDestination(string root, DateTime date, string fileName, FolderPattern pattern)
    {
        var year = date.Year.ToString(CultureInfo.InvariantCulture);
        var month = date.Month.ToString("00", CultureInfo.InvariantCulture);
        var namedMonth = MonthNames[date.Month - 1];
        return pattern switch
        {
            FolderPattern.YearOnly => Path.Combine(root, year, fileName),
            FolderPattern.YearAndNumericMonth => Path.Combine(root, year, month, fileName),
            FolderPattern.YearAndYearMonth => Path.Combine(root, year, $"{year}-{month}", fileName),
            FolderPattern.YearAndFullDate => Path.Combine(root, year, date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), fileName),
            FolderPattern.FlatYearAndNamedMonth => Path.Combine(root, $"{year}-{month} - {namedMonth[5..]}", fileName),
            FolderPattern.FlatYearAndNumericMonth => Path.Combine(root, $"{year}-{month}", fileName),
            _ => Path.Combine(root, year, namedMonth, fileName)
        };
    }

    /// <summary>Percorre pasta por pasta, para que um erro em uma delas não esconda o conteúdo das outras.</summary>
    private static IEnumerable<string> EnumerateFiles(string root, bool includeSubfolders, HashSet<string> visited,
        List<FileIssue> issues, CancellationToken cancellationToken)
    {
        var pending = new Queue<DirectoryInfo>();
        pending.Enqueue(new DirectoryInfo(root));
        while (pending.TryDequeue(out var folder))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string[] files;
            try
            {
                // Resolver atalhos de pasta evita voltas infinitas e leituras repetidas.
                var realPath = folder.LinkTarget is null ? folder.FullName : folder.ResolveLinkTarget(true)?.FullName ?? folder.FullName;
                if (!visited.Add(Path.TrimEndingDirectorySeparator(realPath))) continue;
                files = Directory.GetFiles(folder.FullName);
                if (includeSubfolders)
                    foreach (var child in folder.GetDirectories()) pending.Enqueue(child);
            }
            catch (Exception ex) when (FileIssue.IsFileError(ex))
            {
                if (!IsSystemFolder(folder)) issues.Add(FileIssue.From(folder.FullName, ex));
                continue;
            }
            foreach (var file in files) yield return file;
        }
    }

    // Pastas internas do Windows, como "System Volume Information", são sempre bloqueadas e não têm fotos do usuário.
    private static bool IsSystemFolder(DirectoryInfo folder)
    {
        try { return folder.Parent is not null && folder.Exists && folder.Attributes.HasFlag(FileAttributes.System); }
        catch (Exception ex) when (FileIssue.IsFileError(ex)) { return false; }
    }

    /// <summary>Define o destino sem que dois arquivos diferentes disputem o mesmo nome.</summary>
    private static (string Destination, DuplicateKind Kind, string? DuplicateOf) PlanDestination(
        string source, string preferred, HashSet<string> reserved, CancellationToken cancellationToken)
    {
        for (var index = 1; ; index++)
        {
            var candidate = FileComparer.NumberedName(preferred, index);
            if (File.Exists(candidate))
            {
                if (FileComparer.AreEqual(source, candidate, cancellationToken))
                    return (candidate, DuplicateKind.IdenticalAtDestination, candidate);
            }
            else if (!reserved.Contains(candidate))
            {
                // Se outro item da análise já usa o nome, este recebe um número; se é um arquivo antigo, o usuário decide.
                return index == 1 || reserved.Contains(preferred)
                    ? (candidate, DuplicateKind.None, null)
                    : (preferred, DuplicateKind.NameConflictAtDestination, preferred);
            }
        }
    }

    private static void Validate(ScanOptions options)
    {
        if (options.SourceFolders.Count == 0) throw new ArgumentException("Selecione ao menos uma pasta de origem.");
        if (string.IsNullOrWhiteSpace(options.PhotoDestination)) throw new ArgumentException("Selecione o destino das fotos.");
        if (string.IsNullOrWhiteSpace(options.VideoDestination)) throw new ArgumentException("Selecione o destino dos vídeos.");
    }

    [GeneratedRegex(@"(?<!\d)(?<year>19\d{2}|20\d{2})[-_\.]?(?<month>0[1-9]|1[0-2])[-_\.]?(?<day>0[1-9]|[12]\d|3[01])(?!\d)")]
    private static partial Regex DateInNameRegex();
}
