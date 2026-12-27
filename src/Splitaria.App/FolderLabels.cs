using Splitaria.Core;
using System.Globalization;
using System.IO;
using System.Windows.Data;

namespace Splitaria.App;

/// <summary>Nomes curtos de pastas para a tela; o caminho completo fica ao lado ou na dica.</summary>
internal static class FolderLabels
{
    public static string NameOf(string path)
    {
        if (PhoneSource.IsKey(path)) return PhoneSource.NameOf(path);
        if (path.Length == 3 && ScanOptions.IsWholeDrive(path)) return DeviceList.NameOf(path);
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        // No disco estas pastas se chamam Pictures e Videos, mas o Windows mostra o nome traduzido.
        if (IsSpecial(trimmed, Environment.SpecialFolder.MyPictures)) return "Imagens";
        if (IsSpecial(trimmed, Environment.SpecialFolder.MyVideos)) return "Vídeos";
        var name = Path.GetFileName(trimmed);
        return name.Length > 0 ? name : trimmed;
    }

    public static string OfSources(IReadOnlyList<string> folders) => folders.Count switch
    {
        0 => "Nenhuma pasta",
        1 => NameOf(folders[0]),
        2 => $"{NameOf(folders[0])} e {NameOf(folders[1])}",
        _ => $"{NameOf(folders[0])} e mais {folders.Count - 1}"
    };

    public static string OfDestinations(string photos, string videos) =>
        string.Equals(photos, videos, StringComparison.OrdinalIgnoreCase) ? NameOf(photos) : $"{NameOf(photos)} e {NameOf(videos)}";

    private static bool IsSpecial(string path, Environment.SpecialFolder folder) =>
        string.Equals(path, Environment.GetFolderPath(folder), StringComparison.OrdinalIgnoreCase);
}

/// <summary>Segunda linha de cada origem: o caminho da pasta ou, sem um caminho para mostrar, o tipo do aparelho.</summary>
public sealed class FolderDetailConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is not string path ? "" : PhoneSource.IsKey(path) ? "Celular ou câmera" : path;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class FolderNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string path ? FolderLabels.NameOf(path) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
