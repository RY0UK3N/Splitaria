using Splitaria.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Splitaria.App;

/// <summary>Miniatura de cantos arredondados que só ocupa memória enquanto está na tela.</summary>
public sealed class ThumbnailImage : Border
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(nameof(Item), typeof(MediaItem),
        typeof(ThumbnailImage), new PropertyMetadata(null, (sender, _) => ((ThumbnailImage)sender).Reload()));
    public static readonly DependencyProperty HasFailedProperty = DependencyProperty.Register(nameof(HasFailed), typeof(bool), typeof(ThumbnailImage));
    public static readonly DependencyProperty DurationLabelProperty = DependencyProperty.Register(nameof(DurationLabel), typeof(string),
        typeof(ThumbnailImage), new PropertyMetadata("Vídeo"));
    private ThumbnailLoader.Request? _request;

    public ThumbnailImage()
    {
        Loaded += (_, _) => { if (Background is null && _request is null) Reload(); };
        Unloaded += (_, _) => Release();
    }

    public MediaItem? Item { get => (MediaItem?)GetValue(ItemProperty); set => SetValue(ItemProperty, value); }
    /// <summary>O arquivo não tem miniatura; a tela mostra o nome dele.</summary>
    public bool HasFailed { get => (bool)GetValue(HasFailedProperty); private set => SetValue(HasFailedProperty, value); }
    public string DurationLabel { get => (string)GetValue(DurationLabelProperty); private set => SetValue(DurationLabelProperty, value); }

    private void Reload()
    {
        Release();
        if (Item is not { } item) return;
        if (ThumbnailLoader.GetCached(item.SourcePath) is { } cached) Show(cached);
        else _request = ThumbnailLoader.Load(item, Show);
    }

    private void Release()
    {
        _request?.Cancel();
        _request = null;
        Background = null;
        HasFailed = false;
        DurationLabel = "Vídeo";
    }

    private void Show(Thumbnail thumbnail)
    {
        _request = null;
        HasFailed = thumbnail.Image is null;
        if (thumbnail.Duration is { } duration)
            DurationLabel = duration.ToString(duration.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");
        if (thumbnail.Image is null) return;
        var brush = new ImageBrush(thumbnail.Image) { Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
        brush.Freeze();
        Background = brush;
    }
}
