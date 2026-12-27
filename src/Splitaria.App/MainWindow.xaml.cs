using Microsoft.Win32;
using LibVLCSharp.Shared;
using Splitaria.Core;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Threading;
using System.ComponentModel;
using System.Windows.Media.Imaging;
using Geometry = System.Windows.Media.Geometry;

namespace Splitaria.App;

public partial class MainWindow : Window
{
    private enum Screen { Start, Folders, Analysis, Review, Completion }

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
    private Screen _screen;
    private bool _foldersOpen;
    /// <summary>Depois de uma cópia, explica por que Organizar fica parado até a marcação mudar.</summary>
    private string? _finishedNote;
    private bool _draggingFolders;
    private bool _syncingPicked;
    private string _photoDestination = "";
    private string _videoDestination = "";
    /// <summary>Arquivos abertos nos detalhes, em miniaturas ou em lista; o último é o mais recente.</summary>
    private IReadOnlyList<MediaItem> _picked = [];
    private ICollectionView ItemsView => CollectionViewSource.GetDefaultView(_items);
    private bool IsBusy => _operation is not null;
    private IEnumerable<string> LocalSources => _sourceFolders.Where(source => !PhoneSource.IsKey(source));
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
        ItemsView.Filter = item => MediaFilter.Matches((MediaItem)item, _filterKind, _search);
        SetDefaultDestinations();
        ApplyViewMode();
        RestoreFolders();
        RestoreWindowPlacement();
    }

    private string PhotoDestination
    {
        get => _photoDestination;
        set => PhotoDestinationText.Text = _photoDestination = value;
    }

    private string VideoDestination
    {
        get => _videoDestination;
        set => VideoDestinationText.Text = _videoDestination = value;
    }

    private void ShowScreen(Screen screen)
    {
        _screen = screen;
        _foldersOpen = false;
        UpdateScreen();
    }

    private void UpdateScreen()
    {
        static Visibility When(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;
        var hasResults = _screen is Screen.Review or Screen.Completion;
        StartPanel.Visibility = When(_screen == Screen.Start);
        AnalysisPanel.Visibility = When(_screen == Screen.Analysis);
        ReviewPanel.Visibility = When(_screen == Screen.Review);
        CompletionPanel.Visibility = When(_screen == Screen.Completion);
        FoldersPanel.Visibility = When(_screen == Screen.Folders || _foldersOpen);
        FoldersVeil.Visibility = CloseFoldersButton.Visibility = When(_foldersOpen);
        FoldersTitleText.Text = _foldersOpen ? "Pastas" : "Confira as pastas";
        AnalyzeButtonText.Text = _foldersOpen ? "Analisar de novo" : "Analisar";
        FoldersNoteText.Text = DescribeSkippedFolders() ?? "Os originais são sempre preservados.";
        RouteButton.Visibility = When(hasResults);
        RouteSourceText.Text = FolderLabels.OfSources(_sourceFolders);
        RouteDestinationText.Text = FolderLabels.OfDestinations(PhotoDestination, VideoDestination);
        UpdatePreviewHost();
    }

    /// <summary>Diz o que ficará de fora da análise; nulo quando tudo será lido.</summary>
    private string? DescribeSkippedFolders()
    {
        var hasInnerDestination = LocalSources.Any(source => IsSameOrSubfolder(PhotoDestination, source) || IsSameOrSubfolder(VideoDestination, source));
        if (_sourceFolders.Any(source => PhoneSource.IsKey(source) || ScanOptions.IsWholeDrive(source)))
            return $"Ficam de fora: lixeira, sistema{(hasInnerDestination ? ", programas e as pastas de destino" : " e programas")}.";
        return hasInnerDestination ? "As pastas de destino ficam de fora da análise." : null;
    }

    /// <summary>O vídeo é uma janela do Windows e apareceria por cima do que for aberto sobre a revisão.</summary>
    private void UpdatePreviewHost() => PreviewHost.Visibility =
        _foldersOpen || DropOverlay.Visibility == Visibility.Visible ? Visibility.Hidden : Visibility.Visible;

    /// <summary>
    /// A área de clique do vídeo é outra janela, que a biblioteca só esconde ao fechar o app.
    /// Sem isto, ela continuaria invisível por cima do que ocupasse o lugar do vídeo.
    /// </summary>
    private void PreviewVideo_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (GetWindow(PreviewVideoClickArea) is not { } clickWindow || clickWindow == this) return;
        // Reaparecer não pode tirar o teclado das miniaturas.
        clickWindow.ShowActivated = false;
        clickWindow.Visibility = PreviewVideo.IsVisible ? Visibility.Visible : Visibility.Hidden;
    }

    private void Route_Click(object sender, RoutedEventArgs e) => ToggleFolders();
    private void FoldersVeil_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => ToggleFolders();

    private void ToggleFolders()
    {
        if (IsBusy) return;
        _foldersOpen = !_foldersOpen;
        ShowStatus(null);
        UpdateScreen();
        if (_foldersOpen) AnalyzeButton.Focus();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || FilterCombo.IsDropDownOpen) return;
        if (_foldersOpen) ToggleFolders();
        else if (_screen == Screen.Review && _picked.Count > 0) CloseDetails();
        else return;
        e.Handled = true;
    }

    /// <summary>Mostra um aviso no cartão de pastas; nulo o esconde.</summary>
    private void ShowStatus(string? text, string? details = null)
    {
        StatusText.Text = text ?? "";
        StatusText.ToolTip = details;
        StatusText.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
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
        if (folder is not null) AddSources([folder]);
    }

    private async void ChooseDevice_Click(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        button.IsEnabled = false;
        IReadOnlyList<DeviceChoice> devices;
        try { devices = await Task.Run(DeviceList.Read); }
        finally { button.IsEnabled = true; }

        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (var device in devices)
        {
            var choice = new MenuItem { Header = new TextBlock { Text = device.Label } };
            choice.Click += (_, _) => AddSources([device.Source]);
            menu.Items.Add(choice);
        }
        if (!devices.Any(device => PhoneSource.IsKey(device.Source)))
            menu.Items.Add(new MenuItem
            {
                Header = new TextBlock { Text = "Para usar um celular, ligue o cabo, desbloqueie a tela\ne permita a transferência de arquivos.", FontSize = 12 },
                IsEnabled = false
            });
        menu.IsOpen = true;
    }

    private void AddSources(IReadOnlyCollection<string> folders)
    {
        var added = folders.Where(folder => !_sourceFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)).ToArray();
        foreach (var folder in added) _sourceFolders.Add(folder);
        if (added.Length > 0) InvalidateAnalysis();
        else if (!_foldersOpen && _screen is Screen.Review or Screen.Completion) ToggleFolders();
        if (added.Length == 0) ShowStatus(folders.Count == 1 ? "Essa origem já estava na lista" : "Essas origens já estavam na lista");
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        var canDrop = FoldersPanel.IsEnabled && GetDroppedDirectories(e).Length > 0;
        e.Effects = canDrop ? DragDropEffects.Copy : DragDropEffects.None;
        _draggingFolders = canDrop;
        ShowDropOverlay(canDrop);
        e.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        // Este evento também ocorre ao passar de um elemento para outro: só esconde se nada continuar o arraste.
        _draggingFolders = false;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (!_draggingFolders) ShowDropOverlay(false); });
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        _draggingFolders = false;
        ShowDropOverlay(false);
        var directories = GetDroppedDirectories(e);
        if (FoldersPanel.IsEnabled && directories.Length > 0) AddSources(directories.Select(Path.GetFullPath).ToArray());
        e.Handled = true;
    }

    private void ShowDropOverlay(bool show)
    {
        DropOverlay.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        UpdatePreviewHost();
    }

    private static string[] GetDroppedDirectories(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
            return [];
        return paths.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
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
        PhotoDestination = folder;
        InvalidateAnalysis();
    }

    private void ChooseVideoDestination_Click(object sender, RoutedEventArgs e)
    {
        var folder = ChooseFolder("Escolha onde organizar os vídeos");
        if (folder is null) return;
        VideoDestination = folder;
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
        var cancellationToken = BeginOperation("Analisando datas e duplicados…");
        ShowScreen(Screen.Analysis);
        ClearResults();
        try
        {
            var isSearching = true;
            var progress = new Progress<int>(value =>
            {
                if (!IsBusy) return;
                isSearching = false;
                AnalysisProgress.Value = value;
                if (!cancellationToken.IsCancellationRequested) AnalysisText.Text = "Analisando datas e duplicados…";
            });
            var found = new Progress<int>(count =>
            {
                if (IsBusy && isSearching && !cancellationToken.IsCancellationRequested) AnalysisText.Text = $"Procurando no celular… {count}";
            });
            var result = await _scanner.ScanAsync(CurrentOptions(), progress, found, cancellationToken);
            foreach (var item in result.Items)
            {
                item.PropertyChanged += (_, args) => { if (args.PropertyName is nameof(MediaItem.IsSelected) or "") ScheduleSummaryRefresh(); };
            }
            _items.AddRange(result.Items);
            if (_items.Count == 0)
            {
                InvalidateAnalysis();
                ShowStatus("Nenhuma foto ou vídeo encontrado nessas pastas");
            }
            else
            {
                ShowScreen(Screen.Review);
                ApplyFilter();
            }
            ShowIssues("Itens fora da análise", "Não foi possível ler os itens abaixo, e eles não serão copiados:", result.Issues);
        }
        catch (OperationCanceledException)
        {
            InvalidateAnalysis();
            ShowStatus("Análise cancelada");
        }
        catch (Exception ex)
        {
            InvalidateAnalysis();
            ShowStatus("A análise não foi concluída");
            MessageBox.Show(ex.Message, "Não foi possível analisar", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            EndOperation();
        }
    }

    private ScanOptions CurrentOptions() => new(LocalSources.ToArray(), PhotoDestination,
        VideoDestination, SubfoldersCheckBox.IsChecked == true, Settings.FolderPattern,
        _sourceFolders.Where(PhoneSource.IsKey).Select(PhoneSource.FromKey).ToArray());

    private async void EditDate_Click(object sender, RoutedEventArgs e)
    {
        var items = _picked.ToArray();
        if (IsBusy || items.Length == 0) return;
        var dialog = new DateEditWindow(items.Length, items[^1].Name, items[^1].Date) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        SetInputsEnabled(false);
        OrganizeButton.IsEnabled = false;
        ShowProgress("Recalculando os destinos…");
        try
        {
            await _scanner.ChangeDateAsync(_items, items, dialog.SelectedDate, CurrentOptions());
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Não foi possível corrigir a data", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            SetInputsEnabled(true);
            ShowProgress(null);
            ApplyFilter();
            ShowDetails();
        }
    }

    private void Attention_Click(object sender, RoutedEventArgs e) =>
        FilterCombo.SelectedItem = FilterCombo.Items.OfType<ComboBoxItem>()
            .First(choice => (string)choice.Tag == (_filterKind == MediaFilterKind.Alerts ? nameof(MediaFilterKind.All) : nameof(MediaFilterKind.Alerts)));

    private void View_Click(object sender, RoutedEventArgs e)
    {
        Settings.ShowAsList = !Settings.ShowAsList;
        var picked = _picked;
        ApplyViewMode();
        ShowVisibleItems();
        PickInCurrentView(picked);
    }

    private void ApplyViewMode()
    {
        var list = Settings.ShowAsList;
        Gallery.Visibility = list ? Visibility.Collapsed : Visibility.Visible;
        FilesGrid.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
        ViewButton.ToolTip = list ? "Ver em miniaturas" : "Ver em lista";
        AutomationProperties.SetName(ViewButton, (string)ViewButton.ToolTip);
        ViewIcon.Data = Geometry.Parse(list
            ? "M 0,0 H 5 V 5 H 0 Z M 8,0 H 13 V 5 H 8 Z M 0,8 H 5 V 13 H 0 Z M 8,8 H 13 V 13 H 8 Z"
            : "M 0,1 H 13 M 0,6.5 H 13 M 0,12 H 13");
    }

    /// <summary>A lista acompanha o filtro sozinha; as miniaturas são refeitas a cada mudança.</summary>
    private void ShowVisibleItems()
    {
        if (!Settings.ShowAsList) Gallery.ShowItems(ItemsView.Cast<MediaItem>());
    }

    private void PickInCurrentView(IReadOnlyList<MediaItem> items)
    {
        if (!Settings.ShowAsList) { Gallery.Pick(items); return; }
        _syncingPicked = true;
        FilesGrid.UnselectAll();
        foreach (var item in items) FilesGrid.SelectedItems.Add(item);
        _syncingPicked = false;
        SetPicked(FilesGrid.SelectedItems.OfType<MediaItem>().ToArray());
        if (items.Count > 0) FilesGrid.ScrollIntoView(items[^1]);
    }

    private void Gallery_PickedChanged(object? sender, EventArgs e)
    {
        if (!Settings.ShowAsList) SetPicked(Gallery.Picked.ToArray());
    }

    private void Gallery_OpenRequested(object? sender, EventArgs e) => OpenLargePreview();

    private void SetPicked(IReadOnlyList<MediaItem> items)
    {
        _picked = items;
        ShowDetails();
        if (items.Count == 0) ClearPreview();
        else if (items[^1].SourcePath != _currentPreviewPath) LoadPreview(items[^1]);
    }

    private void CloseDetails_Click(object sender, RoutedEventArgs e) => CloseDetails();
    private void CloseDetails() => PickInCurrentView([]);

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
        ShowVisibleItems();
        EmptyText.Visibility = _items.Count > 0 && ItemsView.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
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
        if (!_hasEnoughSpace) return;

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

        var cancellationToken = BeginOperation($"Copiando 0 de {selected.Length}");
        var progress = new Progress<(int Current, int Total)>(value =>
        {
            if (!IsBusy || cancellationToken.IsCancellationRequested) return;
            ProgressBar.Value = value.Current * 100d / Math.Max(value.Total, 1);
            ProgressText.Text = $"Copiando {value.Current} de {value.Total}";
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
            EndOperation();
            return;
        }
        stopwatch.Stop();
        EndOperation();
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
        _finishedNote = result.WasCanceled || result.Failed > 0
            ? "Analise de novo para copiar o que faltou"
            : "Já organizados. Mude a marcação para copiar de novo";
        CloseDetails();
        RefreshSpaceSummary();
        UpdateOrganizeButtonState();
        var isComplete = !result.WasCanceled && result.Failed == 0;
        CompletionTitleText.Text = isComplete ? "Tudo organizado" : result.WasCanceled ? "Organização cancelada" : "Organização concluída";
        CompletionIconText.Text = isComplete ? "✓" : "!";
        CompletionIconText.SetResourceReference(TextBlock.ForegroundProperty, isComplete ? "SuccessTextBrush" : "AttentionBrush");
        CompletionIcon.SetResourceReference(Border.BackgroundProperty, isComplete ? "SuccessBackgroundBrush" : "ControlBackgroundBrush");
        CompletionSummaryText.Text = $"{CountLabel(result.CopiedPhotos, "foto")} e {CountLabel(result.CopiedVideos, "vídeo")} {(result.Copied == 1 ? "copiado" : "copiados")}, " +
            $"{CountLabel(result.Skipped, "ignorado")}, {(result.Failed == 0 ? "nenhuma falha" : CountLabel(result.Failed, "falha"))}.";
        CompletionSubtitleText.Text = result.WasCanceled
            ? $"{result.Processed} de {total} arquivos processados. Para continuar de onde parou, comece uma nova organização."
            : $"{CountLabel(result.Processed, "arquivo")} em {FormatDuration(elapsed)}";
        OpenPhotosButton.IsEnabled = result.CopiedPhotos > 0 && Directory.Exists(PhotoDestination);
        OpenVideosButton.IsEnabled = result.CopiedVideos > 0 && Directory.Exists(VideoDestination);
        ShowScreen(Screen.Completion);
    }

    private static string FormatDuration(TimeSpan elapsed) => elapsed.TotalSeconds < 1
        ? "menos de 1 segundo"
        : elapsed.TotalSeconds < 60
            ? $"{elapsed.TotalSeconds:0.#} segundos"
            : $"{(int)elapsed.TotalMinutes} min {elapsed.Seconds} s";

    private void CloseCompletion_Click(object sender, RoutedEventArgs e) => ShowScreen(Screen.Review);
    private void NewOrganization_Click(object sender, RoutedEventArgs e) => InvalidateAnalysis();
    private void OpenPhotos_Click(object sender, RoutedEventArgs e) => OpenDestination(PhotoDestination);
    private void OpenVideos_Click(object sender, RoutedEventArgs e) => OpenDestination(VideoDestination);

    private static void OpenDestination(string path)
    {
        if (Directory.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void FilesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Settings.ShowAsList && !_syncingPicked) SetPicked(FilesGrid.SelectedItems.OfType<MediaItem>().ToArray());
    }

    private void FilesGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(FilesGrid, (DependencyObject)e.OriginalSource) is DataGridRow) OpenLargePreview();
    }

    private void ShowDetails()
    {
        DetailsPanel.Visibility = _picked.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_picked.Count == 0) return;
        var item = _picked[^1];
        var many = _picked.Count > 1;
        SelectedNameText.Text = many ? $"{_picked.Count} arquivos" : item.Name;
        SelectedDateSourceText.Text = many ? "Datas" : item.DateSource;
        var (first, last) = (_picked.Min(picked => picked.Date.Date), _picked.Max(picked => picked.Date.Date));
        SelectedDateText.Text = first == last ? item.DateLabel : $"{first:dd/MM/yyyy} a {last:dd/MM/yyyy}";
        SelectedSourceText.Text = SamePathOrCount(_picked.Select(picked => Path.GetDirectoryName(picked.SourcePath)));
        SelectedDestinationText.Text = many ? SamePathOrCount(_picked.Select(picked => Path.GetDirectoryName(picked.DestinationPath))) : item.DestinationPath;
        var note = many ? null : DescribeAttention(item);
        NotePanel.Visibility = note is null ? Visibility.Collapsed : Visibility.Visible;
        NoteText.Text = note ?? "";
        NoteDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,
            item.DuplicateKind is DuplicateKind.InSource or DuplicateKind.IdenticalAtDestination ? "MutedTextBrush" : "AttentionBrush");
        EditDateButton.Content = many ? "Corrigir datas" : "Corrigir data";
        CopyCheckBox.Content = many ? "Copiar estes arquivos" : "Copiar este arquivo";
        RefreshCopyCheckBox();
    }

    private static string SamePathOrCount(IEnumerable<string?> folders)
    {
        var distinct = folders.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return distinct.Length == 1 ? distinct[0] ?? "" : $"{distinct.Length} pastas diferentes";
    }

    private static string? DescribeAttention(MediaItem item) => item.DuplicateKind switch
    {
        DuplicateKind.InSource => $"O mesmo conteúdo já aparece em {item.DuplicateOf}. Por isso, veio desmarcado.",
        DuplicateKind.IdenticalAtDestination => $"Uma cópia idêntica já está em {item.DuplicateOf}. Por isso, veio desmarcado.",
        DuplicateKind.NameConflictAtDestination => "Outro arquivo já usa este nome no destino. Ao organizar, você escolhe o que fazer.",
        _ when item.IsRenamed => $"Outro arquivo tem este mesmo nome. Os dois serão copiados, e este vira {Path.GetFileName(item.DestinationPath)}.",
        _ when item.HasUncertainDate => "O arquivo não guarda a data em que foi feito. Confira antes de copiar.",
        _ => null
    };

    private void RefreshCopyCheckBox() => CopyCheckBox.IsChecked = _picked.Count > 0 && _picked.All(item => item.IsSelected);

    private void CopyCheckBox_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _picked) item.IsSelected = CopyCheckBox.IsChecked == true;
    }

    private void Preview_Click(object sender, MouseButtonEventArgs e) => OpenLargePreview();

    private void OpenLargePreview()
    {
        if (_picked.Count == 0) return;
        var item = _picked[^1];
        StopPreview();
        new PreviewWindow(item) { Owner = this }.ShowDialog();
        if (_picked.Count > 0) LoadPreview(_picked[^1]);
    }

    private async void LoadPreview(MediaItem item)
    {
        StopPreview();
        _currentPreviewPath = item.SourcePath;
        var request = _previewRequest;
        // A miniatura já carregada evita um quadro vazio enquanto a imagem maior é aberta.
        PreviewImage.Source = item.Kind == MediaKind.Photo ? ThumbnailLoader.GetCached(item.SourcePath)?.Image : null;
        PreviewPlaceholder.Visibility = PreviewVideo.Visibility = Visibility.Collapsed;
        if (item is { Kind: MediaKind.Video, Source: PortableFile })
        {
            // Tocar exige trazer o vídeo inteiro pelo cabo; isso só acontece quando ele é ampliado.
            PreviewImage.Source = ThumbnailLoader.GetCached(item.SourcePath)?.Image;
            if (PreviewImage.Source is not null) return;
            PreviewPlaceholder.Text = "Clique para trazer o vídeo do celular e assistir.";
            PreviewPlaceholder.Visibility = Visibility.Visible;
            return;
        }
        if (item.Kind == MediaKind.Video)
        {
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
            var photo = await Task.Run(() => LoadPreviewPhoto(item));
            if (request == _previewRequest) PreviewImage.Source = photo;
        }
        // Fotos danificadas ou sem suporte geram erros variados do Windows.
        catch (Exception)
        {
            if (request != _previewRequest || PreviewImage.Source is not null) return;
            PreviewPlaceholder.Text = "Não foi possível gerar a prévia deste arquivo.";
            PreviewPlaceholder.Visibility = Visibility.Visible;
        }
    }

    private static BitmapSource LoadPreviewPhoto(MediaItem item)
    {
        const int side = 640;
        try { return PhotoLoader.Load(item.Source, side); }
        catch (Exception) when (item.Source is PortableFile)
        {
            // O Windows pode não abrir o formato, como HEIC, mas o celular oferece uma miniatura pronta.
            using var remote = ((PortableFile)item.Source).OpenThumbnail();
            if (remote is null) throw;
            using var memory = new MemoryStream();
            remote.CopyTo(memory);
            memory.Position = 0;
            return PhotoLoader.Load(memory, side);
        }
    }

    private void StopPreview()
    {
        _previewRequest++;
        _previewPlayer.Stop();
        _previewMedia?.Dispose();
        _previewMedia = null;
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
        if (_picked.Count == 0 || _picked[^1] is not { Kind: MediaKind.Video } shown || shown.SourcePath != _currentPreviewPath) return;
        PreviewVideo.Visibility = Visibility.Collapsed;
        PreviewPlaceholder.Text = "Não foi possível gerar a prévia deste vídeo.";
        PreviewPlaceholder.Visibility = Visibility.Visible;
    }

    private void HeaderSelectAll_Click(object sender, RoutedEventArgs e)
    {
        var select = sender is CheckBox { IsChecked: true };
        // Com um filtro ativo, só muda o que está à vista.
        foreach (var item in ItemsView.Cast<MediaItem>().ToArray()) item.IsSelected = select;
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
            _finishedNote = null;
            RefreshSelectionSummary();
        });
    }

    private void RefreshSelectionSummary()
    {
        // Conta tudo: itens marcados e escondidos pelo filtro também serão copiados.
        var selected = _items.Count(item => item.IsSelected);
        SummaryText.Text = $"{selected} de {CountLabel(_items.Count, "arquivo")}";
        var attention = _items.Count(item => item.NeedsAttention || item.HasUncertainDate);
        var onlyAttention = _filterKind == MediaFilterKind.Alerts;
        AttentionText.Text = onlyAttention ? "Mostrar todos os arquivos"
            : attention == 0 ? "Nada pede atenção"
            : attention == 1 ? "1 arquivo pede atenção" : $"{attention} arquivos pedem atenção";
        AttentionDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, attention == 0 ? "SuccessTextBrush" : "AttentionBrush");
        AttentionButton.IsEnabled = attention > 0 || onlyAttention;
        SelectAllCheckBox.IsChecked = !ItemsView.IsEmpty && ItemsView.Cast<MediaItem>().All(item => item.IsSelected);
        Gallery.RefreshMonths();
        RefreshCopyCheckBox();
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
            SpaceStatusText.Text = "Marque o que deseja copiar";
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
        var size = FormatBytes(requiredTotal);
        SpaceStatusText.Text = _finishedNote is not null ? _finishedNote
            : !_hasEnoughSpace ? $"{size}, espaço insuficiente no destino"
            : unknownSpace || !sizesKnown ? $"{size}, espaço livre não verificado"
            : $"{size}, há espaço no destino";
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
        OrganizeButton.IsEnabled = !IsBusy && _finishedNote is null && _hasEnoughSpace && _items.Any(item => item.IsSelected);

    private sealed record VolumeSpace(string Root, long Required, long Available, bool IsKnown);

    private void About_Click(object sender, RoutedEventArgs e) =>
        new AboutWindow { Owner = this }.ShowDialog();

    private bool ValidateFolders()
    {
        if (_sourceFolders.Count == 0) return Warn("Adicione ao menos uma pasta de origem.");
        if (LocalSources.FirstOrDefault(folder => !Directory.Exists(folder)) is { } missingSource)
            return Warn($"Esta pasta de origem não está disponível:\n{missingSource}\n\nConecte o disco ou remova a pasta da lista.");
        if (string.IsNullOrWhiteSpace(PhotoDestination) || string.IsNullOrWhiteSpace(VideoDestination))
            return Warn("Escolha os destinos de fotos e vídeos.");
        if (new[] { PhotoDestination, VideoDestination }.FirstOrDefault(folder => !Directory.Exists(folder)) is { } missingDestination)
            return Warn($"Esta pasta de destino não está disponível:\n{missingDestination}\n\nConecte o disco ou escolha outra pasta.");
        if (LocalSources.Any(source => IsSameFolder(PhotoDestination, source) || IsSameFolder(VideoDestination, source)))
            return Warn("A origem e o destino não podem ser a mesma pasta.");
        return true;
    }

    private static bool IsSameFolder(string first, string second) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)), StringComparison.OrdinalIgnoreCase);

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
        PhotoDestination = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        VideoDestination = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
    }

    /// <summary>
    /// Recupera as pastas da última vez. As indisponíveis, como as de um HD desligado, continuam na tela:
    /// trocá-las sozinho poderia levar as cópias para o lugar errado.
    /// </summary>
    private void RestoreFolders()
    {
        SubfoldersCheckBox.IsChecked = Settings.IncludeSubfolders;
        foreach (var folder in Settings.SourceFolders) _sourceFolders.Add(folder);
        if (!string.IsNullOrWhiteSpace(Settings.PhotoDestination)) PhotoDestination = Settings.PhotoDestination;
        if (!string.IsNullOrWhiteSpace(Settings.VideoDestination)) VideoDestination = Settings.VideoDestination;

        var unavailable = LocalSources.Append(PhotoDestination).Append(VideoDestination)
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(folder => !Directory.Exists(folder)).ToArray();
        InvalidateAnalysis();
        if (unavailable.Length > 0)
            ShowStatus(unavailable.Length == 1 ? $"Pasta não disponível: {FolderLabels.NameOf(unavailable[0])}" : $"{unavailable.Length} pastas não estão disponíveis",
                string.Join(Environment.NewLine, unavailable));
    }

    /// <summary>Volta às pastas: qualquer mudança nelas torna a análise anterior inválida.</summary>
    private void InvalidateAnalysis()
    {
        ClearResults();
        ShowStatus(null);
        ShowScreen(_sourceFolders.Count == 0 ? Screen.Start : Screen.Folders);
    }

    private void ClearResults()
    {
        PickInCurrentView([]);
        _items.Clear();
        ResetFilter();
        ShowVisibleItems();
        ThumbnailLoader.Clear();
        _hasEnoughSpace = true;
        _finishedNote = null;
    }

    private void ClearPreview()
    {
        StopPreview();
        _currentPreviewPath = null;
        PreviewImage.Source = null;
        PreviewVideo.Visibility = PreviewPlaceholder.Visibility = Visibility.Collapsed;
    }

    /// <summary>Trava as opções que mudariam o resultado e troca o botão de organizar pelo de cancelar.</summary>
    private CancellationToken BeginOperation(string status)
    {
        _operation = new CancellationTokenSource();
        SetInputsEnabled(false);
        OrganizeButton.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = Visibility.Visible;
        CancelButton.IsEnabled = CancelAnalysisButton.IsEnabled = true;
        AnalysisText.Text = status;
        AnalysisProgress.Value = 0;
        ShowProgress(status);
        return _operation.Token;
    }

    private void EndOperation()
    {
        _operation?.Dispose();
        _operation = null;
        SetInputsEnabled(true);
        CancelButton.Visibility = Visibility.Collapsed;
        OrganizeButton.Visibility = Visibility.Visible;
        ShowProgress(null);
        UpdateOrganizeButtonState();
        if (_closeAfterOperation) Dispatcher.BeginInvoke(Close);
    }

    private void SetInputsEnabled(bool enabled)
    {
        FoldersPanel.IsEnabled = RouteButton.IsEnabled = BrandMenuButton.IsEnabled = EditDateButton.IsEnabled = enabled;
    }

    /// <summary>Troca o resumo da barra pelo andamento; nulo volta ao resumo.</summary>
    private void ShowProgress(string? text)
    {
        ProgressText.Text = text ?? "";
        ProgressBar.Value = 0;
        ProgressPanel.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        SelectionPanel.Visibility = text is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => CancelOperation();

    private void CancelOperation()
    {
        CancelButton.IsEnabled = CancelAnalysisButton.IsEnabled = false;
        AnalysisText.Text = ProgressText.Text = "Cancelando…";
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
        Settings.PhotoDestination = PhotoDestination;
        Settings.VideoDestination = VideoDestination;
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
