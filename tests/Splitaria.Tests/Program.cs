using Splitaria.Core;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

// JPEG de 8x8 com data de captura em 10/05/2019 14:30.
const string SamplePhoto = "/9j/4AAQSkZJRgABAQAAAQABAAD/4QBIRXhpZgAATU0AKgAAAAgAAYdpAAQAAAABAAAAGgAAAAAAAZADAAIAAAAUAAAALAAAAAAyMDE5OjA1OjEwIDE0OjMwOjAwAP/bAEMAEAsMDgwKEA4NDhIREBMYKBoYFhYYMSMlHSg6Mz08OTM4N0BIXE5ARFdFNzhQbVFXX2JnaGc+TXF5cGR4XGVnY//bAEMBERISGBUYLxoaL2NCOEJjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY//AABEIAAgACAMBIgACEQEDEQH/xAAfAAABBQEBAQEBAQAAAAAAAAAAAQIDBAUGBwgJCgv/xAC1EAACAQMDAgQDBQUEBAAAAX0BAgMABBEFEiExQQYTUWEHInEUMoGRoQgjQrHBFVLR8CQzYnKCCQoWFxgZGiUmJygpKjQ1Njc4OTpDREVGR0hJSlNUVVZXWFlaY2RlZmdoaWpzdHV2d3h5eoOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4eLj5OXm5+jp6vHy8/T19vf4+fr/xAAfAQADAQEBAQEBAQEBAAAAAAAAAQIDBAUGBwgJCgv/xAC1EQACAQIEBAMEBwUEBAABAncAAQIDEQQFITEGEkFRB2FxEyIygQgUQpGhscEJIzNS8BVictEKFiQ04SXxFxgZGiYnKCkqNTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqCg4SFhoeIiYqSk5SVlpeYmZqio6Slpqeoqaqys7S1tre4ubrCw8TFxsfIycrS09TV1tfY2dri4+Tl5ufo6ery8/T19vf4+fr/2gAMAwEAAhEDEQA/AKVFFFe8Zn//2Q==";

var failures = new List<string>();
// O app é usado no Windows em português, em que 10/05 significa 10 de maio.
CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("pt-BR");

Check("Reconhece foto", MediaScanner.TryGetKind("foto.JPG", out var photo) && photo == MediaKind.Photo);
Check("Reconhece vídeo", MediaScanner.TryGetKind("video.mp4", out var video) && video == MediaKind.Video);
Check("Ignora arquivo comum", !MediaScanner.TryGetKind("notas.txt", out _));

var testRoot = Path.Combine(Path.GetTempPath(), $"splitaria-tests-{Guid.NewGuid():N}");
var source = Path.Combine(testRoot, "source");
var destination = Path.Combine(testRoot, "destination");
Directory.CreateDirectory(source);
try
{
    var photoPath = Path.Combine(source, "IMG_20260827_120000.jpg");
    await File.WriteAllTextAsync(photoPath, "test");
    var scanner = new MediaScanner();
    var result = (await scanner.ScanAsync(new ScanOptions([source], destination, destination))).Items;
    Check("Analisa um arquivo", result.Count == 1);
    Check("Extrai data do nome", result[0].Date.Date == new DateTime(2026, 8, 27));
    Check("Monta pasta por ano e mês", result[0].DestinationPath.Contains(Path.Combine("2026", "08 - Agosto")));
    var numericMonth = (await scanner.ScanAsync(new ScanOptions([source], destination, destination,
        FolderPattern: FolderPattern.YearAndNumericMonth))).Items;
    Check("Monta pasta com mês numérico", numericMonth[0].DestinationPath.Contains(Path.Combine("2026", "08")));
    var yearOnly = (await scanner.ScanAsync(new ScanOptions([source], destination, destination,
        FolderPattern: FolderPattern.YearOnly))).Items;
    Check("Monta pasta somente por ano", Path.GetDirectoryName(yearOnly[0].DestinationPath) == Path.Combine(destination, "2026"));
    var yearAndYearMonth = (await scanner.ScanAsync(new ScanOptions([source], destination, destination,
        FolderPattern: FolderPattern.YearAndYearMonth))).Items;
    Check("Monta pasta por ano e ano-mês", yearAndYearMonth[0].DestinationPath.Contains(Path.Combine("2026", "2026-08")));
    var yearAndFullDate = (await scanner.ScanAsync(new ScanOptions([source], destination, destination,
        FolderPattern: FolderPattern.YearAndFullDate))).Items;
    Check("Monta pasta por ano e data completa", yearAndFullDate[0].DestinationPath.Contains(Path.Combine("2026", "2026-08-27")));
    var flatNamedMonth = (await scanner.ScanAsync(new ScanOptions([source], destination, destination,
        FolderPattern: FolderPattern.FlatYearAndNamedMonth))).Items;
    Check("Monta pasta ano-mês com nome na raiz", Path.GetDirectoryName(flatNamedMonth[0].DestinationPath) == Path.Combine(destination, "2026-08 - Agosto"));
    var flatNumericMonth = (await scanner.ScanAsync(new ScanOptions([source], destination, destination,
        FolderPattern: FolderPattern.FlatYearAndNumericMonth))).Items;
    Check("Monta pasta ano-mês na raiz", Path.GetDirectoryName(flatNumericMonth[0].DestinationPath) == Path.Combine(destination, "2026-08"));

    var organizer = new MediaOrganizer();
    var organized = await organizer.CopyAsync(result, DuplicateAction.Skip);
    Check("Copia arquivo", organized.Copied == 1 && File.Exists(result[0].DestinationPath));
    Check("Detalha fotos copiadas", organized.CopiedPhotos == 1 && organized.CopiedVideos == 0);
    Check("Não sobrescreve", (await organizer.CopyAsync(result, DuplicateAction.Skip)).Skipped == 1);

    var identical = (await scanner.ScanAsync(new ScanOptions([source], destination, destination))).Items;
    identical[0].IsSelected = true;
    var keptBoth = await organizer.CopyAsync(identical, DuplicateAction.KeepBoth);
    var copyPath = Path.Combine(Path.GetDirectoryName(identical[0].DestinationPath)!,
        $"{Path.GetFileNameWithoutExtension(identical[0].DestinationPath)} (2){Path.GetExtension(identical[0].DestinationPath)}");
    Check("Cria cópia de arquivo idêntico", keptBoth.Copied == 1 && File.Exists(copyPath));

    await File.WriteAllTextAsync(photoPath, "updated");
    var conflict = (await scanner.ScanAsync(new ScanOptions([source], destination, destination))).Items;
    var replaced = await organizer.CopyAsync(conflict, DuplicateAction.Replace);
    Check("Substitui arquivo em conflito", replaced.Copied == 1 && await File.ReadAllTextAsync(conflict[0].DestinationPath) == "updated");

    var duplicatePath = Path.Combine(source, "copia_20260827.jpg");
    File.Copy(photoPath, duplicatePath);
    var duplicates = (await scanner.ScanAsync(new ScanOptions([source], Path.Combine(testRoot, "photos-2"), destination))).Items;
    Check("Detecta conteúdo repetido na origem", duplicates.Count(item => item.DuplicateKind == DuplicateKind.InSource) == 1);
    Check("Desmarca duplicado da origem", duplicates.Single(item => item.DuplicateKind == DuplicateKind.InSource).IsSelected == false);

    var secondSource = Path.Combine(testRoot, "second-source");
    Directory.CreateDirectory(secondSource);
    await File.WriteAllTextAsync(Path.Combine(secondSource, "VID_20260710.mp4"), "video");
    var multipleSources = (await scanner.ScanAsync(new ScanOptions([source, secondSource],
        Path.Combine(testRoot, "photos-3"), Path.Combine(testRoot, "videos-3")))).Items;
    Check("Analisa múltiplas pastas de origem", multipleSources.Count == 3);

    await TestSameNamesAsync(scanner, organizer);
    await TestReplaceAsync(scanner, organizer);
    await TestInterruptedCopyAsync(scanner, organizer);
    await TestUnreadableItemsAsync(scanner);
    await TestSameLengthAsync(scanner);
    await TestCancellationAsync(scanner, organizer);
    await TestEmbeddedDatesAsync();
    await TestChangeDateAsync(scanner, organizer);
    await TestWholeDriveAsync(scanner);
    await TestPhoneAsync(scanner, organizer);
}
finally
{
    if (Directory.Exists(testRoot)) Directory.Delete(testRoot, true);
}

if (failures.Count > 0)
{
    Console.Error.WriteLine($"{failures.Count} teste(s) falharam:");
    foreach (var failure in failures) Console.Error.WriteLine($"- {failure}");
    return 1;
}

Console.WriteLine("Todos os testes passaram.");
return 0;

// Fotos diferentes com o mesmo nome, como IMG_0001.jpg de duas câmeras.
async Task TestSameNamesAsync(MediaScanner scanner, MediaOrganizer organizer)
{
    var root = Path.Combine(testRoot, "same-names");
    var output = Path.Combine(root, "output");
    var date = new DateTime(2026, 5, 10, 12, 0, 0);
    await WriteAsync(Path.Combine(root, "in", "camera-a", "IMG_0001.jpg"), "camera A", date);
    await WriteAsync(Path.Combine(root, "in", "camera-b", "IMG_0001.jpg"), "camera B", date);
    var options = new ScanOptions([Path.Combine(root, "in")], output, output);

    var items = (await scanner.ScanAsync(options)).Items;
    Check("Dá destinos diferentes a fotos de mesmo nome", items.Select(item => item.DestinationPath).Distinct().Count() == 2);
    Check("Avisa que uma foto será renomeada", items.Count(item => item.IsRenamed && item.NeedsAttention) == 1);
    var copied = await organizer.CopyAsync(items, DuplicateAction.Skip);
    Check("Copia as duas fotos de mesmo nome", copied.Copied == 2 && copied.Skipped == 0 &&
        ReadAll(output).SequenceEqual(["camera A", "camera B"]));

    var again = (await scanner.ScanAsync(options)).Items;
    Check("Reconhece as duas fotos em uma nova análise", again.All(item => item.DuplicateKind == DuplicateKind.IdenticalAtDestination));
    var onlyB = (await scanner.ScanAsync(options with { SourceFolders = [Path.Combine(root, "in", "camera-b")] })).Items;
    Check("Reconhece a foto renomeada ao analisar só a sua pasta", onlyB[0].DuplicateKind == DuplicateKind.IdenticalAtDestination);
}

async Task TestReplaceAsync(MediaScanner scanner, MediaOrganizer organizer)
{
    foreach (var action in new[] { DuplicateAction.Replace, DuplicateAction.KeepBoth })
    {
        var root = Path.Combine(testRoot, $"conflict-{action}");
        var output = Path.Combine(root, "output");
        var date = new DateTime(2026, 5, 10, 12, 0, 0);
        await WriteAsync(Path.Combine(output, "2026", "05 - Maio", "IMG_0001.jpg"), "antiga", date);
        await WriteAsync(Path.Combine(root, "in", "a", "IMG_0001.jpg"), "camera A", date);
        await WriteAsync(Path.Combine(root, "in", "b", "IMG_0001.jpg"), "camera B", date);
        var items = (await scanner.ScanAsync(new ScanOptions([Path.Combine(root, "in")], output, output))).Items;
        var result = await organizer.CopyAsync(items, action);
        string[] expected = action == DuplicateAction.Replace ? ["camera A", "camera B"] : ["antiga", "camera A", "camera B"];
        Check($"Preserva as fotos do lote com {action}", result.Copied == 2 && ReadAll(output).SequenceEqual(expected));
        Check($"Usa nomes simples com {action}", Directory.GetFiles(output, "*", SearchOption.AllDirectories)
            .All(path => !path.Contains("(2) (2)")));
    }

    // Um arquivo surgiu no destino depois da análise, sem o usuário ter visto o conflito.
    var lateRoot = Path.Combine(testRoot, "late");
    var lateOutput = Path.Combine(lateRoot, "output");
    await WriteAsync(Path.Combine(lateRoot, "in", "IMG_0001.jpg"), "nova", new DateTime(2026, 5, 10));
    var late = (await scanner.ScanAsync(new ScanOptions([Path.Combine(lateRoot, "in")], lateOutput, lateOutput))).Items;
    await WriteAsync(late[0].DestinationPath, "surgiu depois", new DateTime(2026, 5, 10));
    await organizer.CopyAsync(late, DuplicateAction.Replace);
    Check("Não substitui arquivo que o usuário não viu", ReadAll(lateOutput).SequenceEqual(["nova", "surgiu depois"]));
}

async Task TestInterruptedCopyAsync(MediaScanner scanner, MediaOrganizer organizer)
{
    var root = Path.Combine(testRoot, "interrupted");
    var output = Path.Combine(root, "output");
    var input = Path.Combine(root, "in", "VID_20260510.mp4");
    var existing = Path.Combine(output, "2026", "05 - Maio", "VID_20260510.mp4");
    await WriteAsync(input, new string('n', 1_000_000), new DateTime(2026, 5, 10));
    await WriteAsync(existing, "antigo", new DateTime(2026, 5, 10));
    var items = (await scanner.ScanAsync(new ScanOptions([Path.Combine(root, "in")], output, output))).Items;

    // O bloqueio de um trecho deixa a cópia começar e a interrompe no meio.
    OrganizationResult result;
    using (var blocker = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
    {
        blocker.Lock(500_000, 100_000);
        result = await organizer.CopyAsync(items, DuplicateAction.Replace);
        blocker.Unlock(500_000, 100_000);
    }
    Check("Informa a cópia interrompida", result.Failed == 1 && result.Failures[0].Path == input);
    Check("Mantém o arquivo antigo se a substituição falhar", await File.ReadAllTextAsync(existing) == "antigo");
    Check("Não deixa arquivo incompleto no destino", Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length == 1);
}

async Task TestUnreadableItemsAsync(MediaScanner scanner)
{
    var root = Path.Combine(testRoot, "unreadable");
    var input = Path.Combine(root, "in");
    var locked = Path.Combine(input, "locked.jpg");
    var denied = Path.Combine(input, "denied");
    await WriteAsync(Path.Combine(input, "ok.jpg"), "ok", new DateTime(2026, 5, 10));
    await WriteAsync(Path.Combine(input, "sub", "ok2.jpg"), "ok2", new DateTime(2026, 5, 10));
    await WriteAsync(Path.Combine(denied, "hidden.jpg"), "hidden", new DateTime(2026, 5, 10));
    await WriteAsync(locked, "locked", new DateTime(2026, 5, 10));
    // Atalho de pasta que aponta para a própria origem.
    using (var process = System.Diagnostics.Process.Start("cmd.exe", $"/c mklink /J \"{Path.Combine(input, "loop")}\" \"{input}\""))
        await process.WaitForExitAsync();
    Check("Cria o atalho usado no teste", Directory.Exists(Path.Combine(input, "loop")));

    var folder = new DirectoryInfo(denied);
    var security = folder.GetAccessControl();
    var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
    security.AddAccessRule(rule);
    folder.SetAccessControl(security);
    try
    {
        using var blocker = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var result = await scanner.ScanAsync(new ScanOptions([input], Path.Combine(root, "out"), Path.Combine(root, "out")));
        Check("Continua a análise apesar de itens bloqueados",
            result.Items.Select(item => item.Name).Order().SequenceEqual(["ok.jpg", "ok2.jpg"]));
        Check("Informa os itens bloqueados", result.Issues.Select(issue => issue.Path).Order().SequenceEqual([denied, locked]));
    }
    finally
    {
        security.RemoveAccessRule(rule);
        folder.SetAccessControl(security);
        // A exclusão recursiva da pasta de testes falha em atalhos; sem recursão, só o atalho é removido.
        Directory.Delete(Path.Combine(input, "loop"));
    }
}

// Só arquivos do mesmo tamanho são comparados: os iguais precisam ser achados e os diferentes, preservados.
async Task TestSameLengthAsync(MediaScanner scanner)
{
    var root = Path.Combine(testRoot, "same-length");
    var output = Path.Combine(root, "output");
    var date = new DateTime(2026, 5, 10);
    await WriteAsync(Path.Combine(root, "in", "a.mp4"), new string('a', 3_000_000), date);
    await WriteAsync(Path.Combine(root, "in", "b.mp4"), new string('a', 2_999_999) + "b", date);
    await WriteAsync(Path.Combine(root, "in", "c.mp4"), new string('a', 3_000_000), date);
    await WriteAsync(Path.Combine(root, "in", "d.mp4"), "outro tamanho", date);
    var items = (await scanner.ScanAsync(new ScanOptions([Path.Combine(root, "in")], output, output))).Items;
    Check("Compara o conteúdo de arquivos do mesmo tamanho",
        items.Where(item => item.DuplicateKind == DuplicateKind.InSource).Select(item => item.Name).SequenceEqual(["c.mp4"]));
    Check("Guarda o tamanho de cada arquivo", items[0].Length == 3_000_000 && items[3].Length == 13);

    await WriteAsync(items[1].DestinationPath, new string('a', 3_000_000), date);
    var conflict = (await scanner.ScanAsync(new ScanOptions([Path.Combine(root, "in")], output, output))).Items;
    Check("Diferencia do destino um arquivo do mesmo tamanho", conflict[1].DuplicateKind == DuplicateKind.NameConflictAtDestination);
}

async Task TestCancellationAsync(MediaScanner scanner, MediaOrganizer organizer)
{
    var root = Path.Combine(testRoot, "cancellation");
    var output = Path.Combine(root, "output");
    for (var index = 0; index < 5; index++)
        await WriteAsync(Path.Combine(root, "in", $"foto-{index}.jpg"), $"foto {index}", new DateTime(2026, 5, 10));
    var options = new ScanOptions([Path.Combine(root, "in")], output, output);

    using var beforeScan = new CancellationTokenSource();
    beforeScan.Cancel();
    var scanCanceled = false;
    try { await scanner.ScanAsync(options, cancellationToken: beforeScan.Token); }
    catch (OperationCanceledException) { scanCanceled = true; }
    Check("Cancela a análise", scanCanceled);

    var items = (await scanner.ScanAsync(options)).Items;
    using var duringCopy = new CancellationTokenSource();
    var progress = new ImmediateProgress(value => { if (value.Current == 2) duringCopy.Cancel(); });
    var result = await organizer.CopyAsync(items, DuplicateAction.Skip, progress, duringCopy.Token);
    Check("Informa o que foi copiado antes do cancelamento", result.WasCanceled && result.Copied == 2 && result.Failed == 0);
    Check("Não deixa sobras ao cancelar", Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length == 2);

    var rest = await organizer.CopyAsync((await scanner.ScanAsync(options)).Items, DuplicateAction.Skip);
    Check("Continua de onde parou", !rest.WasCanceled && rest.Copied == 3 && ReadAll(output).Count() == 5);
}

async Task TestEmbeddedDatesAsync()
{
    var root = Path.Combine(testRoot, "dates");
    Directory.CreateDirectory(root);
    var photo = Path.Combine(root, "foto.jpg");
    await File.WriteAllBytesAsync(photo, Convert.FromBase64String(SamplePhoto));
    Check("Não troca dia e mês da data de captura",
        MediaScanner.ResolveDate(photo, MediaKind.Photo) == (new DateTime(2019, 5, 10, 14, 30, 0), DateSources.Capture));

    var recorded = new DateTime(2018, 7, 9, 15, 0, 0, DateTimeKind.Utc);
    var plain = await WriteVideoAsync("MVI_0001.mp4", MovieHeader(recorded));
    Check("Lê a data de gravação do vídeo",
        MediaScanner.ResolveDate(plain, MediaKind.Video) == (recorded.ToLocalTime(), DateSources.Recording));
    var named = await WriteVideoAsync("VID-20170304-WA0001.mp4", MovieHeader(recorded));
    Check("Prefere a data do nome à data regravada do vídeo",
        MediaScanner.ResolveDate(named, MediaKind.Video) == (new DateTime(2017, 3, 4), DateSources.FileName));
    var apple = await WriteVideoAsync("IMG_20170304.mov", MovieHeader(recorded), AppleMetadata("2016-02-03T23:30:00-0300"));
    Check("Usa o horário local gravado pelo iPhone",
        MediaScanner.ResolveDate(apple, MediaKind.Video) == (new DateTime(2016, 2, 3, 23, 30, 0), DateSources.Recording));

    var timed = await WriteVideoAsync("com-duracao.mp4", MovieHeader(recorded, seconds: 83));
    Check("Lê a duração do vídeo", VideoDateReader.ReadDuration(timed) == TimeSpan.FromSeconds(83));
    Check("Aceita vídeo sem duração", VideoDateReader.ReadDuration(plain) is null);

    var empty = await WriteVideoAsync("sem-data.mp4", MovieHeader(null));
    Check("Ignora data vazia no vídeo", MediaScanner.ResolveDate(empty, MediaKind.Video).Source == DateSources.Modified);
    var broken = Path.Combine(root, "quebrado.mp4");
    await File.WriteAllBytesAsync(broken, [0, 0, 0, 200, .. "moov"u8, 0, 0, 0, 1, .. "mvhd"u8]);
    Check("Aceita vídeo danificado", MediaScanner.ResolveDate(broken, MediaKind.Video).Source == DateSources.Modified &&
        VideoDateReader.ReadDuration(broken) is null);

    async Task<string> WriteVideoAsync(string name, params byte[][] movieContent)
    {
        var path = Path.Combine(root, name);
        await File.WriteAllBytesAsync(path, [.. Box("ftyp", "isom"u8.ToArray()), .. Box("mdat", new byte[5000]), .. Box("moov", [.. movieContent.SelectMany(part => part)])]);
        return path;
    }

    static byte[] Box(string type, byte[] content) => [.. Number(content.Length + 8), .. Encoding.Latin1.GetBytes(type), .. content];

    static byte[] Number(long value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)value);
        return bytes;
    }

    static byte[] MovieHeader(DateTime? date, int seconds = 0) => Box("mvhd",
        [0, 0, 0, 0, .. Number(date is { } value ? (long)(value - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds : 0), .. Number(0), .. Number(600), .. Number(seconds * 600L), .. new byte[80]]);

    static byte[] AppleMetadata(string date)
    {
        var maker = Encoding.UTF8.GetBytes("com.apple.quicktime.make");
        var creation = Encoding.UTF8.GetBytes("com.apple.quicktime.creationdate");
        byte[] keys = [0, 0, 0, 0, .. Number(2), .. Box("mdta", maker), .. Box("mdta", creation)];
        byte[] data = Box("data", [.. Number(1), .. Number(0), .. Encoding.UTF8.GetBytes(date)]);
        byte[] values = [.. Number(data.Length + 8), .. Number(2), .. data];
        return Box("meta", [.. Box("hdlr", new byte[25]), .. Box("keys", keys), .. Box("ilst", values)]);
    }
}

async Task TestChangeDateAsync(MediaScanner scanner, MediaOrganizer organizer)
{
    var root = Path.Combine(testRoot, "change-date");
    var output = Path.Combine(root, "output");
    await WriteAsync(Path.Combine(root, "in", "a", "scan.jpg"), "foto A", new DateTime(2026, 5, 10));
    await WriteAsync(Path.Combine(root, "in", "b", "scan.jpg"), "foto B", new DateTime(2026, 6, 10));
    await WriteAsync(Path.Combine(root, "in", "c", "outra.jpg"), "foto C", new DateTime(2026, 6, 10));
    await WriteAsync(Path.Combine(output, "1998", "12 - Dezembro", "outra.jpg"), "foto C", new DateTime(1998, 12, 25));
    var options = new ScanOptions([Path.Combine(root, "in")], output, output);
    var items = (await scanner.ScanAsync(options)).Items;

    await scanner.ChangeDateAsync(items, items, new DateTime(1998, 12, 25), options);
    Check("Corrige a data e a pasta de destino", items.All(item => item.Date.Date == new DateTime(1998, 12, 25) &&
        item.DateSource == DateSources.Manual && item.DestinationPath.Contains(Path.Combine("1998", "12 - Dezembro"))));
    Check("Evita nomes repetidos após a correção", items.Select(item => item.DestinationPath).Distinct().Count() == 3 &&
        items.Count(item => item.IsRenamed) == 1);
    Check("Reconhece arquivo já copiado após a correção", items[2] is { DuplicateKind: DuplicateKind.IdenticalAtDestination, IsSelected: false });
    var result = await organizer.CopyAsync(items, DuplicateAction.Skip);
    Check("Copia com a data corrigida", result.Copied == 2 && ReadAll(Path.Combine(output, "1998")).Count() == 3);
    Check("Não altera o original", File.GetLastWriteTime(Path.Combine(root, "in", "a", "scan.jpg")) == new DateTime(2026, 5, 10));
}

async Task TestPhoneAsync(MediaScanner scanner, MediaOrganizer organizer)
{
    var output = Path.Combine(testRoot, "phone");
    var jpeg = Convert.FromBase64String(SamplePhoto);
    // Em um HEIC, o bloco EXIF vem depois de um cabeçalho e de uma lista que também cita "Exif".
    var exifStart = jpeg.AsSpan().IndexOf("Exif\0\0"u8);
    byte[] heic = [.. Box("ftyp", "heic"u8.ToArray()), .. "infeExif\0"u8, .. new byte[70_000], .. jpeg.AsSpan(exifStart, 200)];
    var modified = new DateTime(2026, 1, 2, 8, 0, 0);
    var captured = new DateTime(2019, 5, 10, 14, 30, 0);
    var camera = new FakeFolder("Celular/Memória/DCIM/Camera",
        File("IMG_1.jpg", jpeg), File("IMG_1.HEIC", heic), File("20260304_101500.mp4", [1, 2, 3]), File("MOV_9.mov", [4, 5], capture: modified.AddYears(-3)),
        File("sem-data.png", [6]), File("notas.txt", [7]));
    var phone = new FakePhone(new FakeFolder("Celular", new FakeFolder("Celular/Memória",
        new FakeFolder("Celular/Memória/DCIM", camera, new FakeFolder("Celular/Memória/DCIM/.thumbnails", File("mini.jpg", jpeg))),
        new FakeFolder("Celular/Memória/Android", new FakeFolder("Celular/Memória/Android/data", File("app.jpg", jpeg)),
            new FakeFolder("Celular/Memória/Android/media", File("IMG-20260203-WA0001.jpg", [8]))),
        new FakeFolder("Celular/Memória/Quebrada") { Fails = true })));
    var options = new ScanOptions([], output, output, PortableSources: [phone]);

    var result = await scanner.ScanAsync(options);
    var byName = result.Items.ToDictionary(item => item.Name);
    Check("Lê o celular inteiro, sem miniaturas nem dados de aplicativos", byName.Keys.Order(StringComparer.Ordinal).SequenceEqual(
        new[] { "20260304_101500.mp4", "IMG-20260203-WA0001.jpg", "IMG_1.HEIC", "IMG_1.jpg", "MOV_9.mov", "sem-data.png" }.Order(StringComparer.Ordinal)));
    Check("Avisa sobre pasta do celular que falhou", result.Issues.Count == 1 && result.Issues[0].Path.EndsWith("Quebrada"));
    Check("Lê a data de captura no JPEG e no HEIC do celular", new[] { "IMG_1.jpg", "IMG_1.HEIC" }.All(name =>
        byName[name].Date == captured && byName[name].DateSource == DateSources.Capture));
    Check("Usa a data informada pelo celular nos vídeos sem data no nome", byName["MOV_9.mov"] is { DateSource: DateSources.Device, HasUncertainDate: false } &&
        byName["20260304_101500.mp4"].DateSource == DateSources.FileName);
    Check("Pede conferência quando só há a data de modificação", byName["sem-data.png"].HasUncertainDate);

    var copied = await organizer.CopyAsync(result.Items, DuplicateAction.Skip);
    var copyPath = byName["IMG_1.jpg"].DestinationPath;
    Check("Copia do celular", copied.Copied == 6 && (await System.IO.File.ReadAllBytesAsync(copyPath)).SequenceEqual(jpeg) &&
        System.IO.File.GetLastWriteTime(copyPath) == modified);
    var again = await scanner.ScanAsync(options);
    Check("Reconhece o que já veio do celular", again.Items.All(item => item is { DuplicateKind: DuplicateKind.IdenticalAtDestination, IsSelected: false }));

    var truncated = new FakePhone(new FakeFolder("Celular", new FakeFile("Celular/IMG_20260506.jpg", [1, 2, 3], modified, null, reportedLength: 9)));
    var truncatedItems = (await scanner.ScanAsync(options with { PortableSources = [truncated] })).Items;
    var failed = await organizer.CopyAsync(truncatedItems, DuplicateAction.Skip);
    Check("Não deixa arquivo incompleto quando o celular é desligado", failed is { Copied: 0, Failed: 1 } &&
        !System.IO.File.Exists(truncatedItems[0].DestinationPath) && Directory.GetFiles(output, "*.tmp", SearchOption.AllDirectories).Length == 0);

    var lost = new FakePhone(new FakeFolder("Celular", new FakeFile("Celular/a.jpg", [], modified, null) { IsLost = true }, File("20260304.jpg", [1])));
    var stopped = false;
    try { await scanner.ScanAsync(options with { PortableSources = [lost] }); }
    catch (PortableSourceException ex) { stopped = ex.IsConnectionLost; }
    Check("Interrompe a análise quando o celular para de responder", stopped);

    FakeFile File(string name, byte[] content, DateTime? capture = null) => new($"Celular/Memória/DCIM/Camera/{name}", content, modified, capture);
    static byte[] Box(string type, byte[] content) => [0, 0, 0, (byte)(content.Length + 8), .. Encoding.Latin1.GetBytes(type), .. content];
}

async Task TestWholeDriveAsync(MediaScanner scanner)
{
    var root = Path.Combine(testRoot, "drive");
    var date = new DateTime(2026, 5, 10);
    string[] expected = ["DCIM/Camera/a.jpg", "Android/media/com.whatsapp/WhatsApp Images/b.jpg", "Windows.old/Users/c.jpg", "Projetos/Windows/d.jpg"];
    string[] ignored = ["$RECYCLE.BIN/e.jpg", "Windows/Web/f.jpg", "Program Files/App/g.png", "Users/Ana/AppData/Local/h.jpg", "DCIM/.thumbnails/i.jpg",
        "Android/data/app/j.jpg", "DCIM/Camera/._a.jpg", "Organizadas/2026/k.jpg"];
    foreach (var file in expected.Concat(ignored)) await WriteAsync(Path.Combine(root, file), file, date);
    File.SetAttributes(Path.Combine(root, "$RECYCLE.BIN"), FileAttributes.Hidden | FileAttributes.System);

    var folderItems = (await scanner.ScanAsync(new ScanOptions([root], Path.Combine(root, "Organizadas"), Path.Combine(root, "Organizadas")))).Items;
    Check("Em uma pasta comum, só ignora o destino e os arquivos do macOS", folderItems.Count == expected.Length + ignored.Length - 2);

    // Uma letra de unidade provisória faz a pasta parecer um pen-drive.
    var letter = Enumerable.Range('G', 'Z' - 'G' + 1).Select(code => $"{(char)code}:").First(drive => !Directory.Exists(drive + "\\"));
    await RunAsync("subst", letter, root);
    try
    {
        var drive = letter + "\\";
        var result = await scanner.ScanAsync(new ScanOptions([drive], Path.Combine(drive, "Organizadas"), Path.Combine(drive, "Organizadas")));
        Check("Em um disco inteiro, ignora lixeira, sistema, programas e miniaturas", result.Issues.Count == 0 &&
            result.Items.Select(item => Path.GetRelativePath(drive, item.SourcePath).Replace('\\', '/')).Order(StringComparer.Ordinal)
                .SequenceEqual(expected.Order(StringComparer.Ordinal)));
    }
    finally { await RunAsync("subst", letter, "/D"); }

    static async Task RunAsync(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { CreateNoWindow = true })!;
        await process.WaitForExitAsync();
    }
}

static async Task WriteAsync(string path, string content, DateTime modified)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    await File.WriteAllTextAsync(path, content);
    File.SetLastWriteTime(path, modified);
}

static IEnumerable<string> ReadAll(string folder) =>
    Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(File.ReadAllText).Order(StringComparer.Ordinal);

void Check(string name, bool condition)
{
    Console.WriteLine($"{(condition ? "OK" : "FALHOU")} — {name}");
    if (!condition) failures.Add(name);
}

sealed class ImmediateProgress(Action<(int Current, int Total)> report) : IProgress<(int Current, int Total)>
{
    public void Report((int Current, int Total) value) => report(value);
}

sealed class FakePhone(FakeFolder root) : IPortableSource
{
    public PortableFolder Open() => root;
}

sealed class FakeFolder(string path, params object[] children) : PortableFolder(path)
{
    public bool Fails { get; init; }
    public override PortableListing Read(CancellationToken cancellationToken) => Fails
        ? throw new PortableSourceException("falhou")
        : new([.. children.OfType<PortableFolder>()], [.. children.OfType<PortableFile>()]);
}

sealed class FakeFile(string path, byte[] content, DateTime modified, DateTime? capture, long? reportedLength = null)
    : PortableFile(path, reportedLength ?? content.Length, modified, capture)
{
    public bool IsLost { get; init; }
    public override Stream OpenRead() => IsLost ? throw new PortableSourceException("parou") { IsConnectionLost = true } : new MemoryStream(content, false);
    public override Stream? OpenThumbnail() => null;
}
