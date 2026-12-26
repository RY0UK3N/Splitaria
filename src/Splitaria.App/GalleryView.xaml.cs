using Splitaria.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Splitaria.App;

/// <summary>Miniaturas agrupadas por mês, do mais recente para o mais antigo.</summary>
public partial class GalleryView : UserControl
{
    private const double Gap = 6;
    private const double MinimumTileSize = 146;
    private const double ScrollBarWidth = 12;

    public static readonly DependencyProperty TileSizeProperty = DependencyProperty.Register(nameof(TileSize), typeof(double),
        typeof(GalleryView), new PropertyMetadata(MinimumTileSize));

    private List<MediaItem> _items = [];
    private List<MediaItem> _picked = [];
    private readonly List<GalleryTileRow> _tileRows = [];
    private readonly List<GalleryMonth> _months = [];
    private readonly Dictionary<MediaItem, GalleryTile> _tiles = [];
    private MediaItem? _rangeStart;
    private int _columns;
    private bool _lastPressWasTile;

    public GalleryView() => InitializeComponent();

    /// <summary>Lado das miniaturas, calculado para preencher a largura.</summary>
    public double TileSize { get => (double)GetValue(TileSizeProperty); private set => SetValue(TileSizeProperty, value); }
    /// <summary>Arquivos abertos nos detalhes; o último é o mais recente.</summary>
    public IReadOnlyList<MediaItem> Picked => _picked;
    public event EventHandler? PickedChanged;
    public event EventHandler? OpenRequested;

    public void ShowItems(IEnumerable<MediaItem> items)
    {
        _items = items.OrderByDescending(item => item.Date.Year).ThenByDescending(item => item.Date.Month).ThenBy(item => item.Date).ToList();
        BuildRows();
        var visible = _picked.Where(_tiles.ContainsKey).ToList();
        if (visible.Count != _picked.Count) Pick(visible);
        else ScrollToPicked();
    }

    public void Pick(IEnumerable<MediaItem> items)
    {
        _picked = items.Where(_tiles.ContainsKey).ToList();
        if (_rangeStart is null || !_picked.Contains(_rangeStart)) _rangeStart = _picked.LastOrDefault();
        MarkPicked();
        PickedChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Atualiza os botões de mês depois que a marcação muda.</summary>
    public void RefreshMonths()
    {
        foreach (var month in _months) month.Refresh();
    }

    private void MarkPicked()
    {
        var picked = _picked.ToHashSet();
        foreach (var tile in _tiles.Values) tile.IsPicked = picked.Contains(tile.Item);
    }

    private void BuildRows()
    {
        _tileRows.Clear();
        _months.Clear();
        _tiles.Clear();
        var rows = new List<object>();
        foreach (var group in _items.GroupBy(item => new DateTime(item.Date.Year, item.Date.Month, 1)))
        {
            var month = new GalleryMonth(group.Key, group.ToArray());
            _months.Add(month);
            rows.Add(month);
            foreach (var chunk in group.Chunk(Math.Max(_columns, 1)))
            {
                var row = new GalleryTileRow(chunk.Select(item => new GalleryTile(item)).ToArray());
                foreach (var tile in row.Tiles) _tiles[tile.Item] = tile;
                _tileRows.Add(row);
                rows.Add(row);
            }
        }
        if (rows.Count > 0) rows.Add(new GalleryEnd());
        MarkPicked();
        RowsList.ItemsSource = rows;
    }

    private void RowsList_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        var width = RowsList.ActualWidth - ScrollBarWidth;
        if (width < MinimumTileSize) return;
        var columns = (int)((width + Gap) / (MinimumTileSize + Gap));
        TileSize = Math.Floor((width - Gap * columns) / columns);
        if (columns == _columns) return;
        _columns = columns;
        // Trocar as linhas durante o cálculo do tamanho deixaria a lista desenhada pela metade.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            var hadFocus = IsKeyboardFocusWithin;
            BuildRows();
            ScrollToPicked();
            if (hadFocus && _picked.Count > 0) FocusTile(_picked[^1]);
        });
    }

    private void ScrollToPicked()
    {
        if (_picked.Count > 0 && RowOf(_picked[^1]) is var row and >= 0) RowsList.ScrollIntoView(_tileRows[row]);
    }

    private int RowOf(MediaItem item) => _tileRows.FindIndex(row => row.Tiles.Any(tile => tile.Item == item));

    private void ToggleMonth_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GalleryMonth month }) month.Toggle();
    }

    private void CheckMark_Click(object sender, RoutedEventArgs e)
    {
        // Sem isto, o clique chegaria também à miniatura e abriria os detalhes.
        e.Handled = true;
        if (sender is FrameworkElement { DataContext: GalleryTile tile }) tile.Item.IsSelected = !tile.Item.IsSelected;
    }

    private void Tile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: GalleryTile tile }) return;
        _lastPressWasTile = true;
        PickWithModifiers(tile.Item, Keyboard.Modifiers);
    }

    private void PickWithModifiers(MediaItem item, ModifierKeys modifiers)
    {
        if (modifiers.HasFlag(ModifierKeys.Shift) && _rangeStart is { } start && _items.IndexOf(start) is var first and >= 0)
        {
            var last = _items.IndexOf(item);
            var range = _items.GetRange(Math.Min(first, last), Math.Abs(last - first) + 1);
            range.Remove(item);
            Pick([.. range, item]);
            return;
        }
        if (modifiers.HasFlag(ModifierKeys.Control))
        {
            _rangeStart = item;
            Pick(_picked.Contains(item) ? _picked.Where(picked => picked != item) : [.. _picked, item]);
            return;
        }
        _rangeStart = item;
        Pick([item]);
    }

    private void RowsList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1) { _lastPressWasTile = false; return; }
        if (e.ClickCount != 2 || !_lastPressWasTile || _picked.Count == 0) return;
        // O primeiro clique pode ter aberto os detalhes e movido as miniaturas: vale a que já estava escolhida.
        e.Handled = true;
        _lastPressWasTile = false;
        Dispatcher.BeginInvoke(() => OpenRequested?.Invoke(this, EventArgs.Empty));
    }

    private void RowsList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.PageUp or Key.PageDown)
        {
            if (RowsList.Template.FindName("Scroller", RowsList) is ScrollViewer scroller)
            {
                if (e.Key == Key.PageUp) scroller.PageUp(); else scroller.PageDown();
            }
            e.Handled = true;
            return;
        }
        if (e.OriginalSource is not FrameworkElement { DataContext: GalleryTile current }) return;
        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control) Pick(_items.Where(item => item != current.Item).Append(current.Item));
        else if (e.Key == Key.Space) ToggleSelection(_picked.Contains(current.Item) ? _picked : [current.Item]);
        else if (e.Key == Key.Enter)
        {
            if (!_picked.Contains(current.Item)) Pick([current.Item]);
            OpenRequested?.Invoke(this, EventArgs.Empty);
        }
        else if (Neighbor(current.Item, e.Key) is { } next)
        {
            PickWithModifiers(next, Keyboard.Modifiers & ModifierKeys.Shift);
            FocusTile(next);
        }
        else if (e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down)) return;
        e.Handled = true;
    }

    private static void ToggleSelection(IReadOnlyList<MediaItem> items)
    {
        var select = !items.All(item => item.IsSelected);
        foreach (var item in items) item.IsSelected = select;
    }

    private MediaItem? Neighbor(MediaItem item, Key key)
    {
        if (key is Key.Home) return _items[0];
        if (key is Key.End) return _items[^1];
        if (key is Key.Left or Key.Right) return _items.ElementAtOrDefault(_items.IndexOf(item) + (key == Key.Left ? -1 : 1));
        if (key is not (Key.Up or Key.Down)) return null;
        var row = RowOf(item);
        var column = _tileRows[row].Tiles.TakeWhile(tile => tile.Item != item).Count();
        var tiles = _tileRows.ElementAtOrDefault(row + (key == Key.Up ? -1 : 1))?.Tiles;
        return tiles?[Math.Min(column, tiles.Count - 1)].Item;
    }

    private void FocusTile(MediaItem item)
    {
        if (RowOf(item) is not (var index and >= 0)) return;
        var row = _tileRows[index];
        RowsList.ScrollIntoView(row);
        // A linha pode ainda não existir: a lista só a cria depois de rolar.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (RowsList.ItemContainerGenerator.ContainerFromItem(row) is DependencyObject container) FindTile(container, item)?.Focus();
        });
    }

    private static Button? FindTile(DependencyObject parent, MediaItem item)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is Button { DataContext: GalleryTile tile } button)
            {
                if (tile.Item == item) return button;
                continue;
            }
            if (FindTile(child, item) is { } found) return found;
        }
        return null;
    }
}
