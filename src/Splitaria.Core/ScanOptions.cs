using System.IO;

namespace Splitaria.Core;

public sealed record ScanOptions(
    IReadOnlyCollection<string> SourceFolders,
    string PhotoDestination,
    string VideoDestination,
    bool IncludeSubfolders = true,
    FolderPattern FolderPattern = FolderPattern.YearAndNamedMonth,
    IReadOnlyCollection<IPortableSource>? PortableSources = null)
{
    /// <summary>Indica se a origem é um disco, pen-drive ou cartão inteiro, e não uma pasta.</summary>
    public static bool IsWholeDrive(string folder) =>
        Path.GetPathRoot(folder) is { Length: > 0 } root && string.Equals(root, folder, StringComparison.OrdinalIgnoreCase);
}

public enum FolderPattern
{
    YearAndNamedMonth,
    YearAndNumericMonth,
    YearOnly,
    YearAndYearMonth,
    YearAndFullDate,
    FlatYearAndNamedMonth,
    FlatYearAndNumericMonth
}
