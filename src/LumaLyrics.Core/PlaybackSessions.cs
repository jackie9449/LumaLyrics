namespace LumaLyrics.Core;

/// <summary>Only explicit system session IDs are selectable; a disconnected preference never redirects a command.</summary>
public static class PlaybackSessions
{
    public static bool IsApple(string? id)=>!string.IsNullOrWhiteSpace(id) && id.Contains("AppleMusic",StringComparison.OrdinalIgnoreCase);
    public static string? NormalizePreference(string? id)=>string.IsNullOrWhiteSpace(id)?null:id;
    public static string? Choose(IEnumerable<string> available,string? preferred,string? systemCurrent,string? previous)
    {
        var ids=available.Where(id=>!string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if(NormalizePreference(preferred) is { } pinned)
            return ids.Contains(pinned,StringComparer.Ordinal)?pinned:null;
        // Preserve the previous Apple session while it is available. On first start Apple
        // remains the preferred integration; otherwise follow Windows' current session.
        string? apple=IsApple(previous)&&ids.Contains(previous!,StringComparer.Ordinal)?previous:
            IsApple(systemCurrent)&&ids.Contains(systemCurrent!,StringComparer.Ordinal)?systemCurrent:
            ids.FirstOrDefault(IsApple);
        return apple ?? (ids.Contains(systemCurrent!,StringComparer.Ordinal)?systemCurrent:
            ids.Contains(previous!,StringComparer.Ordinal)?previous:ids.FirstOrDefault());
    }
    public static bool NativeAppleAllowed(string? preference,string? selected)
        =>(NormalizePreference(preference) is null || IsApple(preference)) && (selected is null || IsApple(selected));
}
