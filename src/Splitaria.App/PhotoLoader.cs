using Splitaria.Core;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Splitaria.App;

/// <summary>Abre fotos já na posição certa: celulares gravam a imagem deitada e anotam como ela deve ser girada.</summary>
internal static class PhotoLoader
{
    /// <param name="maximumSide">Maior lado em pixels; zero mantém o tamanho original.</param>
    public static BitmapSource Load(SourceFile file, int maximumSide = 0)
    {
        if (file is not PortableFile)
        {
            using var local = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Load(local, maximumSide);
        }
        // Do celular só dá para ler em sequência, e abrir uma imagem exige ir e voltar no arquivo.
        using var memory = new MemoryStream();
        using (var remote = file.OpenRead()) remote.CopyTo(memory);
        memory.Position = 0;
        return Load(memory, maximumSide);
    }

    public static BitmapSource Load(Stream stream, int maximumSide = 0)
    {
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var orientation = ReadOrientation(frame);
        var (width, height) = (frame.PixelWidth, frame.PixelHeight);

        stream.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        if (maximumSide > 0 && Math.Max(width, height) > maximumSide)
        {
            if (width >= height) bitmap.DecodePixelWidth = maximumSide;
            else bitmap.DecodePixelHeight = maximumSide;
        }
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        if (CreateTransform(orientation) is not { } transform) return bitmap;

        var upright = new TransformedBitmap(bitmap, transform);
        upright.Freeze();
        return upright;
    }

    private static int ReadOrientation(BitmapFrame frame)
    {
        // Só JPEG e TIFF: nos demais formatos o próprio Windows já entrega a imagem girada.
        foreach (var query in new[] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}" })
        {
            try { if ((frame.Metadata as BitmapMetadata)?.GetQuery(query) is ushort value) return value; }
            // Cada formato de imagem recusa as consultas dos outros com um erro.
            catch (Exception) { }
        }
        return 1;
    }

    private static Transform? CreateTransform(int orientation)
    {
        var (angle, mirrored) = orientation switch
        {
            2 => (0, true),
            3 => (180, false),
            4 => (180, true),
            5 => (90, true),
            6 => (90, false),
            7 => (270, true),
            8 => (270, false),
            _ => (0, false)
        };
        if (angle == 0 && !mirrored) return null;
        var transform = new TransformGroup();
        transform.Children.Add(new RotateTransform(angle));
        if (mirrored) transform.Children.Add(new ScaleTransform(-1, 1));
        transform.Freeze();
        return transform;
    }
}
