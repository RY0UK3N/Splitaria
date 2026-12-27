using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace Splitaria.Core;

public enum MediaKind { Photo, Video }
public enum DuplicateKind { None, InSource, IdenticalAtDestination, NameConflictAtDestination }

public sealed class MediaItem : INotifyPropertyChanged
{
    private bool _isSelected;

    public MediaItem(SourceFile source, MediaKind kind, long length, DateTime date, string dateSource,
        string destinationPath, DuplicateKind duplicateKind = DuplicateKind.None,
        string? duplicateOf = null, bool isSelected = true)
    {
        Source = source;
        Kind = kind;
        Length = length;
        Date = date;
        DateSource = dateSource;
        DestinationPath = destinationPath;
        DuplicateKind = duplicateKind;
        DuplicateOf = duplicateOf;
        _isSelected = duplicateKind is not DuplicateKind.InSource and not DuplicateKind.IdenticalAtDestination && isSelected;
    }

    public SourceFile Source { get; }
    public string SourcePath => Source.Path;
    public MediaKind Kind { get; }
    public long Length { get; }
    public DateTime Date { get; private set; }
    public string DateSource { get; private set; }
    public string DestinationPath { get; private set; }
    public DuplicateKind DuplicateKind { get; private set; }
    public string? DuplicateOf { get; private set; }
    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected == value) return; _isSelected = value; OnPropertyChanged(); }
    }

    public string Name => Path.GetFileName(SourcePath);
    public string TypeLabel => Kind == MediaKind.Photo ? "Foto" : "Vídeo";
    public string DateLabel => Date.ToString("dd/MM/yyyy");
    public bool HasDuplicateIssue => DuplicateKind != DuplicateKind.None;
    /// <summary>Outro arquivo da análise tem o mesmo nome, então este será copiado com um número.</summary>
    public bool IsRenamed => DuplicateKind == DuplicateKind.None &&
        !Path.GetFileName(DestinationPath).Equals(Name, StringComparison.OrdinalIgnoreCase);
    public bool NeedsAttention => HasDuplicateIssue || IsRenamed;
    /// <summary>Nem o arquivo nem o nome dizem quando foi feito; resta a data de modificação.</summary>
    public bool HasUncertainDate => DateSource == DateSources.Modified;
    public string StatusLabel => DuplicateKind switch
    {
        DuplicateKind.InSource => "Duplicado na origem",
        DuplicateKind.IdenticalAtDestination => "Já existe no destino",
        DuplicateKind.NameConflictAtDestination => "Nome já usado",
        _ => IsRenamed ? "Será renomeado" : HasUncertainDate ? "Conferir data" : "Pronto para copiar"
    };

    internal void Reschedule(DateTime date, string destinationPath, DuplicateKind duplicateKind, string? duplicateOf)
    {
        // Quem deixa de ser cópia volta a ser marcado; quem passa a ser, é desmarcado. No resto, vale a escolha do usuário.
        if (duplicateKind == DuplicateKind.IdenticalAtDestination) _isSelected = false;
        else if (DuplicateKind == DuplicateKind.IdenticalAtDestination) _isSelected = true;
        Date = date;
        DateSource = DateSources.Manual;
        DestinationPath = destinationPath;
        DuplicateKind = duplicateKind;
        DuplicateOf = duplicateOf;
        OnPropertyChanged(string.Empty);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
