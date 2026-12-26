using LumaLyrics.Core;

namespace LumaLyrics.Infrastructure;

public enum AlbumLyricSource { NetEase, QqMusic, Lrclib, Amll, Kugou }
public enum AlbumSourceApplyMode { LyricsOnly, TranslationOnly, LyricsAndTranslation }
public enum AlbumSourceLookupStatus { Found, NotFound, Ambiguous, QualityRejected, Mismatch, TransientError, NotRequired, Instrumental }
public enum AlbumApplyOrigin { Seed, Batch }

public static class AlbumSourceInfo
{
    public static string DisplayName(AlbumLyricSource source) => source switch
    {
        AlbumLyricSource.NetEase => "网易云音乐", AlbumLyricSource.QqMusic => "QQ 音乐",
        AlbumLyricSource.Lrclib => "LRCLIB", AlbumLyricSource.Amll => "AMLL TTML",
        AlbumLyricSource.Kugou => "酷狗音乐", _ => throw new ArgumentOutOfRangeException(nameof(source))
    };
    public static string ModeLabel(AlbumSourceApplyMode mode) => mode switch
    {
        AlbumSourceApplyMode.LyricsOnly => "原词", AlbumSourceApplyMode.TranslationOnly => "译文",
        AlbumSourceApplyMode.LyricsAndTranslation => "原词与译文", _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };
    public static bool SupportsTranslation(AlbumLyricSource source) => source != AlbumLyricSource.Lrclib;
    public static CommunityTranslationSource? ToCommunitySource(AlbumLyricSource source) =>
        SupportsTranslation(source) ? Enum.Parse<CommunityTranslationSource>(source.ToString()) : null;
    public static AlbumLyricSource FromCommunitySource(CommunityTranslationSource source) =>
        Enum.Parse<AlbumLyricSource>(source.ToString());
    public static bool TryFromLyricsCandidate(LyricsCandidate candidate, out AlbumLyricSource source)
    {
        foreach (var value in new[]{ AlbumLyricSource.NetEase, AlbumLyricSource.QqMusic, AlbumLyricSource.Lrclib, AlbumLyricSource.Amll })
        {
            var name = value == AlbumLyricSource.Lrclib ? "LRCLIB" : value.ToString();
            if (candidate.ProviderName == name || string.IsNullOrWhiteSpace(candidate.ProviderName) &&
                (candidate.SourceLabel.StartsWith(name, StringComparison.Ordinal) ||
                 candidate.SourceLabel.StartsWith(DisplayName(value), StringComparison.Ordinal)))
            { source = value; return true; }
        }
        source = default;
        return false;
    }
    public static long DurationBucket(double? ms) => ms is > 0 && double.IsFinite(ms.Value)
        ? (long)Math.Round(ms.Value / 1000.0) : -1L;
    internal static bool Compatible(double? a, double? b) =>
        DurationBucket(a) < 0 || DurationBucket(b) < 0 || Math.Abs(a!.Value - b!.Value) <= 5000;
}

public sealed record AlbumSourcePreference(string AlbumKey, string PreferenceId, string Album, string Artist,
    long? AppleAlbumId, AlbumLyricSource? LyricsSource, long LyricsGeneration,
    AlbumLyricSource? TranslationSource, long TranslationGeneration, DateTimeOffset UpdatedUtc);
public sealed record AlbumSourceProgress(bool Running, string Album, AlbumLyricSource Source, AlbumSourceApplyMode Mode,
    int Completed, int Total, int Updated, int SkippedProtected, int NotFound, int Failed, string Message,
    int NotRequired = 0, int Instrumental = 0, int Mismatch = 0, int SeedSkipped = 0)
{
    public int Processed => Completed + Failed;
    public int MissingOriginal { get; init; }
    public int MissingTranslation { get; init; }
    public int IncompatibleTranslation { get; init; }
    public int OtherNotFound => NotFound - MissingOriginal;
    public int OtherMismatch => Mismatch - MissingTranslation - IncompatibleTranslation;
    public AlbumSourceProgress Count(AlbumSourceTrackResult result)
    {
        if (result.Updated) return this with { Updated=Updated+1, Completed=Completed+1 };
        if (result.Protected) return this with { SkippedProtected=SkippedProtected+1, Completed=Completed+1 };
        return result.Status switch
        {
            AlbumSourceLookupStatus.TransientError => this with { Failed=Failed+1 },
            AlbumSourceLookupStatus.NotRequired => this with { NotRequired=NotRequired+1, Completed=Completed+1 },
            AlbumSourceLookupStatus.Instrumental => this with { Instrumental=Instrumental+1, Completed=Completed+1 },
            AlbumSourceLookupStatus.NotFound => this with { NotFound=NotFound+1, Completed=Completed+1,
                MissingOriginal=MissingOriginal+(result.Reason is "missing-original" or "no-reference-original" ? 1 : 0) },
            _ => this with { Mismatch=Mismatch+1, Completed=Completed+1,
                MissingTranslation=MissingTranslation+(result.Reason=="missing-translation" ? 1 : 0),
                IncompatibleTranslation=IncompatibleTranslation+(result.Reason=="translation-incompatible" ? 1 : 0) }
        };
    }
}
public sealed record CommunitySameOriginalSource(CommunityTranslationSource Source, Track Track, string OriginalRaw,
    string OriginalSourceLabel, string OriginalProviderJson);
public sealed record AlbumCommitGuard(AlbumSourcePreference Preference, AlbumSourceApplyMode Mode,
    Func<bool>? IsCurrent = null);
public sealed record AlbumSourceTrackResult(AlbumSourceLookupStatus Status, bool Updated = false,
    bool Protected = false, string? BindingId = null, string? RawHash = null, string? Revision = null,
    AlbumSourcePreference? Preference = null, bool OriginalChanged = false, string? Reason = null);
public sealed record AlbumOriginalExpectation(LyricsBinding? Binding, string? ExpectedOldTranslationRevision,
    bool Ambiguous = false, bool Applied = false, bool IndividualTranslation = false);
internal sealed record AlbumLookup(AlbumSourceLookupStatus Status, LyricsCandidate? Original = null,
    ChineseTranslation? Translation = null, string? Reason = null);
internal sealed record AlbumBindingSnapshot(string? TrackId, LyricsBinding? Binding, bool Ambiguous, string? Origin);
