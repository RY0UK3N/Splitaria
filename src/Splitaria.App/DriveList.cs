using System.IO;

namespace Splitaria.App;

/// <summary>Disco, pen-drive ou cartão que pode ser lido por inteiro.</summary>
internal sealed record DriveChoice(string Path, string Label);

internal static class DriveList
{
    /// <summary>Lista os discos ligados agora. Pode demorar: um HD parado precisa voltar a girar.</summary>
    public static IReadOnlyList<DriveChoice> Read()
    {
        var windowsDrive = Path.GetPathRoot(Environment.SystemDirectory);
        return DriveInfo.GetDrives()
            .Where(drive => drive.DriveType is DriveType.Removable or DriveType.Fixed && drive.IsReady)
            // Pen-drives e cartões primeiro; o disco do Windows, que raramente é o procurado, por último.
            .OrderBy(drive => drive.Name == windowsDrive ? 2 : drive.DriveType == DriveType.Removable ? 0 : 1)
            .ThenBy(drive => drive.Name, StringComparer.OrdinalIgnoreCase)
            .Select(drive => new DriveChoice(drive.Name, NameOf(drive))).ToArray();
    }

    /// <summary>Nome dado ao disco e a letra dele, como "Viagem (E:)".</summary>
    public static string NameOf(string root) => NameOf(new DriveInfo(root));

    private static string NameOf(DriveInfo drive)
    {
        var letter = Path.TrimEndingDirectorySeparator(drive.Name).TrimEnd('\\');
        try
        {
            var name = drive.VolumeLabel.Length > 0 ? drive.VolumeLabel : drive.DriveType == DriveType.Removable ? "Pen-drive" : "Disco";
            return $"{name} ({letter})";
        }
        // Desligado depois de escolhido, por exemplo.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"Disco ({letter})"; }
    }
}
