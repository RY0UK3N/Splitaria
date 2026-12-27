using MediaDevices;
using Splitaria.Core;
using System.IO;

namespace Splitaria.App;

/// <summary>
/// Celular ou câmera ligado pelo cabo, aberto somente para leitura. Funciona com Android e iPhone,
/// que o Windows apresenta do mesmo jeito, sem letra de unidade.
/// </summary>
internal sealed class PhoneSource(string id, string name) : IPortableSource
{
    private const string KeyPrefix = "celular:";
    private const int MaximumFailures = 3;

    // Um aparelho só atende um arquivo por vez: miniaturas, prévias e cópias esperam a sua vez.
    private readonly SemaphoreSlim _transfer = new(1);
    private int _consecutiveFailures;

    /// <summary>Texto que representa o celular na lista de origens e nas preferências.</summary>
    public static string KeyOf(string id, string name) => $"{KeyPrefix}{id}|{name}";
    public static bool IsKey(string source) => source.StartsWith(KeyPrefix, StringComparison.Ordinal);
    public static string NameOf(string key) => key[(key.IndexOf('|') + 1)..];
    private static string IdOf(string key) => key[KeyPrefix.Length..key.IndexOf('|')];
    public static PhoneSource FromKey(string key) => new(IdOf(key), NameOf(key));

    /// <summary>Celulares ligados agora, como chaves de <see cref="KeyOf"/>.</summary>
    public static IReadOnlyList<string> ReadConnected()
    {
        try
        {
            return (MediaDeviceManager.Instance.GetDevices() ?? [])
                // Pen-drives também aparecem aqui, mas já são oferecidos como discos.
                .Where(device => !device.DeviceId.Contains("wpdbusenum", StringComparison.OrdinalIgnoreCase))
                .Select(device => KeyOf(device.DeviceId, DescribeDevice(device))).ToArray();
        }
        // Edições do Windows sem os recursos de mídia não têm este serviço.
        catch (Exception) { return []; }
    }

    public static bool IsConnected(string key) =>
        ReadConnected().Any(connected => string.Equals(IdOf(connected), IdOf(key), StringComparison.OrdinalIgnoreCase));

    private static string DescribeDevice(MediaDevice device)
    {
        var name = string.IsNullOrWhiteSpace(device.FriendlyName) ? device.Description : device.FriendlyName;
        return string.IsNullOrWhiteSpace(name) ? "Celular" : ToFileName(name.Trim());
    }

    public PortableFolder Open()
    {
        const string help = "Desbloqueie a tela e tente de novo.\n\nNo Android, toque na notificação do USB e escolha Transferir arquivos.\nNo iPhone, toque em Confiar.";
        try
        {
            var device = (MediaDeviceManager.Instance.GetDevices() ?? [])
                .FirstOrDefault(device => string.Equals(device.DeviceId, id, StringComparison.OrdinalIgnoreCase))
                ?? throw new PortableSourceException($"{name} não está ligado ao computador. Conecte o cabo e tente de novo.");
            device.Connect(MediaDeviceAccess.GenericRead, MediaDeviceShare.Default, false);
            var root = new Folder(this, device.GetRootDirectory(), name);
            // Um celular bloqueado aparece ligado, mas vazio: seguir em frente pareceria que não há fotos nele.
            if (root.Read(CancellationToken.None).Folders.Count == 0) throw new PortableSourceException($"{name} não mostrou os arquivos. {help}");
            return root;
        }
        catch (Exception ex) when (ex is not PortableSourceException) { throw new PortableSourceException($"Não foi possível ler {name}. {help}", ex); }
    }

    /// <summary>Nomes do Android podem ter sinais que o Windows não aceita em arquivos.</summary>
    private static string ToFileName(string name) => string.Join('_', name.Split(Path.GetInvalidFileNameChars()));

    private Stream OpenFile(Func<Stream> open)
    {
        // Sem isto, um cabo solto no meio da cópia faria cada arquivo restante esperar a sua própria falha.
        if (Volatile.Read(ref _consecutiveFailures) >= MaximumFailures) throw CreateLostException(null, isConnectionLost: true);
        _transfer.Wait();
        try { return new TransferStream(this, Attempt(open)); }
        catch
        {
            _transfer.Release();
            throw;
        }
    }

    private T Attempt<T>(Func<T> action)
    {
        try
        {
            var result = action();
            Volatile.Write(ref _consecutiveFailures, 0);
            return result;
        }
        // A biblioteca e os drivers de cada fabricante sinalizam a mesma falha com exceções diferentes.
        catch (Exception ex)
        {
            var isConnectionLost = Interlocked.Increment(ref _consecutiveFailures) >= MaximumFailures;
            throw CreateLostException(ex, isConnectionLost);
        }
    }

    private static PortableSourceException CreateLostException(Exception? cause, bool isConnectionLost) => isConnectionLost
        ? new("O celular parou de responder. Desconecte e conecte o cabo, desbloqueie a tela, permita a transferência de arquivos e tente de novo.", cause) { IsConnectionLost = true }
        : new("o celular não entregou o arquivo", cause);

    private sealed class Folder(PhoneSource source, MediaDirectoryInfo directory, string path) : PortableFolder(path)
    {
        public override PortableListing Read(CancellationToken cancellationToken)
        {
            // Com o filtro, a biblioteca avisa quando um item falha; sem ele, o item some da lista em silêncio.
            try { return CreateListing(directory.EnumerateFileSystemInfos("*"), false, cancellationToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                try { return CreateListing(directory.EnumerateFileSystemInfos(), true, cancellationToken); }
                catch (Exception fallback) when (fallback is not OperationCanceledException) { throw CreateLostException(fallback, isConnectionLost: false); }
            }
        }

        private PortableListing CreateListing(IEnumerable<MediaFileSystemInfo> entries, bool isIncomplete, CancellationToken cancellationToken)
        {
            var folders = new List<PortableFolder>();
            var files = new List<PortableFile>();
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(entry.Name)) continue;
                var path = System.IO.Path.Combine(Path, ToFileName(entry.Name));
                if (entry is MediaDirectoryInfo child) folders.Add(new Folder(source, child, path));
                else if (entry is MediaFileInfo file) files.Add(new PhoneFile(source, file, path));
            }
            return new PortableListing(folders, files, isIncomplete);
        }
    }

    private sealed class PhoneFile(PhoneSource source, MediaFileInfo file, string path)
        : PortableFile(path, (long)file.Length, file.LastWriteTime, file.DateAuthored ?? file.CreationTime)
    {
        public override Stream OpenRead() => source.OpenFile(file.OpenRead);

        public override Stream? OpenThumbnail()
        {
            try { return source.OpenFile(file.OpenThumbnail); }
            // Nem todo arquivo tem miniatura, e isso não quer dizer que o celular foi desligado.
            catch (PortableSourceException)
            {
                Volatile.Write(ref source._consecutiveFailures, 0);
                return null;
            }
        }
    }

    /// <summary>
    /// Lê um arquivo do celular e libera o aparelho para o próximo quando é fechado. Fechar no meio travaria a conexão
    /// de alguns aparelhos até o cabo ser religado; por isso o resto é lido e descartado em segundo plano.
    /// </summary>
    private sealed class TransferStream(PhoneSource source, Stream inner) : Stream
    {
        private bool _isClosed;
        private bool _isFinished;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = 0;
            try { read = source.Attempt(() => inner.Read(buffer, offset, count)); }
            finally { _isFinished = read == 0; }
            return read;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_isClosed)
            {
                _isClosed = true;
                if (_isFinished) Finish();
                else Task.Run(() =>
                {
                    try
                    {
                        var buffer = new byte[1024 * 1024];
                        while (inner.Read(buffer, 0, buffer.Length) > 0) { }
                    }
                    catch (Exception) { }
                    Finish();
                });
            }
            base.Dispose(disposing);
        }

        private void Finish()
        {
            try { inner.Dispose(); }
            catch (Exception) { }
            finally { source._transfer.Release(); }
        }
    }
}
