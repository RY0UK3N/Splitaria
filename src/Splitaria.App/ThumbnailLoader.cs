using Splitaria.Core;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Splitaria.App;

/// <param name="Image">Nulo quando nem o Windows nem o Splitaria conseguem abrir o arquivo.</param>
internal sealed record Thumbnail(BitmapSource? Image, TimeSpan? Duration);

/// <summary>
/// Gera miniaturas em segundo plano, começando pelas pedidas por último: ao rolar a tela, o que está à vista vem primeiro.
/// </summary>
internal static class ThumbnailLoader
{
    private const int Side = 384;
    private const int CacheCapacity = 240;
    private const int WorkerCount = 3;

    private static readonly Lock CacheLock = new();
    private static readonly Dictionary<string, LinkedListNode<(string Path, Thumbnail Thumbnail)>> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<(string Path, Thumbnail Thumbnail)> RecentlyUsed = new();
    private static readonly object QueueLock = new();
    private static readonly Stack<Request> Queue = new();
    private static int _cacheVersion;
    private static bool _workersStarted;

    internal sealed class Request(MediaItem item, Action<Thumbnail> completed)
    {
        private volatile bool _canceled;
        public MediaItem Item { get; } = item;
        public Action<Thumbnail> Completed { get; } = completed;
        public bool IsCanceled => _canceled;
        public void Cancel() => _canceled = true;
    }

    public static Thumbnail? GetCached(string path)
    {
        lock (CacheLock)
        {
            if (!Cache.TryGetValue(path, out var node)) return null;
            RecentlyUsed.Remove(node);
            RecentlyUsed.AddFirst(node);
            return node.Value.Thumbnail;
        }
    }

    /// <summary>Pede uma miniatura; a resposta chega na thread da interface.</summary>
    public static Request Load(MediaItem item, Action<Thumbnail> completed)
    {
        var request = new Request(item, completed);
        lock (QueueLock)
        {
            if (!_workersStarted) StartWorkers();
            Queue.Push(request);
            Monitor.Pulse(QueueLock);
        }
        return request;
    }

    /// <summary>Esquece as miniaturas: entre duas análises os arquivos podem ter mudado.</summary>
    public static void Clear()
    {
        lock (CacheLock)
        {
            _cacheVersion++;
            Cache.Clear();
            RecentlyUsed.Clear();
        }
    }

    private static void StartWorkers()
    {
        _workersStarted = true;
        for (var index = 0; index < WorkerCount; index++)
        {
            var worker = new Thread(Work) { IsBackground = true, Name = "Miniaturas", Priority = ThreadPriority.BelowNormal };
            // Os geradores de miniatura do Windows esperam este tipo de thread.
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }
    }

    private static void Work()
    {
        while (true)
        {
            Request request;
            lock (QueueLock)
            {
                while (Queue.Count == 0) Monitor.Wait(QueueLock);
                request = Queue.Pop();
            }
            if (request.IsCanceled) continue;
            int version;
            lock (CacheLock) version = _cacheVersion;
            var thumbnail = GetCached(request.Item.SourcePath) ?? Create(request.Item);
            Remember(request.Item.SourcePath, thumbnail, version);
            Application.Current?.Dispatcher.BeginInvoke(() => { if (!request.IsCanceled) request.Completed(thumbnail); });
        }
    }

    private static void Remember(string path, Thumbnail thumbnail, int version)
    {
        lock (CacheLock)
        {
            if (version != _cacheVersion || Cache.ContainsKey(path)) return;
            Cache[path] = RecentlyUsed.AddFirst((path, thumbnail));
            if (RecentlyUsed.Count <= CacheCapacity) return;
            Cache.Remove(RecentlyUsed.Last!.Value.Path);
            RecentlyUsed.RemoveLast();
        }
    }

    private static Thumbnail Create(MediaItem item)
    {
        if (item.Source is PortableFile portable)
            // A miniatura dos celulares é pequena e vem sem rotação: para fotos, serve só de reserva.
            return new Thumbnail((item.Kind == MediaKind.Photo ? FromFile(item) : null) ?? FromDevice(portable), null);
        if (item.Kind == MediaKind.Video)
            return new Thumbnail(FromWindows(item.SourcePath), VideoDateReader.ReadDuration(item.SourcePath));
        // A miniatura do Windows perde a transparência, que viraria fundo preto.
        var mayBeTransparent = Path.GetExtension(item.SourcePath).ToLowerInvariant() is ".png" or ".gif" or ".webp";
        return new Thumbnail(mayBeTransparent
            ? FromFile(item) ?? FromWindows(item.SourcePath)
            : FromWindows(item.SourcePath) ?? FromFile(item), null);
    }

    private static BitmapSource? FromFile(MediaItem item)
    {
        try { return PhotoLoader.Load(item.Source, Side); }
        // Arquivos danificados geram erros variados do Windows; a miniatura mostra o nome no lugar da imagem.
        catch (Exception) { return null; }
    }

    private static BitmapSource? FromDevice(PortableFile file)
    {
        try
        {
            using var remote = file.OpenThumbnail();
            if (remote is null) return null;
            using var memory = new MemoryStream();
            remote.CopyTo(memory);
            memory.Position = 0;
            return PhotoLoader.Load(memory, Side);
        }
        catch (Exception) { return null; }
    }

    /// <summary>Usa a mesma miniatura do Explorador de Arquivos, que inclui vídeos e formatos com extensão instalada.</summary>
    private static BitmapSource? FromWindows(string path)
    {
        IShellItemImageFactory? factory = null;
        var handle = IntPtr.Zero;
        try
        {
            var id = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref id, out factory) != 0 || factory is null) return null;
            if (factory.GetImage(new NativeSize { Width = Side, Height = Side }, ThumbnailOnly, out handle) != 0 || handle == IntPtr.Zero) return null;
            var image = Imaging.CreateBitmapSourceFromHBitmap(handle, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        // Os geradores são de terceiros e podem falhar de qualquer forma.
        catch (Exception) { return null; }
        finally
        {
            if (handle != IntPtr.Zero) DeleteObject(handle);
            if (factory is not null) Marshal.ReleaseComObject(factory);
        }
    }

    private const int ThumbnailOnly = 0x8;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize { public int Width; public int Height; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(NativeSize size, int flags, out IntPtr bitmap);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? item);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr handle);
}
