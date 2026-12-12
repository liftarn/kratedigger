using System;

namespace AetherAudio.Models;

public enum AudioFormat
{
    MP3,
    FLAC,
    OGG,
    WAV
}

public enum ThemePreference
{
    Light,
    Dark,
    System
}

public enum SmartPlaylistType
{
    Library,
    NeverPlayed,
    ForgottenTracks,
    RecentlyPlayed,
    LovedTracks
}

public enum ScrobbleProviderKind
{
    LastFm,
    LibreFm,
    ListenBrainz
}

public sealed class TrackItem
{
    public long Id { get; set; }
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public long FileMtimeUtcTicks { get; set; }
    public long FileSize { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string Album { get; set; } = string.Empty;
    public int? TrackNumber { get; set; }
    public double DurationSeconds { get; set; }
    public AudioFormat Format { get; set; }
    public int? SampleRate { get; set; }
    public int? BitDepth { get; set; }
    public byte[]? CoverArtBytes { get; set; }
    public bool IsLiked { get; set; }
    public int PlayCount { get; set; }
    public DateTimeOffset? LastPlayedAt { get; set; }
    public bool Missing { get; set; }
}

public sealed record TrackFingerprint(
    string FilePath,
    long FileMtimeUtcTicks,
    long FileSize,
    bool Missing
);

public sealed record SyncSummary(
    int Added,
    int Updated,
    int Restored,
    int MarkedMissing,
    int Unchanged
);

public sealed class ScrobbleProviderConfig
{
    public ScrobbleProviderKind Kind { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public string Username { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public string ApiSecret { get; set; } = string.Empty;
    public string SessionKey { get; set; } = string.Empty;
    public string UserToken { get; set; } = string.Empty;
    public DateTimeOffset? LastSyncAt { get; set; }
}

public sealed class ScrobbleQueueEntry
{
    public long Id { get; set; }
    public ScrobbleProviderKind Provider { get; set; }
    public long? TrackId { get; set; }
    public string Artist { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Album { get; set; } = string.Empty;
    public int DurationSeconds { get; set; }
    public long ListenedAtUnix { get; set; }
    public string Status { get; set; } = "pending";
    public string? ErrorMessage { get; set; }
    public int Attempts { get; set; }
}
