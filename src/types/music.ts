export type AudioFormat = 'MP3' | 'FLAC' | 'OGG' | 'WAV';

export type ThemeMode = 'light' | 'dark' | 'system';

export type SmartPlaylistKey =
  | 'never_played'
  | 'newest_tracks'
  | 'random_mix'
  | 'forgotten'
  | 'recently_played'
  | 'loved';

export type ScrobbleProviderId = 'lastfm' | 'librefm' | 'listenbrainz';

export interface TrackRecord {
  id: number;
  relative_path: string;
  file_name: string;
  file_mtime: number;
  file_size: number;
  title: string;
  artist: string;
  album: string;
  track_number: number | null;
  year: number | null;
  genre: string | null;
  duration_sec: number;
  format: AudioFormat;
  sample_rate: number | null;
  bit_depth: number | null;
  bitrate: number | null;
  cover_data_url: string | null;
  is_liked: boolean;
  play_count: number;
  last_played_at: string | null;
  mbid_recording?: string | null;
  mbid_release?: string | null;
  mbid_artist?: string | null;
  indexed_at: string;
  updated_at: string;
  missing: boolean;
}

export interface TrackUpsertInput {
  relative_path: string;
  file_name: string;
  file_mtime: number;
  file_size: number;
  title: string;
  artist: string;
  album: string;
  track_number?: number | null;
  year?: number | null;
  genre?: string | null;
  duration_sec: number;
  format: AudioFormat;
  sample_rate?: number | null;
  bit_depth?: number | null;
  bitrate?: number | null;
  cover_data_url?: string | null;
  mbid_recording?: string | null;
  mbid_release?: string | null;
  mbid_artist?: string | null;
}

export interface TrackFingerprint {
  relative_path: string;
  file_mtime: number;
  file_size: number;
  missing: boolean;
}

export interface SyncResult {
  added: number;
  updated: number;
  restored: number;
  markedMissing: number;
  unchanged: number;
  totalActive: number;
}

export interface PlaylistRecord {
  id: number;
  name: string;
  color_dot: string;
  track_count: number;
  total_duration_sec: number;
  created_at: string;
}

export interface SmartPlaylistCounts {
  library: number;
  never_played: number;
  newest_tracks: number;
  random_mix: number;
  forgotten: number;
  recently_played: number;
  loved: number;
}

export interface PlayEventRecord {
  id: number;
  track_id: number;
  title: string;
  artist: string;
  album: string;
  format: AudioFormat;
  cover_data_url: string | null;
  played_at: string;
  duration_listened_sec: number;
}

export type StatsPeriod = 'weekly' | 'monthly' | 'yearly' | 'total';

export interface TopAlbumStat {
  album: string;
  artist: string;
  play_count: number;
  track_count: number;
  cover_data_url: string | null;
}

export interface LibraryStatsSummary {
  period: StatsPeriod;
  total_tracks: number;
  total_plays: number;
  total_listening_sec: number;
  never_played_count: number;
  loved_count: number;
  top_tracks: TrackRecord[];
  top_albums: TopAlbumStat[];
  top_artists: Array<{ artist: string; play_count: number; track_count: number }>;
  recent_events: PlayEventRecord[];
}

export interface ScrobbleProviderView {
  id: ScrobbleProviderId;
  display_name: string;
  enabled: boolean;
  username: string;
  api_key: string;
  has_api_secret: boolean;
  api_secret_masked: string;
  has_app_credentials: boolean;
  has_built_in_credentials: boolean;
  has_session_key: boolean;
  session_key_masked: string;
  has_user_token: boolean;
  user_token_masked: string;
  last_sync_at: string | null;
}

export interface ScrobbleQueueRecord {
  id: number;
  provider: ScrobbleProviderId;
  track_id: number | null;
  artist: string;
  title: string;
  album: string;
  duration_sec: number;
  listened_at: number;
  mbid_recording?: string | null;
  mbid_release?: string | null;
  mbid_artist?: string | null;
  status: 'pending' | 'sent' | 'failed';
  error_message: string | null;
  attempts: number;
  created_at: string;
  sent_at: string | null;
}

export interface AppSettings {
  theme_mode: ThemeMode;
  indexed_directory_name: string;
  scan_on_startup: boolean;
  last_indexed_at: string;
}

export interface ClementineImportResult {
  clementineTracksWithPlays: number;
  matchedTracks: number;
  updatedTracks: number;
  unchangedTracks: number;
}

