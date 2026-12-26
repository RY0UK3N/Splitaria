using Splitaria.Core;
using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace Splitaria.App;

/// <summary>Lista que avisa a tela uma única vez ao receber muitos itens.</summary>
internal sealed class MediaItemCollection : ObservableCollection<MediaItem>
{
    public void AddRange(IEnumerable<MediaItem> items)
    {
        foreach (var item in items) Items.Add(item);
        OnPropertyChanged(new(nameof(Count)));
        OnPropertyChanged(new("Item[]"));
        OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
    }
}
