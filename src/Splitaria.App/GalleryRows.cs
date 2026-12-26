using Splitaria.Core;
using System.ComponentModel;
using System.Globalization;

namespace Splitaria.App;

/// <summary>Título de um mês, com o botão que marca ou desmarca tudo o que ele mostra.</summary>
public sealed class GalleryMonth(DateTime month, IReadOnlyList<MediaItem> items) : INotifyPropertyChanged
{
    private static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-BR");
    private bool AllSelected => items.All(item => item.IsSelected);

    public string Month { get; } = Portuguese.TextInfo.ToTitleCase(month.ToString("MMMM", Portuguese));
    public string Year { get; } = month.ToString("yyyy", CultureInfo.InvariantCulture);
    public string ActionLabel => AllSelected ? "Desmarcar mês" : "Marcar mês";
    public string AccessibleLabel => $"{ActionLabel}: {Month} de {Year}";

    public void Toggle()
    {
        var select = !AllSelected;
        foreach (var item in items) item.IsSelected = select;
    }

    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Uma linha de miniaturas. A tela só cria as linhas visíveis, mesmo com milhares de arquivos.</summary>
public sealed record GalleryTileRow(IReadOnlyList<GalleryTile> Tiles);

/// <summary>Espaço no fim, para a barra flutuante não cobrir a última linha.</summary>
public sealed record GalleryEnd;

public sealed class GalleryTile(MediaItem item) : INotifyPropertyChanged
{
    private bool _isPicked;

    public MediaItem Item { get; } = item;
    public bool IsVideo => Item.Kind == MediaKind.Video;
    /// <summary>Cópias idênticas já vêm desmarcadas e não pedem uma decisão.</summary>
    public bool IsCopy => Item.DuplicateKind is DuplicateKind.InSource or DuplicateKind.IdenticalAtDestination;
    public string? Badge => Item.DuplicateKind switch
    {
        DuplicateKind.InSource => "Repetido",
        DuplicateKind.IdenticalAtDestination => "Já no destino",
        DuplicateKind.NameConflictAtDestination => "Nome em uso",
        _ => Item.IsRenamed ? "Novo nome" : Item.HasUncertainDate ? "Data incerta" : null
    };
    public string Description => string.Join(", ", new[] { Item.Name, Item.TypeLabel, Item.DateLabel, Badge }.OfType<string>());

    /// <summary>Aberto nos detalhes. Não confundir com marcado para copiar.</summary>
    public bool IsPicked
    {
        get => _isPicked;
        set
        {
            if (_isPicked == value) return;
            _isPicked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPicked)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
