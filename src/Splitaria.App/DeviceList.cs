using System.IO;

namespace Splitaria.App;

/// <summary>Celular, disco, pen-drive ou cartão que pode ser lido por inteiro.</summary>
/// <param name="Source">Raiz do disco ou chave do celular.</param>
internal sealed record DeviceChoice(string Source, string Label);

internal static class DeviceList
{
    /// <summary>Lista os aparelhos ligados agora, com os celulares primeiro. Pode demorar: um HD parado precisa voltar a girar.</summary>
    public static IReadOnlyList<DeviceChoice> Read()
    {
        var windowsDrive = Path.GetPathRoot(Environment.SystemDirectory);
        var drives = DriveInfo.GetDrives()
            .Where(drive => drive.DriveType is DriveType.Removable or DriveType.Fixed && drive.IsReady)
            // O Google Drive se apresenta como disco, mas lê-lo por inteiro baixaria a nuvem toda.
            .Where(drive => !drive.VolumeLabel.StartsWith("Google Drive", StringComparison.OrdinalIgnoreCase))
            // Pen-drives e cartões primeiro; o disco do Windows, que raramente é o procurado, por último.
            .OrderBy(drive => drive.Name == windowsDrive ? 2 : drive.DriveType == DriveType.Removable ? 0 : 1)
            .ThenBy(drive => drive.Name, StringComparer.OrdinalIgnoreCase)
            .Select(drive => new DeviceChoice(drive.Name, NameOf(drive)));
        return [.. PhoneSource.ReadConnected().Select(phone => new DeviceChoice(phone, PhoneSource.NameOf(phone))), .. drives];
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
