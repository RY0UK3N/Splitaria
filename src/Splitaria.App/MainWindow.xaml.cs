using Microsoft.Win32;
using LibVLCSharp.Shared;
using Splitaria.Core;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.ComponentModel;

namespace Splitaria.App;

public partial class MainWindow : Window
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;
    private readonly MediaItemCollection _items = [];
    private readonly ObservableCollection<string> _sourceFolders = [];
    private readonly MediaScanner _scanner = new();
    private readonly MediaOrganizer _organizer = new();
    private readonly MediaPlayer _previewPlayer;
    private Media? _previewMedia;
    private string? _currentPreviewPath;
    private int _previewRequest;
    private bool _hasEnoughSpace = true;
    private bool _summaryRefreshPending;
    private CancellationTokenSource? _operation;
    private bool _closeAfterOperation;
    private MediaFilterKind _filterKind;
    private string _search = "";
    private ICollectionView ItemsView => CollectionViewSource.GetDefaultView(_items);
    private bool IsBusy => _operation is not null;
    private AppSettings Settings => ((App)Application.Current).Settings;

    public MainWindow()
    {
        InitializeComponent();
        _previewPlayer = new MediaPlayer(VideoEngine.Shared) { Mute = true, Volume = 0 };
        _previewPlayer.Playing += PreviewPlayer_Playing;
        _previewPlayer.EncounteredError += PreviewPlayer_EncounteredError;
        PreviewVideo.MediaPlayer = _previewPlayer;
        FilesGrid.ItemsSource = _items;
        SourceFoldersList.ItemsSource = _sourceFolders;
        var version = Assembly.GetExecutingAssembly().GetName().Version ?? new Version();
        TopVersionText.Text = version.ToString(3);
        BrandMenuButton.ToolTip = "Abrir menu do Splitaria";
        ItemsView.Filter = item => MediaFilter.Matches((MediaItem)item, _filterKind, _search);
        SetDefaultDestinations();
        RestoreFolders();
        RestoreWindowPlacement();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeRestore_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void BrandMenu_Click(object sender, RoutedEventArgs e)
    {
        if (BrandMenuButton.ContextMenu is not { } menu) return;
        menu.PlacementTarget = BrandMenuButton;
        menu.IsOpen = true;
    }

    private void Preferences_Click(object sender, RoutedEventArgs e)
    {
        var previousPattern = Settings.FolderPattern;
        if (new PreferencesWindow(Settings) { Owner = this }.ShowDialog() == true && previousPattern != Settings.FolderPattern)
            InvalidateAnalysis();
    }

    private void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Window_StateChanged(object sender, EventArgs e)
    {
        if (MaximizeIcon is null || RestoreIcon is null) return;
        var maximized = WindowState == WindowState.Maximized;
        MaximizeIcon.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
        RestoreIcon.Visibility = maximized ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        source?.AddHook(WindowProc);
    }

    private IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmGetMinMaxInfo) return IntPtr.Zero;
        var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        var dpiScale = GetDpiForWindow(hwnd) / 96d;
        info.MinTrackSize.X = (int)Math.Ceiling(MinWidth * dpiScale);
        info.MinTrackSize.Y = (int)Math.Ceiling(MinHeight * dpiScale);
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor != IntPtr.Zero)
        {
            var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref monitorInfo))
            {
                var work = monitorInfo.WorkArea;
                var bounds = monitorInfo.MonitorArea;
                info.MaxPosition.X = Math.Abs(work.Left - bounds.Left);
                info.MaxPosition.Y = Math.Abs(work.Top - bounds.Top);
                info.MaxSize.X = Math.Abs(work.Right - work.Left);
                info.MaxSize.Y = Math.Abs(work.Bottom - work.Top);
                info.MinTrackSize.X = Math.Min(info.MinTrackSize.X, info.MaxSize.X);
                info.MinTrackSize.Y = Math.Min(info.MinTrackSize.Y, info.MaxSize.Y);
            }
        }
        Marshal.StructureToPtr(info, lParam, true);
        handled = true;
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect MonitorArea;
        public NativeRect WorkArea;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    private void ChooseSource_Click(object sender, RoutedEventArgs e)
    {
        var folder = ChooseFolder("Escolha a pasta que contém suas fotos e vídeos");
        if (folder is null) return;
        if (!_sourceFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) _sourceFolders.Add(folder);
        InvalidateAnalysis();
    }

    private void SourceDropZone_DragEnter(object sender, DragEventArgs e) => UpdateSourceDropState(e);
    private void SourceDropZone_DragOver(object sender, DragEventArgs e) => UpdateSourceDropState(e);

    private void UpdateSourceDropState(DragEventArgs e)
    {
        var hasDirectories = GetDroppedDirectories(e).Length > 0;
        e.Effects = hasDirectories ? DragDropEffects.Copy : DragDropEffects.None;
        SourceDropOverlay.Visibility = hasDirectories ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void SourceDropZone_DragLeave(object sender, DragEventArgs e)
    {
        SourceDropOverlay.Visibility = Visibility.Collapsed;
        e.Handled = true;
    }

    private void SourceDropZone_Drop(object sender, DragEventArgs e)
    {
        SourceDropOverlay.Visibility = Visibility.Collapsed;
        var directories = GetDroppedDirectories(e);
        var added = 0;
        foreach (var directory in directories)
        {
            var fullPath = Path.GetFullPath(directory);
            if (_sourceFolders.Contains(fullPath, StringComparer.OrdinalIgnoreCase)) continue;
            _sourceFolders.Add(fullPath);
            added++;
        }

        if (added > 0)
        {
            InvalidateAnalysis();
            StatusText.Text = added == 1 ? "1 pasta adicionada" : $"{added} pastas adicionadas";
        }
        else if (directories.Length > 0)
        {
            StatusText.Text = "As pastas soltas já estavam na origem";
        }

        e.Handled = true;
    }

    private static string[] GetDroppedDirectories(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
            return [];
        return paths.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private void RemoveSource_Click(object sender, RoutedEventArgs e)
    {
        var selected = SourceFoldersList.SelectedItems.Cast<string>().ToArray();
        foreach (var folder in selected) _sourceFolders.Remove(folder);
        InvalidateAnalysis();
    }

    private void RemoveSourceItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string folder })
        {
            _sourceFolders.Remove(folder);
            InvalidateAnalysis();
        }
        e.Handled = true;
    }

    private void ChoosePhotoDestination_Click(object sender, RoutedEventArgs e)
    {
        var folder = ChooseFolder("Escolha onde organizar as fotos");
        if (folder is null) return;
        PhotoDestinationTextBox.Text = folder;
        InvalidateAnalysis();
    }

    private void ChooseVideoDestination_Click(object sender, RoutedEventArgs e)
    {
        var folder = ChooseFolder("Escolha onde organizar os vídeos");
        if (folder is null) return;
        VideoDestinationTextBox.Text = folder;
        InvalidateAnalysis();
    }

    private void UseDefaults_Click(object sender, RoutedEventArgs e)
    {
        SetDefaultDestinations();
        InvalidateAnalysis();
    }

    private async void Analyze_Click(object sender, RoutedEventArgs e)
    {
        if (!ValidateFolders()) return;
        HideCompletion();
        var cancellationToken = BeginOperation("Analisando datas e duplicados…");
        _items.Clear();
        ResetFilter();
        try
        {
            var progress = new Progress<int>(value => { if (IsBusy) ProgressBar.Value = value; });
            var result = await _scanner.ScanAsync(CurrentOptions(), progress, cancellationToken);
            foreach (var item in result.Items)
            {
                item.PropertyChanged += (_, args) => { if (args.PropertyName is nameof(MediaItem.IsSelected) or "") ScheduleSummaryRefresh(); };
            }
            _items.AddRange(result.Items);
            RefreshSelectionSummary();
            StatusText.Text = result.Items.Count == 0 ? "Nenhuma foto ou vídeo encontrado" : "Análise concluída — revise a seleção";
            ProgressBar.Value = result.Items.Count == 0 ? 0 : 100;
            if (_items.Count > 0) FilesGrid.SelectedIndex = 0;
            ShowIssues("Itens fora da análise", "Não foi possível ler os itens abaixo, e eles não serão copiados:", result.Issues);
        }
        catch (OperationCanceledException)
        {
            InvalidateAnalysis();
            StatusText.Text = "Análise cancelada";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Não foi possível analisar", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusText.Text = "A análise não foi concluída";
            ProgressBar.Value = 0;
        }
        finally
        {
            EndOperation();
        }
    }

    private ScanOptions CurrentOptions() => new(_sourceFolders.ToArray(), PhotoDestinationTextBox.Text,
        VideoDestinationTextBox.Text, SubfoldersCheckBox.IsChecked == true, Settings.FolderPattern);

    private async void EditDate_Click(object sender, RoutedEventArgs e)
    {
        var items = FilesGrid.SelectedItems.OfType<MediaItem>().ToArray();
        if (IsBusy || items.Length == 0) return;
        var dialog = new DateEditWindow(items.Length, items[0].Name, items[0].Date) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        SetInputsEnabled(false);
        EditDateButton.IsEnabled = OrganizeButton.IsEnabled = false;
        StatusText.Text = "Recalculando os destinos…";
        try
        {
            await _scanner.ChangeDateAsync(_items, items, dialog.SelectedDate, CurrentOptions());
            ItemsView.Refresh();
            StatusText.Text = items.Length == 1 ? "Data corrigida em 1 arquivo" : $"Data corrigida em {items.Length} arquivos";
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Não foi possível corrigir a data", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusText.Text = "A data não foi corrigida";
        }
        finally
        {
            SetInputsEnabled(true);
            RefreshSelectionSummary();
            ShowDetails();
        }
    }

    private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = SearchTextBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _search = SearchTextBox.Text.Trim();
        ApplyFilter();
    }

    private void FilterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FilterCombo.SelectedItem is ComboBoxItem { Tag: string tag } && Enum.TryParse<MediaFilterKind>(tag, out var kind)) _filterKind = kind;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (!IsInitialized) return;
        ItemsView.Refresh();
        RefreshSelectionSummary();
    }

    private void ResetFilter()
    {
        SearchTextBox.Text = "";
        FilterCombo.SelectedIndex = 0;
    }

    private async void Organize_Click(object sender, RoutedEventArgs e)
    {
        RefreshSpaceSummary();
        if (!_hasEnoughSpace)
        {
            StatusText.Text = "Espaço insuficiente no destino";
            return;
        }

        var selected = _items.Where(item => item.IsSelected).ToArray();
        if (selected.Length == 0) return;
        var duplicateAction = DuplicateAction.Skip;
        var conflicts = selected.Count(item => item.HasDuplicateIssue);
        if (conflicts > 0)
        {
            var duplicateDialog = new DuplicateActionWindow(conflicts) { Owner = this };
            if (duplicateDialog.ShowDialog() != true || duplicateDialog.SelectedAction is not { } selectedAction) return;
            duplicateAction = selectedAction;
        }

        var cancellationToken = BeginOperation($"Organizando 0/{selected.Length}…");
        var progress = new Progress<(int Current, int Total)>(value =>
        {
            if (!IsBusy || cancellationToken.IsCancellationRequested) return;
            ProgressBar.Value = value.Current * 100d / Math.Max(value.Total, 1);
            StatusText.Text = $"Organizando {value.Current}/{value.Total}…";
        });
        var stopwatch = Stopwatch.StartNew();
        OrganizationResult result;
        try
        {
            result = await _organizer.CopyAsync(selected, duplicateAction, progress, cancellationToken);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "A organização foi interrompida", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusText.Text = "A organização não foi concluída";
            ProgressBar.Value = 0;
            EndOperation();
            return;
        }
        stopwatch.Stop();
        EndOperation();
        OrganizeButton.IsEnabled = false;
        StatusText.Text = result.WasCanceled
            ? "Cancelado. Analise de novo para continuar de onde parou"
            : $"Concluído: {result.Copied} copiados, {result.Skipped} ignorados, {result.Failed} falhas";
        if (!result.WasCanceled) ProgressBar.Value = 100;
        ShowCompletion(result, selected.Length, stopwatch.Elapsed);
        ShowIssues("Arquivos não copiados", "Os arquivos abaixo não foram copiados. Os originais continuam na origem:", result.Failures);
    }

    private void ShowIssues(string title, string introduction, IReadOnlyList<FileIssue> issues)
    {
        if (issues.Count == 0) return;
        const int maximumShown = 8;
        var lines = issues.Take(maximumShown)
            .Select(issue => Path.GetDirectoryName(issue.Path) is { } folder
                ? $"{Path.GetFileName(issue.Path)}: {issue.Reason}\nEm {folder}\n"
                : $"{issue.Path}: {issue.Reason}\n").ToList();
        if (issues.Count > maximumShown) lines.Add($"… e mais {issues.Count - maximumShown}.");
        MessageBox.Show(this, $"{introduction}\n\n{string.Join("\n", lines)}", title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void ShowCompletion(OrganizationResult result, int total, TimeSpan elapsed)
    {
        CompletionTitleText.Text = result.WasCanceled ? "Organização cancelada" : "Organização concluída";
        CompletionIconText.Text = result.WasCanceled ? "!" : "✓";
        CopiedCountText.Text = result.Copied.ToString();
        PhotoCountText.Text = result.CopiedPhotos.ToString();
        VideoCountText.Text = result.CopiedVideos.ToString();
        SkippedFailedCountText.Text = $"{result.Skipped} · {result.Failed}";
        CompletionSubtitleText.Text = result.WasCanceled
            ? $"{result.Processed} de {total} arquivos processados em {FormatDuration(elapsed)}"
            : $"{result.Processed} arquivos processados em {FormatDuration(elapsed)}";
        OpenPhotosButton.IsEnabled = result.CopiedPhotos > 0 && Directory.Exists(PhotoDestinationTextBox.Text);
        OpenVideosButton.IsEnabled = result.CopiedVideos > 0 && Directory.Exists(VideoDestinationTextBox.Text);
        PreviewPanel.Visibility = Visibility.Collapsed;
        CompletionPanel.Visibility = Visibility.Visible;
    }

    private static string FormatDuration(TimeSpan elapsed) => elapsed.TotalSeconds < 1
        ? "menos de 1 segundo"
        : elapsed.TotalSeconds < 60
            ? $"{elapsed.TotalSeconds:0.#} segundos"
            : $"{(int)elapsed.TotalMinutes} min {elapsed.Seconds} s";

    private void HideCompletion()
    {
        CompletionPanel.Visibility = Visibility.Collapsed;
        PreviewPanel.Visibility = Visibility.Visible;
    }

    private void CloseCompletion_Click(object sender, RoutedEventArgs e) => HideCompletion();
    private void NewOrganization_Click(object sender, RoutedEventArgs e) => InvalidateAnalysis();
    private void OpenPhotos_Click(object sender, RoutedEventArgs e) => OpenDestination(PhotoDestinationTextBox.Text);
    private void OpenVideos_Click(object sender, RoutedEventArgs e) => OpenDestination(VideoDestinationTextBox.Text);

    private static void OpenDestination(string path)
    {
        if (Directory.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void FilesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ShowDetails();
        if (FilesGrid.SelectedItem is not MediaItem item) ClearPreview();
        else if (item.SourcePath != _currentPreviewPath) LoadPreview(item);
    }

    private void ShowDetails()
    {
        var count = FilesGrid.SelectedItems.Count;
        EditDateButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EditDateButton.IsEnabled = !IsBusy;
        EditDateButton.Content = count > 1 ? $"Corrigir data ({count})" : "Corrigir data";
        if (FilesGrid.SelectedItem is not MediaItem item) return;
        SelectedNameText.Text = item.Name;
        SelectedDateText.Text = $"{item.DateLabel} · {item.DateSource}";
        SelectedSourceText.Text = $"Origem: {item.SourcePath}";
        SelectedDestinationText.Text = $"Destino: {item.DestinationPath}";
        SelectedDuplicateText.Text = item.HasDuplicateIssue
            ? $"Atenção: {item.StatusLabel}{(item.DuplicateOf is null ? "" : $" · {item.DuplicateOf}")}"
            : item.IsRenamed ? $"Será copiado como {Path.GetFileName(item.DestinationPath)}, pois outro arquivo tem este nome"
            : "Sem duplicidade detectada";
        SelectedDuplicateText.SetResourceReference(TextBlock.ForegroundProperty, item.HasDuplicateIssue
            ? item.DuplicateKind == DuplicateKind.IdenticalAtDestination ? "ErrorTextBrush" : "WarningTextBrush"
            : item.IsRenamed ? "WarningTextBrush" : "SuccessTextBrush");
    }

    private void Preview_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (FilesGrid.SelectedItem is MediaItem item)
        {
            _previewRequest++;
            _previewPlayer.Stop();
            _previewMedia?.Dispose();
            _previewMedia = null;
            new PreviewWindow(item) { Owner = this }.ShowDialog();
            if (FilesGrid.SelectedItem is MediaItem selected &&
                string.Equals(selected.SourcePath, item.SourcePath, StringComparison.OrdinalIgnoreCase))
                LoadPreview(selected);
        }
    }

    private void LoadPreview(MediaItem item)
    {
        _currentPreviewPath = item.SourcePath;
        PreviewImage.Source = null;
        _previewRequest++;
        _previewPlayer.Stop();
        _previewMedia?.Dispose();
        _previewMedia = null;
        PreviewVideo.Visibility = Visibility.Collapsed;
        if (item.Kind == MediaKind.Video)
        {
            PreviewPlaceholder.Visibility = Visibility.Collapsed;
            PreviewVideo.Visibility = Visibility.Visible;
            _previewMedia = new Media(VideoEngine.Shared, item.SourcePath, FromType.FromPath);
            _previewMedia.AddOption(":no-audio");
            if (!_previewPlayer.Play(_previewMedia)) ShowVideoPreviewError();
            _previewPlayer.Mute = true;
            _previewPlayer.Volume = 0;
            return;
        }
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 520;
            bitmap.UriSource = new Uri(item.SourcePath);
            bitmap.EndInit();
            bitmap.Freeze();
            PreviewImage.Source = bitmap;
            PreviewPlaceholder.Visibility = Visibility.Collapsed;
        }
        catch
        {
            PreviewPlaceholder.Text = "Não foi possível gerar a prévia deste arquivo.";
            PreviewPlaceholder.Visibility = Visibility.Visible;
        }
    }

    private async void PreviewPlayer_Playing(object? sender, EventArgs e)
    {
        var request = _previewRequest;
        _previewPlayer.Mute = true;
        _previewPlayer.Volume = 0;
        await Dispatcher.InvokeAsync(() => PreviewPlaceholder.Visibility = Visibility.Collapsed);
        if (Settings.AutoPlayVideoPreview) return;
        await Task.Delay(350);
        await Dispatcher.InvokeAsync(() =>
        {
            if (request != _previewRequest) return;
            if (_previewPlayer.Length > 2000) _previewPlayer.Time = 1000;
            _previewPlayer.SetPause(true);
        });
    }

    private void PreviewPlayer_EncounteredError(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(ShowVideoPreviewError);

    private void ShowVideoPreviewError()
    {
        if (FilesGrid.SelectedItem is not MediaItem { Kind: MediaKind.Video } selected ||
            !string.Equals(selected.SourcePath, _currentPreviewPath, StringComparison.OrdinalIgnoreCase)) return;
        PreviewVideo.Visibility = Visibility.Collapsed;
        PreviewPlaceholder.Text = "Não foi possível gerar a prévia deste vídeo.";
        PreviewPlaceholder.Visibility = Visibility.Visible;
    }

    private void HeaderSelectAll_Click(object sender, RoutedEventArgs e)
    {
        var select = sender is CheckBox { IsChecked: true };
        // Com um filtro ativo, só muda o que está à vista.
        foreach (var item in ItemsView.Cast<MediaItem>().ToArray()) item.IsSelected = select;
        RefreshSelectionSummary();
        e.Handled = true;
    }

    /// <summary>Junta as mudanças de seleção: marcar milhares de itens atualiza o resumo uma única vez.</summary>
    private void ScheduleSummaryRefresh()
    {
        if (_summaryRefreshPending) return;
        _summaryRefreshPending = true;
        Dispatcher.BeginInvoke(() =>
        {
            _summaryRefreshPending = false;
            RefreshSelectionSummary();
        });
    }

    private void RefreshSelectionSummary()
    {
        var photos = _items.Count(item => item.Kind == MediaKind.Photo);
        var videos = _items.Count - photos;
        var alerts = _items.Count(item => item.NeedsAttention);
        var selected = _items.Count(item => item.IsSelected);
        SummaryText.Text = string.Join("  •  ", CountLabel(_items.Count, "arquivo"), CountLabel(photos, "foto"),
            CountLabel(videos, "vídeo"), CountLabel(alerts, "alerta"), CountLabel(selected, "selecionado"));
        // O número lembra que itens marcados e escondidos pelo filtro também serão copiados.
        OrganizeButtonText.Text = selected > 0 ? $"Organizar {CountLabel(selected, "selecionado")}" : "Organizar selecionados";
        FilterPanel.Visibility = _items.Count > 0 ? Visibility.Visible : Visibility.Hidden;
        var shown = FilesGrid.Items.Count;
        if (shown < _items.Count) SummaryText.Text = $"Mostrando {shown} de {SummaryText.Text}";
        RefreshSpaceSummary();
        UpdateOrganizeButtonState();
    }

    private static string CountLabel(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    private void RefreshSpaceSummary()
    {
        var selected = _items.Where(item => item.IsSelected).ToArray();
        if (selected.Length == 0)
        {
            _hasEnoughSpace = true;
            SpaceStatusText.Text = _items.Count == 0
                ? "O espaço necessário será calculado após a análise."
                : "Selecione arquivos para calcular o espaço necessário.";
            SpaceStatusText.ToolTip = null;
            SpaceStatusText.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
            return;
        }

        var requirements = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var sizesKnown = true;
        foreach (var item in selected)
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(item.DestinationPath));
                if (string.IsNullOrWhiteSpace(root)) { sizesKnown = false; continue; }
                requirements[root] = requirements.GetValueOrDefault(root) + item.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                sizesKnown = false;
            }
        }

        var volumes = requirements.Select(pair => GetVolumeSpace(pair.Key, pair.Value)).ToArray();
        _hasEnoughSpace = volumes.All(volume => !volume.IsKnown || volume.Required <= volume.Available);
        var requiredTotal = requirements.Values.Sum();
        var unknownSpace = volumes.Any(volume => !volume.IsKnown);
        var suffix = !_hasEnoughSpace ? "espaço insuficiente"
            : unknownSpace || !sizesKnown ? "estimativa parcial"
            : "espaço suficiente";
        SpaceStatusText.Text = $"Espaço: {FormatBytes(requiredTotal)} necessários • {suffix}";
        SpaceStatusText.ToolTip = string.Join(Environment.NewLine, volumes.Select(volume => volume.IsKnown
            ? $"{volume.Root}: {FormatBytes(volume.Required)} necessários · {FormatBytes(volume.Available)} livres"
            : $"{volume.Root}: espaço livre não disponível"));
        SpaceStatusText.SetResourceReference(TextBlock.ForegroundProperty,
            _hasEnoughSpace ? "MutedTextBrush" : "ErrorTextBrush");
    }

    private static VolumeSpace GetVolumeSpace(string root, long required)
    {
        try
        {
            var drive = new DriveInfo(root);
            return drive.IsReady
                ? new VolumeSpace(root.TrimEnd(Path.DirectorySeparatorChar), required, drive.AvailableFreeSpace, true)
                : new VolumeSpace(root, required, 0, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new VolumeSpace(root, required, 0, false);
        }
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.#} {units[unit]}";
    }

    private void UpdateOrganizeButtonState() =>
        OrganizeButton.IsEnabled = !IsBusy && CompletionPanel.Visibility != Visibility.Visible && _hasEnoughSpace && _items.Any(item => item.IsSelected);

    private sealed record VolumeSpace(string Root, long Required, long Available, bool IsKnown);

    private void About_Click(object sender, RoutedEventArgs e) =>
        new AboutWindow { Owner = this }.ShowDialog();

    private bool ValidateFolders()
    {
        if (_sourceFolders.Count == 0) return Warn("Adicione ao menos uma pasta de origem.");
        if (_sourceFolders.FirstOrDefault(folder => !Directory.Exists(folder)) is { } missingSource)
            return Warn($"Esta pasta de origem não está disponível:\n{missingSource}\n\nConecte o disco ou remova a pasta da lista.");
        if (string.IsNullOrWhiteSpace(PhotoDestinationTextBox.Text) || string.IsNullOrWhiteSpace(VideoDestinationTextBox.Text))
            return Warn("Escolha os destinos de fotos e vídeos.");
        if (new[] { PhotoDestinationTextBox.Text, VideoDestinationTextBox.Text }.FirstOrDefault(folder => !Directory.Exists(folder)) is { } missingDestination)
            return Warn($"Esta pasta de destino não está disponível:\n{missingDestination}\n\nConecte o disco ou escolha outra pasta.");
        if (_sourceFolders.Any(source => IsSameOrSubfolder(PhotoDestinationTextBox.Text, source) ||
                                         IsSameOrSubfolder(VideoDestinationTextBox.Text, source)))
            return Warn("Os destinos não podem ficar dentro da pasta de origem.");
        return true;
    }

    private static bool IsSameOrSubfolder(string candidate, string parent)
    {
        var fullCandidate = Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullParent = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return fullCandidate.StartsWith(fullParent, StringComparison.OrdinalIgnoreCase);
    }

    private static bool Warn(string message)
    {
        MessageBox.Show(message, "Splitaria", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private static string? ChooseFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title, Multiselect = false };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    private void SetDefaultDestinations()
    {
        PhotoDestinationTextBox.Text = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        VideoDestinationTextBox.Text = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
    }

    /// <summary>
    /// Recupera as pastas da última vez. As indisponíveis, como as de um HD desligado, continuam na tela:
    /// trocá-las sozinho poderia levar as cópias para o lugar errado.
    /// </summary>
    private void RestoreFolders()
    {
        SubfoldersCheckBox.IsChecked = Settings.IncludeSubfolders;
        foreach (var folder in Settings.SourceFolders) _sourceFolders.Add(folder);
        if (!string.IsNullOrWhiteSpace(Settings.PhotoDestination)) PhotoDestinationTextBox.Text = Settings.PhotoDestination;
        if (!string.IsNullOrWhiteSpace(Settings.VideoDestination)) VideoDestinationTextBox.Text = Settings.VideoDestination;

        var unavailable = _sourceFolders.Append(PhotoDestinationTextBox.Text).Append(VideoDestinationTextBox.Text)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(folder => !Directory.Exists(folder)).ToArray();
        if (unavailable.Length == 0) return;
        StatusText.Text = unavailable.Length == 1 ? "1 pasta não está disponível" : $"{unavailable.Length} pastas não estão disponíveis";
        StatusText.ToolTip = string.Join(Environment.NewLine, unavailable);
    }

    private void InvalidateAnalysis()
    {
        HideCompletion();
        ResetFilter();
        FilterPanel.Visibility = Visibility.Hidden;
        _hasEnoughSpace = true;
        _items.Clear(); OrganizeButton.IsEnabled = false;
        OrganizeButtonText.Text = "Organizar selecionados";
        SummaryText.Text = "Escolha as pastas e analise para montar a prévia.";
        StatusText.Text = "Pronto para analisar";
        StatusText.ToolTip = null;
        SpaceStatusText.Text = "O espaço necessário será calculado após a análise.";
        SpaceStatusText.ToolTip = null;
        SpaceStatusText.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        ProgressBar.Value = 0; ClearPreview();
    }

    private void ClearPreview()
    {
        _currentPreviewPath = null;
        PreviewImage.Source = null; PreviewPlaceholder.Text = "Selecione um arquivo para visualizar";
        _previewRequest++; _previewPlayer.Stop(); _previewMedia?.Dispose(); _previewMedia = null;
        PreviewVideo.Visibility = Visibility.Collapsed;
        PreviewPlaceholder.Visibility = Visibility.Visible; SelectedNameText.Text = "Nenhum arquivo selecionado";
        SelectedDateText.Text = SelectedSourceText.Text = SelectedDestinationText.Text = SelectedDuplicateText.Text = string.Empty;
    }

    /// <summary>Trava as opções que mudariam o resultado e troca o botão de organizar pelo de cancelar.</summary>
    private CancellationToken BeginOperation(string status)
    {
        _operation = new CancellationTokenSource();
        SetInputsEnabled(false);
        OrganizeButton.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = Visibility.Visible;
        CancelButton.IsEnabled = true;
        StatusText.Text = status;
        ProgressBar.Value = 0;
        return _operation.Token;
    }

    private void EndOperation()
    {
        _operation?.Dispose();
        _operation = null;
        SetInputsEnabled(true);
        CancelButton.Visibility = Visibility.Collapsed;
        OrganizeButton.Visibility = Visibility.Visible;
        UpdateOrganizeButtonState();
        if (_closeAfterOperation) Dispatcher.BeginInvoke(Close);
    }

    private void SetInputsEnabled(bool enabled)
    {
        SetupPanel.IsEnabled = BrandMenuButton.IsEnabled = EditDateButton.IsEnabled = enabled;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => CancelOperation();

    private void CancelOperation()
    {
        CancelButton.IsEnabled = false;
        StatusText.Text = "Cancelando…";
        _operation?.Cancel();
    }

    protected override void OnClosed(EventArgs e)
    {
        _previewPlayer.Playing -= PreviewPlayer_Playing;
        _previewPlayer.EncounteredError -= PreviewPlayer_EncounteredError;
        _previewPlayer.Stop();
        PreviewVideo.MediaPlayer = null;
        _previewMedia?.Dispose();
        _previewMedia = null;
        _previewPlayer.Dispose();
        base.OnClosed(e);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Espera a cópia parar para não deixar um arquivo temporário; um segundo clique fecha de vez.
        if (IsBusy && !_closeAfterOperation)
        {
            _closeAfterOperation = true;
            CancelOperation();
            e.Cancel = true;
            return;
        }
        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, ActualWidth, ActualHeight)
            : RestoreBounds;
        Settings.SourceFolders = [.. _sourceFolders];
        Settings.IncludeSubfolders = SubfoldersCheckBox.IsChecked == true;
        Settings.PhotoDestination = PhotoDestinationTextBox.Text;
        Settings.VideoDestination = VideoDestinationTextBox.Text;
        Settings.HasWindowPlacement = true;
        Settings.WindowWidth = Math.Max(MinWidth, bounds.Width);
        Settings.WindowHeight = Math.Max(MinHeight, bounds.Height);
        Settings.WindowLeft = bounds.Left;
        Settings.WindowTop = bounds.Top;
        Settings.WindowWasMaximized = WindowState == WindowState.Maximized;
        Settings.Save();
        base.OnClosing(e);
    }

    private void RestoreWindowPlacement()
    {
        if (!Settings.HasWindowPlacement) return;
        Width = Math.Max(MinWidth, Settings.WindowWidth);
        Height = Math.Max(MinHeight, Settings.WindowHeight);

        var visibleLeft = Math.Max(SystemParameters.VirtualScreenLeft, Math.Min(Settings.WindowLeft,
            SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - MinWidth));
        var visibleTop = Math.Max(SystemParameters.VirtualScreenTop, Math.Min(Settings.WindowTop,
            SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 80));
        Left = visibleLeft;
        Top = visibleTop;
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (Settings.WindowWasMaximized) WindowState = WindowState.Maximized;
    }
}
