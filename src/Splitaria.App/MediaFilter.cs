using Splitaria.Core;
using System.Globalization;
using System.IO;

namespace Splitaria.App;

public enum MediaFilterKind { All, Photos, Videos, Alerts, UncertainDate, NotSelected }

internal static class MediaFilter
{
    public static bool Matches(MediaItem item, MediaFilterKind kind, string search)
    {
        var matchesKind = kind switch
        {
            MediaFilterKind.Photos => item.Kind == MediaKind.Photo,
            MediaFilterKind.Videos => item.Kind == MediaKind.Video,
            MediaFilterKind.Alerts => item.NeedsAttention || item.HasUncertainDate,
            MediaFilterKind.UncertainDate => item.HasUncertainDate,
            MediaFilterKind.NotSelected => !item.IsSelected,
            _ => true
        };
        if (!matchesKind || search.Length == 0) return matchesKind;
        return Contains(item.Name, search) || Contains(Path.GetFileName(Path.GetDirectoryName(item.SourcePath)) ?? "", search)
            || Contains(item.DateLabel, search);
    }

    private static bool Contains(string text, string search) => CultureInfo.InvariantCulture.CompareInfo
        .IndexOf(text, search, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
}
