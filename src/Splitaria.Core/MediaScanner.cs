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
        IProgress<int>? found = null, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        Validate(options);
        var issues = new List<FileIssue>();
        var files = new SourceWalker(options, issues, found, cancellationToken).EnumerateFiles().ToArray();
        var reporter = new PercentReporter(progress, files.Length * 2);
        progress?.Report(0);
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
                var sourceHash = repeatedLengths.Contains(file.Length) ? FileComparer.ComputeHash(file.Source, cancellationToken) : null;
                var destinationRoot = file.Kind == MediaKind.Photo ? options.PhotoDestination : options.VideoDestination;
                var destination = BuildDestination(destinationRoot, file.Date, Path.GetFileName(file.Source.Path), options.FolderPattern);
                var duplicateKind = DuplicateKind.None;
                string? duplicateOf = null;

                if (sourceHash is not null && sourceHashes.TryGetValue(sourceHash, out var firstSource))
                {
                    duplicateKind = DuplicateKind.InSource;
                    duplicateOf = firstSource;
                }
                else
                {
                    (destination, duplicateKind, duplicateOf) = PlanDestination(file.Source, destination, reserved, cancellationToken);
                    if (sourceHash is not null) sourceHashes[sourceHash] = file.Source.Path;
                    reserved.Add(destination);
                }

                result.Add(new MediaItem(file.Source, file.Kind, file.Length, file.Date, file.DateSource, destination, duplicateKind, duplicateOf));
            }
            catch (Exception ex) when (FileIssue.IsFileError(ex) && ex is not PortableSourceException { IsConnectionLost: true }) { issues.Add(FileIssue.From(file.Source.Path, ex)); }
            reporter.Step();
        }
        return new ScanResult(result, issues);
    }, cancellationToken);

    private sealed record PreparedFile(SourceFile Source, MediaKind Kind, long Length, DateTime Date, string DateSource);

    /// <summary>Lê tamanho e data de vários arquivos ao mesmo tempo, mantendo a ordem original.</summary>
    private static List<PreparedFile> Prepare(SourceFile[] files, List<FileIssue> issues, PercentReporter reporter,
        CancellationToken cancellationToken)
    {
        var prepared = new PreparedFile?[files.Length];
        var failures = new FileIssue?[files.Length];
        // Poucas leituras simultâneas: ajudam em SSD sem sobrecarregar um HD externo.
        var parallelism = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken };
        PortableSourceException? lost = null;
        Parallel.For(0, files.Length, parallelism, (index, loop) =>
        {
            var file = files[index];
            var path = file.Path;
            try
            {
                TryGetKind(path, out var kind);
                long length;
                (DateTime, string) resolved;
                if (file is PortableFile portable) (length, resolved) = (portable.Length, ResolveDate(portable, kind));
                else
                {
                    // Abrir o arquivo revela já na análise se ele está bloqueado.
                    using (var stream = file.OpenRead()) length = stream.Length;
                    resolved = ResolveDate(path, kind);
                }
                var (date, dateSource) = resolved;
                prepared[index] = new PreparedFile(file, kind, length, date, dateSource);
            }
            catch (PortableSourceException ex) when (ex.IsConnectionLost)
            {
                lost = ex;
                loop.Stop();
                return;
            }
            catch (Exception ex) when (FileIssue.IsFileError(ex)) { failures[index] = FileIssue.From(path, ex); }
            reporter.Step();
        });
        // Seguir só com o que já foi lido faria parecer que o celular tem poucas fotos.
        if (lost is not null) throw lost;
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
        if (kind == MediaKind.Photo && TryReadPhotoTakenDate(path, out var captured)) return (captured, DateSources.Capture);
        var video = kind == MediaKind.Video ? VideoDateReader.Read(path) : default;
        if (video.Capture is { } recorded) return (recorded, DateSources.Recording);
        if (ReadDateInName(path) is { } named) return (named, DateSources.FileName);
        // Abaixo do nome: aplicativos de mensagem e conversores regravam esta data.
        if (video.Encoded is { } encoded) return (encoded, DateSources.Recording);
        return (File.GetLastWriteTime(path), DateSources.Modified);
    }

    /// <summary>
    /// Em celulares, ler a data interna obriga a trazer o arquivo inteiro pelo cabo. Por isso valem antes a data do nome,
    /// que as câmeras Android gravam, e a informada pelo aparelho, no iPhone; só as demais fotos são abertas.
    /// </summary>
    private static (DateTime Date, string Source) ResolveDate(PortableFile file, MediaKind kind)
    {
        // O nome traz só o dia; a hora da modificação, quando é do mesmo dia, mantém as fotos em ordem.
        if (ReadDateInName(file.Path) is { } named)
            return (file.LastWriteTime is { } modified && modified.Date == named ? modified : named, DateSources.FileName);
        if (file.CaptureTime is { } reported) return (reported, DateSources.Device);
        if (kind == MediaKind.Photo)
        {
            using var stream = file.OpenRead();
            if (ExifDateReader.Read(stream) is { } captured) return (captured, DateSources.Capture);
        }
        return (file.LastWriteTime ?? DateTime.Now, DateSources.Modified);
    }

    private static DateTime? ReadDateInName(string path)
    {
        var match = DateInNameRegex().Match(Path.GetFileNameWithoutExtension(path));
        return match.Success && DateTime.TryParseExact(
            $"{match.Groups["year"].Value}-{match.Groups["month"].Value}-{match.Groups["day"].Value}",
            "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
    }

    private static bool TryReadPhotoTakenDate(string path, out DateTime date)
    {
        date = default;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder.Frames.FirstOrDefault()?.Metadata is not BitmapMetadata metadata) return false;
            // Data original e, na falta dela, a de digitalização; primeiro como JPEG, depois como TIFF.
            string[] queries = ["/app1/ifd/exif/{uint=36867}", "/app1/ifd/exif/{uint=36868}", "/ifd/exif/{uint=36867}", "/ifd/exif/{uint=36868}"];
            foreach (var query in queries)
                if (ReadMetadata(metadata, query) is string text && DateTime.TryParseExact(text.Trim('\0', ' '),
                    ["yyyy:MM:dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss"],
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return true;
            // Lê o valor binário: a propriedade DateTaken devolve um texto no idioma do Windows, em que 10/05 pode virar 5 de outubro.
            if (ReadMetadata(metadata, "System.Photo.DateTaken") is System.Runtime.InteropServices.ComTypes.FILETIME time)
            {
                date = DateTime.FromFileTime(((long)time.dwHighDateTime << 32) | (uint)time.dwLowDateTime);
                return true;
            }
        }
        // Metadados danificados geram erros variados do Windows; nesse caso a data vem do nome ou da modificação.
        catch (Exception) { }
        // Sem a extensão HEIF instalada, o Windows não abre as fotos do iPhone, mas a data delas continua legível.
        if (Path.GetExtension(path).ToLowerInvariant() is not (".heic" or ".heif")) return false;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (ExifDateReader.Read(stream) is not { } captured) return false;
            date = captured;
            return true;
        }
        catch (Exception ex) when (FileIssue.IsFileError(ex)) { return false; }
    }

    private static object? ReadMetadata(BitmapMetadata metadata, string query)
    {
        // Cada formato de imagem recusa as consultas dos outros com um erro.
        try { return metadata.GetQuery(query); }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// Troca a data usada na organização e recalcula os destinos. Os arquivos originais não são alterados.
    /// </summary>
    public async Task ChangeDateAsync(IReadOnlyCollection<MediaItem> allItems, IReadOnlyCollection<MediaItem> changedItems,
        DateTime day, ScanOptions options)
    {
        // Só altera os itens depois que todos os cálculos deram certo.
        foreach (var plan in await Task.Run(() => PlanDateChange(allItems, changedItems, day, options)))
            plan.Item.Reschedule(plan.Date, plan.Destination, plan.Kind, plan.DuplicateOf);
    }

    private sealed record DatePlan(MediaItem Item, DateTime Date, string Destination, DuplicateKind Kind, string? DuplicateOf);

    private static List<DatePlan> PlanDateChange(IReadOnlyCollection<MediaItem> allItems, IReadOnlyCollection<MediaItem> changedItems,
        DateTime day, ScanOptions options)
    {
        var changed = changedItems.ToHashSet();
        var reserved = allItems.Where(item => !changed.Contains(item) && item.DuplicateKind != DuplicateKind.InSource)
            .Select(item => item.DestinationPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var plans = new List<DatePlan>();
        foreach (var item in changedItems)
        {
            var date = day.Date + item.Date.TimeOfDay;
            var root = item.Kind == MediaKind.Photo ? options.PhotoDestination : options.VideoDestination;
            var destination = BuildDestination(root, date, item.Name, options.FolderPattern);
            if (item.DuplicateKind == DuplicateKind.InSource)
            {
                plans.Add(new DatePlan(item, date, destination, DuplicateKind.InSource, item.DuplicateOf));
                continue;
            }
            var plan = PlanDestination(item.Source, destination, reserved, CancellationToken.None);
            reserved.Add(plan.Destination);
            plans.Add(new DatePlan(item, date, plan.Destination, plan.Kind, plan.DuplicateOf));
        }
        return plans;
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

    /// <summary>Define o destino sem que dois arquivos diferentes disputem o mesmo nome.</summary>
    private static (string Destination, DuplicateKind Kind, string? DuplicateOf) PlanDestination(
        SourceFile source, string preferred, HashSet<string> reserved, CancellationToken cancellationToken)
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
        if (options.SourceFolders.Count == 0 && options.PortableSources is not { Count: > 0 }) throw new ArgumentException("Selecione ao menos uma pasta de origem.");
        if (string.IsNullOrWhiteSpace(options.PhotoDestination)) throw new ArgumentException("Selecione o destino das fotos.");
        if (string.IsNullOrWhiteSpace(options.VideoDestination)) throw new ArgumentException("Selecione o destino dos vídeos.");
    }

    [GeneratedRegex(@"(?<!\d)(?<year>19\d{2}|20\d{2})[-_\.]?(?<month>0[1-9]|1[0-2])[-_\.]?(?<day>0[1-9]|[12]\d|3[01])(?!\d)")]
    private static partial Regex DateInNameRegex();
}
