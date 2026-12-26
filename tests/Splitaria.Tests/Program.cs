using Splitaria.Core;
using System.Security.AccessControl;
using System.Security.Principal;

var failures = new List<string>();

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
