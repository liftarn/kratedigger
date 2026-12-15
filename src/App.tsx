import { Menu } from 'lucide-react';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { KratediggerIcon } from './components/KratediggerIcon.tsx';
import { QueueDrawer } from './components/QueueDrawer.tsx';
import { SettingsView } from './components/SettingsView.tsx';
import { Sidebar, type NavDestination } from './components/Sidebar.tsx';
import { StatisticsView } from './components/StatisticsView.tsx';
import { TrackLibraryView, type SortColumn } from './components/TrackLibraryView.tsx';
import { TransportBar } from './components/TransportBar.tsx';
import { useTheme } from './hooks/useTheme.ts';
import {
  clearLiveAudioFiles,
  clearSavedDirectoryHandle,
  getLiveAudioFile,
  getLiveFileCount,
  indexDirectoryHandle,
  indexFileList,
  loadSavedDirectoryHandle,
  queryDirectoryPermission,
  saveDirectoryHandle,
  supportsDirectoryPicker,
  type ScanProgress,
} from './lib/directoryHandles.ts';
import type {
  AppSettings,
  AudioFormat,
  ClementineImportResult,
  LibraryStatsSummary,
  PlaylistRecord,
  ScrobbleProviderView,
  ScrobbleQueueRecord,
  SmartPlaylistCounts,
  SmartPlaylistKey,
  StatsPeriod,
  SyncResult,
  ThemeMode,
  TrackRecord,
} from './types/music.ts';

interface ToastMessage {
  id: number;
  text: string;
  tone: 'info' | 'success' | 'error';
}

export default function App() {
  const [nav, setNav] = useState<NavDestination>({ type: 'library' });
  const [mobileMenuOpen, setMobileMenuOpen] = useState(false);
  const [queueOpen, setQueueOpen] = useState(false);

  const [settings, setSettings] = useState<AppSettings>({
    theme_mode: 'dark',
    indexed_directory_name: '',
    scan_on_startup: true,
    last_indexed_at: '',
  });

  const { themeMode, resolvedTheme, setThemeMode } = useTheme(settings.theme_mode);

  const LIBRARY_PAGE_SIZE = 200;
  const [tracks, setTracks] = useState<TrackRecord[]>([]);
  const [libraryLimit, setLibraryLimit] = useState(LIBRARY_PAGE_SIZE);
  const [libraryTotals, setLibraryTotals] = useState<{
    totalCount: number;
    totalDurationSec: number;
    formats: AudioFormat[];
  }>({
    totalCount: 0,
    totalDurationSec: 0,
    formats: [],
  });
  const [tracksLoading, setTracksLoading] = useState(true);
  const [counts, setCounts] = useState<SmartPlaylistCounts>({
    library: 0,
    never_played: 0,
    newest_tracks: 0,
    random_mix: 0,
    forgotten: 0,
    recently_played: 0,
    loved: 0,
  });
  const [playlists, setPlaylists] = useState<PlaylistRecord[]>([]);
  const [statsPeriod, setStatsPeriod] = useState<StatsPeriod>('total');
  const [stats, setStats] = useState<LibraryStatsSummary | null>(null);
  const [statsLoading, setStatsLoading] = useState(false);
  const [providers, setProviders] = useState<ScrobbleProviderView[]>([]);
  const [scrobbleQueue, setScrobbleQueue] = useState<ScrobbleQueueRecord[]>([]);

  // Search & sorting
  const [searchQuery, setSearchQuery] = useState('');
  const [sortColumn, setSortColumn] = useState<SortColumn>('default');
  const [sortDirection, setSortDirection] = useState<'asc' | 'desc'>('asc');

  // Directory scanning state
  const [scanning, setScanning] = useState(false);
  const [scanProgress, setScanProgress] = useState<ScanProgress | null>(null);
  const [hasSavedHandle, setHasSavedHandle] = useState(false);
  const [needsFolderRelink, setNeedsFolderRelink] = useState(false);
  const savedHandleRef = useRef<FileSystemDirectoryHandle | null>(null);
  const folderInputRef = useRef<HTMLInputElement | null>(null);

  // Audio playback state
  const audioRef = useRef<HTMLAudioElement | null>(null);
  const activeObjectUrlRef = useRef<string | null>(null);
  const [playQueue, setPlayQueue] = useState<TrackRecord[]>([]);
  const playQueueRef = useRef<TrackRecord[]>([]);
  const [currentTrack, setCurrentTrack] = useState<TrackRecord | null>(null);
  const [isPlaying, setIsPlaying] = useState(false);
  const [currentTime, setCurrentTime] = useState(0);
  const [duration, setDuration] = useState(0);
  const [volume, setVolume] = useState(0.85);
  const [isMuted, setIsMuted] = useState(false);
  const [shuffle, setShuffle] = useState(false);
  const [repeatMode, setRepeatMode] = useState<'off' | 'all' | 'one'>('off');

  // Scrobble threshold tracking per play session
  const [scrobbledThisPlay, setScrobbledThisPlay] = useState(false);
  const [listenedSeconds, setListenedSeconds] = useState(0);
  const listenedSecRef = useRef(0);
  const lastAudioTimeRef = useRef(0);
  const scrobbledRef = useRef(false);
  const recordingPlayRef = useRef(false);
  const dynamicSmartQueueRef = useRef<'never_played' | 'random_mix' | 'forgotten' | null>(null);
  const heldNeverPlayedIdRef = useRef<number | null>(null);
  const heldRandomMixIdRef = useRef<number | null>(null);
  const activeTrackIdRef = useRef<number | null>(null);
  const tracksFetchSeqRef = useRef(0);
  const tracksAbortRef = useRef<AbortController | null>(null);

  // Toasts
  const [toasts, setToasts] = useState<ToastMessage[]>([]);
  const notify = useCallback(
    (text: string, tone: 'info' | 'success' | 'error' = 'info') => {
      const id = Date.now() + Math.floor(Math.random() * 1000);
      setToasts((prev) => [...prev.slice(-2), { id, text, tone }]);
      window.setTimeout(() => {
        setToasts((prev) => prev.filter((t) => t.id !== id));
      }, 4200);
    },
    []
  );

  // Reset sorting when switching smart playlist views so Clementine order applies naturally
  const handleSelectNav = (dest: NavDestination) => {
    setNav(dest);
    setLibraryLimit(LIBRARY_PAGE_SIZE);
    setSortColumn('default');
    setSortDirection('asc');
  };

  const fetchTracks = useCallback(async (silent = false) => {
    const seq = ++tracksFetchSeqRef.current;
    tracksAbortRef.current?.abort();
    const controller = new AbortController();
    tracksAbortRef.current = controller;

    const params = new URLSearchParams();
    if (nav.type === 'smart') {
      params.set('view', nav.key);
    } else if (nav.type === 'playlist') {
      params.set('playlistId', String(nav.id));
    } else {
      params.set('view', 'library');
      params.set('limit', String(libraryLimit));
    }
    if (heldNeverPlayedIdRef.current !== null) {
      params.set('preserveNeverPlayedId', String(heldNeverPlayedIdRef.current));
    }
    if (heldRandomMixIdRef.current !== null) {
      params.set('preserveRandomMixId', String(heldRandomMixIdRef.current));
    }
    if (searchQuery.trim()) params.set('q', searchQuery.trim());
    if (sortColumn !== 'default') {
      params.set('sort', sortColumn);
      params.set('dir', sortDirection);
    }

    if (!silent) {
      setTracksLoading(true);
    }
    try {
      const res = await fetch(`/api/tracks?${params.toString()}`, {
        signal: controller.signal,
      });
      const json = (await res.json()) as {
        tracks: TrackRecord[];
        totalCount?: number;
        totalDurationSec?: number;
        formats?: AudioFormat[];
        counts: SmartPlaylistCounts;
      };
      if (seq !== tracksFetchSeqRef.current) return;
      setTracks(json.tracks);
      setCounts(json.counts);
      if (nav.type === 'library') {
        setLibraryTotals({
          totalCount: json.totalCount ?? json.tracks.length,
          totalDurationSec:
            json.totalDurationSec ??
            json.tracks.reduce((sum, t) => sum + (t.duration_sec || 0), 0),
          formats:
            json.formats ?? Array.from(new Set(json.tracks.map((t) => t.format))),
        });
      }
    } catch (err) {
      if (err instanceof DOMException && err.name === 'AbortError') {
        return;
      }
      throw err;
    } finally {
      if (!silent && seq === tracksFetchSeqRef.current) {
        setTracksLoading(false);
      }
    }
  }, [libraryLimit, nav, searchQuery, sortColumn, sortDirection]);

  const fetchPlaylists = useCallback(async () => {
    const res = await fetch('/api/playlists');
    const json = (await res.json()) as { playlists: PlaylistRecord[] };
    setPlaylists(json.playlists);
  }, []);

  const fetchScrobbling = useCallback(async () => {
    const [provRes, qRes] = await Promise.all([
      fetch('/api/scrobble/providers'),
      fetch('/api/scrobble/queue?limit=50'),
    ]);
    const provJson = (await provRes.json()) as { providers: ScrobbleProviderView[] };
    const qJson = (await qRes.json()) as { queue: ScrobbleQueueRecord[] };
    setProviders(provJson.providers);
    setScrobbleQueue(qJson.queue);
  }, []);

  const fetchStats = useCallback(async (period: StatsPeriod = statsPeriod) => {
    setStatsLoading(true);
    try {
      const res = await fetch(`/api/stats?period=${encodeURIComponent(period)}`);
      const json = (await res.json()) as LibraryStatsSummary;
      setStats(json);
    } finally {
      setStatsLoading(false);
    }
  }, [statsPeriod]);

  const reportSyncSummary = useCallback(
    (summary: SyncResult, isStartup = false) => {
      if (
        isStartup &&
        summary.added === 0 &&
        summary.updated === 0 &&
        summary.restored === 0 &&
        summary.markedMissing === 0
      ) {
        return;
      }
      const parts: string[] = [];
      if (summary.added > 0) parts.push(`${summary.added} added`);
      if (summary.updated > 0) parts.push(`${summary.updated} updated`);
      if (summary.restored > 0) parts.push(`${summary.restored} restored`);
      if (summary.markedMissing > 0) parts.push(`${summary.markedMissing} removed`);
      if (parts.length === 0) {
        notify(`Folder checked: all ${summary.totalActive} tracks up to date.`, 'info');
      } else {
        notify(`Library synced: ${parts.join(', ')}.`, 'success');
      }
    },
    [notify]
  );

  const runHandleScan = useCallback(
    async (handle: FileSystemDirectoryHandle, isStartup = false) => {
      setScanning(true);
      setScanProgress({ phase: 'walking', total: 0, processed: 0, addedSoFar: 0 });
      try {
        const { directoryName, summary } = await indexDirectoryHandle(
          handle,
          setScanProgress,
          async () => {
            setNeedsFolderRelink(false);
            setSettings((prev) => ({
              ...prev,
              indexed_directory_name: handle.name,
            }));
            await fetchTracks(true);
          }
        );
        setNeedsFolderRelink(false);
        setSettings((prev) => ({
          ...prev,
          indexed_directory_name: directoryName,
          last_indexed_at: new Date().toISOString(),
        }));
        await Promise.all([fetchTracks(true), fetchPlaylists()]);
        reportSyncSummary(summary, isStartup);
      } catch (err) {
        notify(
          err instanceof Error ? err.message : 'Failed to index directory.',
          'error'
        );
      } finally {
        setScanning(false);
        setScanProgress(null);
      }
    },
    [fetchPlaylists, fetchTracks, notify, reportSyncSummary]
  );

  // Initial startup load + automatic startup directory change detection
  useEffect(() => {
    let cancelled = false;
    async function boot() {
      const [settingsRes] = await Promise.all([
        fetch('/api/settings'),
        fetchPlaylists(),
        fetchScrobbling(),
      ]);
      const loadedSettings = (await settingsRes.json()) as AppSettings;
      if (cancelled) return;
      setSettings(loadedSettings);
      setThemeMode(loadedSettings.theme_mode);

      // Check saved FileSystemDirectoryHandle in IndexedDB
      const handle = await loadSavedDirectoryHandle();
      if (cancelled) return;
      if (handle) {
        savedHandleRef.current = handle;
        setHasSavedHandle(true);
        const perm = await queryDirectoryPermission(handle, false);
        if (perm === 'granted' && loadedSettings.scan_on_startup) {
          await runHandleScan(handle, true);
        } else if (loadedSettings.indexed_directory_name && getLiveFileCount() === 0) {
          setNeedsFolderRelink(true);
        }
      } else if (loadedSettings.indexed_directory_name && getLiveFileCount() === 0) {
        setNeedsFolderRelink(true);
      }
    }
    boot().catch(() => {});
    return () => {
      cancelled = true;
    };
  }, [fetchPlaylists, fetchScrobbling, runHandleScan, setThemeMode]);

  useEffect(() => {
    if (nav.type === 'library' || nav.type === 'smart' || nav.type === 'playlist') {
      fetchTracks().catch(() => {});
    } else if (nav.type === 'stats') {
      fetchStats(statsPeriod).catch(() => {});
    } else if (nav.type === 'settings') {
      fetchScrobbling().catch(() => {});
    }
  }, [nav, statsPeriod, fetchTracks, fetchStats, fetchScrobbling]);

  // Set webkitdirectory attribute imperatively for full TS compatibility
  useEffect(() => {
    if (folderInputRef.current) {
      folderInputRef.current.setAttribute('webkitdirectory', '');
      folderInputRef.current.setAttribute('directory', '');
    }
  }, []);

  const handleSelectFolder = async () => {
    if (supportsDirectoryPicker()) {
      try {
        const picker = (
          window as unknown as {
            showDirectoryPicker: (opts?: { mode?: 'read' }) => Promise<FileSystemDirectoryHandle>;
          }
        ).showDirectoryPicker;
        const handle = await picker({ mode: 'read' });
        savedHandleRef.current = handle;
        setHasSavedHandle(true);
        await saveDirectoryHandle(handle);
        await runHandleScan(handle, false);
        return;
      } catch (err) {
        if (err instanceof DOMException && err.name === 'AbortError') {
          return;
        }
        // Cross-origin iframe SecurityError or unsupported -> fall back to webkitdirectory input
      }
    }
    folderInputRef.current?.click();
  };

  const handleFallbackFolderFiles = async (e: React.ChangeEvent<HTMLInputElement>) => {
    const files = e.target.files;
    if (!files || files.length === 0) return;
    setScanning(true);
    setScanProgress({ phase: 'walking', total: files.length, processed: 0, addedSoFar: 0 });
    try {
      const { directoryName, summary } = await indexFileList(
        files,
        setScanProgress,
        async () => {
          setNeedsFolderRelink(false);
          await fetchTracks(true);
        }
      );
      setNeedsFolderRelink(false);
      setSettings((prev) => ({
        ...prev,
        indexed_directory_name: directoryName,
        last_indexed_at: new Date().toISOString(),
      }));
      await Promise.all([fetchTracks(true), fetchPlaylists()]);
      reportSyncSummary(summary, false);
    } catch (err) {
      notify(
        err instanceof Error ? err.message : 'Failed to index selected folder.',
        'error'
      );
    } finally {
      setScanning(false);
      setScanProgress(null);
      e.target.value = '';
    }
  };

  const handleResumeSavedFolder = async () => {
    const handle = savedHandleRef.current;
    if (!handle) {
      await handleSelectFolder();
      return;
    }
    const perm = await queryDirectoryPermission(handle, true);
    if (perm === 'granted') {
      await runHandleScan(handle, false);
    } else {
      notify('Folder read permission was not granted.', 'error');
    }
  };

  const handleScanForChanges = async () => {
    if (savedHandleRef.current) {
      const perm = await queryDirectoryPermission(savedHandleRef.current, true);
      if (perm === 'granted') {
        await runHandleScan(savedHandleRef.current, false);
        return;
      }
    }
    await handleSelectFolder();
  };

  const handleChangeTheme = async (mode: ThemeMode) => {
    setThemeMode(mode);
    setSettings((prev) => ({ ...prev, theme_mode: mode }));
    await fetch('/api/settings', {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ theme_mode: mode }),
    }).catch(() => {});
  };

  const handleUpdateSettings = async (patch: Partial<AppSettings>) => {
    const res = await fetch('/api/settings', {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(patch),
    });
    if (res.ok) {
      const updated = (await res.json()) as AppSettings;
      setSettings(updated);
    }
  };

  const handleClearLibrary = async () => {
    if (audioRef.current) {
      audioRef.current.pause();
      audioRef.current.src = '';
    }
    if (activeObjectUrlRef.current) {
      URL.revokeObjectURL(activeObjectUrlRef.current);
      activeObjectUrlRef.current = null;
    }
    clearLiveAudioFiles();
    await clearSavedDirectoryHandle();
    savedHandleRef.current = null;
    setHasSavedHandle(false);
    setNeedsFolderRelink(false);
    setCurrentTrack(null);
    setIsPlaying(false);
    playQueueRef.current = [];
    setPlayQueue([]);
    dynamicSmartQueueRef.current = null;
    heldNeverPlayedIdRef.current = null;
    heldRandomMixIdRef.current = null;
    activeTrackIdRef.current = null;
    setLibraryLimit(LIBRARY_PAGE_SIZE);
    setLibraryTotals({ totalCount: 0, totalDurationSec: 0, formats: [] });
    const res = await fetch('/api/library', { method: 'DELETE' });
    if (res.ok) {
      const json = (await res.json()) as {
        counts: SmartPlaylistCounts;
        settings: AppSettings;
      };
      setCounts(json.counts);
      setSettings(json.settings);
      await Promise.all([fetchTracks(), fetchPlaylists()]);
      notify('Local library database cleared.', 'info');
    }
  };

  const handleImportClementine = async (file: File) => {
    const res = await fetch('/api/library/import-clementine', {
      method: 'POST',
      headers: { 'Content-Type': 'application/octet-stream' },
      body: file,
    });
    const json = (await res.json()) as {
      result?: ClementineImportResult;
      counts?: SmartPlaylistCounts;
      error?: string;
    };
    if (!res.ok || !json.result) {
      throw new Error(json.error || 'Failed to import Clementine database.');
    }
    if (json.counts) {
      setCounts(json.counts);
    }
    await Promise.all([fetchTracks(), fetchPlaylists()]);
    const { matchedTracks, updatedTracks } = json.result;
    if (matchedTracks === 0) {
      notify(
        'No matching tracks found. Make sure your music folder is indexed first.',
        'info'
      );
    } else {
      notify(
        `Clementine import complete: updated ${updatedTracks} of ${matchedTracks} matched tracks (max play counts kept).`,
        'success'
      );
    }
    return json.result;
  };

  const finalizeHeldNeverPlayedTrack = useCallback(
    async (appendToDynamicQueue: boolean) => {
      const heldId = heldNeverPlayedIdRef.current;
      if (heldId === null) return;
      heldNeverPlayedIdRef.current = null;

      try {
        const res = await fetch('/api/smart/never-played/sync', { method: 'POST' });
        if (res.ok) {
          const json = (await res.json()) as { counts: SmartPlaylistCounts };
          setCounts(json.counts);
        }

        if (appendToDynamicQueue) {
          const dynRes = await fetch('/api/tracks?view=never_played');
          if (dynRes.ok) {
            const dynJson = (await dynRes.json()) as {
              tracks?: TrackRecord[];
              counts?: SmartPlaylistCounts;
            };
            if (dynJson.counts) {
              setCounts(dynJson.counts);
            }
            if (dynJson.tracks) {
              const existingIds = new Set(playQueueRef.current.map((t) => t.id));
              const additions = dynJson.tracks.filter((t) => !existingIds.has(t.id));
              if (additions.length > 0) {
                const updated = [...playQueueRef.current, ...additions];
                playQueueRef.current = updated;
                setPlayQueue(updated);
              }
            }
          }
        }

        if (nav.type === 'smart' && nav.key === 'never_played') {
          await fetchTracks(true);
        }
      } catch {
        // Ignore sync error during track transition
      }
    },
    [fetchTracks, nav]
  );

  const finalizeHeldRandomMixTrack = useCallback(
    async (appendToDynamicQueue: boolean) => {
      const heldId = heldRandomMixIdRef.current;
      if (heldId === null) return;
      heldRandomMixIdRef.current = null;

      try {
        const res = await fetch('/api/smart/random-mix/sync', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ excludeTrackId: heldId }),
        });
        if (res.ok) {
          const json = (await res.json()) as { counts: SmartPlaylistCounts };
          setCounts(json.counts);
        }

        if (appendToDynamicQueue) {
          const dynRes = await fetch('/api/tracks?view=random_mix');
          if (dynRes.ok) {
            const dynJson = (await dynRes.json()) as {
              tracks?: TrackRecord[];
              counts?: SmartPlaylistCounts;
            };
            if (dynJson.counts) {
              setCounts(dynJson.counts);
            }
            if (dynJson.tracks) {
              const existingIds = new Set(playQueueRef.current.map((t) => t.id));
              const additions = dynJson.tracks.filter((t) => !existingIds.has(t.id));
              if (additions.length > 0) {
                const updated = [...playQueueRef.current, ...additions];
                playQueueRef.current = updated;
                setPlayQueue(updated);
              }
            }
          }
        }

        if (nav.type === 'smart' && nav.key === 'random_mix') {
          await fetchTracks(true);
        }
      } catch {
        // Ignore sync error during track transition
      }
    },
    [fetchTracks, nav]
  );

  // Playback helpers
  const startTrackPlayback = useCallback(
    async (track: TrackRecord, queueList?: TrackRecord[]) => {
      activeTrackIdRef.current = track.id;
      if (queueList) {
        playQueueRef.current = queueList;
        setPlayQueue(queueList);
      }

      if (
        heldNeverPlayedIdRef.current !== null &&
        heldNeverPlayedIdRef.current !== track.id
      ) {
        void finalizeHeldNeverPlayedTrack(
          dynamicSmartQueueRef.current === 'never_played'
        );
      }
      if (
        heldRandomMixIdRef.current !== null &&
        heldRandomMixIdRef.current !== track.id
      ) {
        void finalizeHeldRandomMixTrack(
          dynamicSmartQueueRef.current === 'random_mix'
        );
      }

      const file = getLiveAudioFile(track.relative_path);
      if (!file) {
        setNeedsFolderRelink(true);
        notify(
          'Reconnect your music folder to stream local audio files in this session.',
          'info'
        );
        return;
      }

      if (activeObjectUrlRef.current) {
        URL.revokeObjectURL(activeObjectUrlRef.current);
        activeObjectUrlRef.current = null;
      }

      const url = URL.createObjectURL(file);
      activeObjectUrlRef.current = url;

      const audio = audioRef.current;
      if (!audio) return;

      listenedSecRef.current = 0;
      lastAudioTimeRef.current = 0;
      scrobbledRef.current = false;
      recordingPlayRef.current = false;
      setListenedSeconds(0);
      setScrobbledThisPlay(false);
      setCurrentTime(0);
      setDuration(track.duration_sec || 0);
      setCurrentTrack(track);

      audio.src = url;
      audio.volume = isMuted ? 0 : volume;

      try {
        await audio.play();
        setIsPlaying(true);
        fetch('/api/scrobble/now-playing', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ trackId: track.id }),
        }).catch(() => {});
      } catch {
        setIsPlaying(false);
        notify(`Could not decode ${track.file_name} in this browser.`, 'error');
      }
    },
    [finalizeHeldNeverPlayedTrack, finalizeHeldRandomMixTrack, isMuted, notify, volume]
  );

  const handlePlayAll = (doShuffle: boolean) => {
    if (tracks.length === 0) return;
    dynamicSmartQueueRef.current =
      nav.type === 'smart' &&
      (nav.key === 'never_played' || nav.key === 'random_mix' || nav.key === 'forgotten')
        ? nav.key
        : null;
    setShuffle(doShuffle);
    const list = doShuffle
      ? [...tracks].sort(() => Math.random() - 0.5)
      : [...tracks];
    startTrackPlayback(list[0], list);
  };

  const handleNext = useCallback(async () => {
    if (!currentTrack || playQueueRef.current.length === 0) return;
    if (repeatMode === 'one') {
      await startTrackPlayback(currentTrack);
      return;
    }

    await Promise.all([
      finalizeHeldNeverPlayedTrack(dynamicSmartQueueRef.current === 'never_played'),
      finalizeHeldRandomMixTrack(dynamicSmartQueueRef.current === 'random_mix'),
    ]);

    const activeQueue = playQueueRef.current;
    const idx = activeQueue.findIndex((t) => t.id === currentTrack.id);
    if (shuffle && activeQueue.length > 1) {
      let rand = Math.floor(Math.random() * activeQueue.length);
      if (rand === idx) rand = (idx + 1) % activeQueue.length;
      await startTrackPlayback(activeQueue[rand]);
      return;
    }
    const nextIdx = idx + 1;
    if (nextIdx < activeQueue.length) {
      await startTrackPlayback(activeQueue[nextIdx]);
    } else if (repeatMode === 'all') {
      await startTrackPlayback(activeQueue[0]);
    } else {
      setIsPlaying(false);
    }
  }, [
    currentTrack,
    finalizeHeldNeverPlayedTrack,
    finalizeHeldRandomMixTrack,
    repeatMode,
    shuffle,
    startTrackPlayback,
  ]);

  const handlePrev = () => {
    const activeQueue = playQueueRef.current;
    if (!currentTrack || activeQueue.length === 0) return;
    if (audioRef.current && audioRef.current.currentTime > 3) {
      audioRef.current.currentTime = 0;
      setCurrentTime(0);
      return;
    }
    const idx = activeQueue.findIndex((t) => t.id === currentTrack.id);
    const prevIdx = idx > 0 ? idx - 1 : activeQueue.length - 1;
    startTrackPlayback(activeQueue[prevIdx]);
  };

  const triggerRecordPlay = useCallback(
    async (track: TrackRecord, listened: number) => {
      if (scrobbledRef.current || recordingPlayRef.current) return;
      recordingPlayRef.current = true;
      scrobbledRef.current = true;
      setScrobbledThisPlay(true);

      const wasUnplayed = track.play_count === 0;
      if (wasUnplayed) {
        heldNeverPlayedIdRef.current = track.id;
      }

      try {
        const res = await fetch(`/api/tracks/${track.id}/record-play`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            durationListenedSec: Math.round(listened),
            scrobble: true,
            deferNeverPlayedRemoval: wasUnplayed,
            deferRandomMixRemoval: true,
          }),
        });
        if (res.ok) {
          const json = (await res.json()) as {
            track: TrackRecord;
            wasInRandomMix?: boolean;
            counts: SmartPlaylistCounts;
            scrobbleResults: Array<{ provider: string; ok: boolean; error?: string }>;
          };
          if (json.wasInRandomMix) {
            heldRandomMixIdRef.current = json.track.id;
            if (activeTrackIdRef.current !== json.track.id) {
              void finalizeHeldRandomMixTrack(
                dynamicSmartQueueRef.current === 'random_mix'
              );
            }
          }
          setCounts(json.counts);
          setCurrentTrack((prev) =>
            prev && prev.id === json.track.id ? json.track : prev
          );
          setTracks((prev) =>
            prev.map((t) => (t.id === json.track.id ? json.track : t))
          );

          const sentProviders = json.scrobbleResults.filter((r) => r.ok);
          const failedProviders = json.scrobbleResults.filter((r) => !r.ok);
          if (sentProviders.length > 0) {
            notify(
              `Scrobbled "${json.track.title}" (${sentProviders.map((s) => s.provider).join(', ')}).`,
              'success'
            );
          } else if (failedProviders.length > 0) {
            notify(
              `Play recorded locally; ${failedProviders.length} scrobble(s) queued for retry.`,
              'info'
            );
          }

          if (nav.type === 'smart') {
            fetchTracks(true).catch(() => {});
          }
          if (dynamicSmartQueueRef.current === 'forgotten') {
            fetch('/api/tracks?view=forgotten')
              .then((r) => (r.ok ? r.json() : null))
              .then((dynJson: { tracks?: TrackRecord[]; counts?: SmartPlaylistCounts } | null) => {
                if (!dynJson?.tracks) return;
                if (dynJson.counts) {
                  setCounts(dynJson.counts);
                }
                const existingIds = new Set(playQueueRef.current.map((t) => t.id));
                const additions = dynJson.tracks.filter((t) => !existingIds.has(t.id));
                if (additions.length > 0) {
                  const updated = [...playQueueRef.current, ...additions];
                  playQueueRef.current = updated;
                  setPlayQueue(updated);
                }
              })
              .catch(() => {});
          }
          if (nav.type === 'settings') {
            fetchScrobbling().catch(() => {});
          }
          if (nav.type === 'stats') {
            fetchStats(statsPeriod).catch(() => {});
          }
        }
      } finally {
        recordingPlayRef.current = false;
      }
    },
    [
      fetchScrobbling,
      fetchStats,
      fetchTracks,
      finalizeHeldRandomMixTrack,
      nav.type,
      notify,
      statsPeriod,
    ]
  );

  // Audio element events
  useEffect(() => {
    const audio = audioRef.current;
    if (!audio) return;

    const onLoadedMetadata = () => {
      if (Number.isFinite(audio.duration) && audio.duration > 0) {
        setDuration(audio.duration);
      }
    };

    const onTimeUpdate = () => {
      const nowTime = audio.currentTime;
      setCurrentTime(nowTime);
      const delta = nowTime - lastAudioTimeRef.current;
      if (delta > 0 && delta < 2.0) {
        listenedSecRef.current += delta;
        setListenedSeconds(listenedSecRef.current);
      }
      lastAudioTimeRef.current = nowTime;

      if (currentTrack && !scrobbledRef.current) {
        const effDuration =
          (Number.isFinite(audio.duration) && audio.duration > 0
            ? audio.duration
            : currentTrack.duration_sec) || 30;
        const threshold = Math.min(
          240,
          Math.max(effDuration < 20 ? effDuration * 0.5 : 15, effDuration * 0.5)
        );
        if (listenedSecRef.current >= threshold) {
          void triggerRecordPlay(currentTrack, listenedSecRef.current);
        }
      }
    };

    const onEnded = async () => {
      if (currentTrack && !scrobbledRef.current && listenedSecRef.current >= 5) {
        await triggerRecordPlay(currentTrack, listenedSecRef.current);
      }
      await handleNext();
    };

    const onPlay = () => setIsPlaying(true);
    const onPause = () => setIsPlaying(false);

    audio.addEventListener('loadedmetadata', onLoadedMetadata);
    audio.addEventListener('timeupdate', onTimeUpdate);
    audio.addEventListener('ended', onEnded);
    audio.addEventListener('play', onPlay);
    audio.addEventListener('pause', onPause);

    return () => {
      audio.removeEventListener('loadedmetadata', onLoadedMetadata);
      audio.removeEventListener('timeupdate', onTimeUpdate);
      audio.removeEventListener('ended', onEnded);
      audio.removeEventListener('play', onPlay);
      audio.removeEventListener('pause', onPause);
    };
  }, [currentTrack, handleNext, triggerRecordPlay]);

  const handleTogglePlay = async () => {
    const audio = audioRef.current;
    if (!audio) return;
    if (!currentTrack) {
      if (playQueueRef.current.length > 0) {
        await startTrackPlayback(playQueueRef.current[0]);
      }
      return;
    }
    if (audio.paused) {
      await audio.play().catch(() => {});
    } else {
      audio.pause();
    }
  };

  const handleSeek = (seconds: number) => {
    const audio = audioRef.current;
    if (!audio) return;
    lastAudioTimeRef.current = seconds;
    audio.currentTime = seconds;
    setCurrentTime(seconds);
  };

  const handleVolumeChange = (v: number) => {
    setVolume(v);
    setIsMuted(v === 0);
    if (audioRef.current) {
      audioRef.current.volume = v;
    }
  };

  const handleToggleMute = () => {
    const nextMuted = !isMuted;
    setIsMuted(nextMuted);
    if (audioRef.current) {
      audioRef.current.volume = nextMuted ? 0 : volume;
    }
  };

  const handleToggleLike = async (trackId: number) => {
    const res = await fetch(`/api/tracks/${trackId}/like`, { method: 'POST' });
    if (res.ok) {
      const json = (await res.json()) as {
        track: TrackRecord;
        counts: SmartPlaylistCounts;
      };
      setCounts(json.counts);
      setTracks((prev) =>
        prev.map((t) => (t.id === json.track.id ? json.track : t))
      );
      setCurrentTrack((prev) =>
        prev && prev.id === json.track.id ? json.track : prev
      );
      if (nav.type === 'smart' && nav.key === 'loved') {
        fetchTracks().catch(() => {});
      }
    }
  };

  const handleCreatePlaylist = async (name: string) => {
    const palette = ['#6366f1', '#10b981', '#f59e0b', '#ec4899', '#06b6d4'];
    const color_dot = palette[playlists.length % palette.length];
    const res = await fetch('/api/playlists', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ name, color_dot }),
    });
    if (res.ok) {
      const json = (await res.json()) as { playlist: PlaylistRecord };
      await fetchPlaylists();
      handleSelectNav({ type: 'playlist', id: json.playlist.id });
    }
  };

  const handleDeletePlaylist = async (id: number) => {
    await fetch(`/api/playlists/${id}`, { method: 'DELETE' });
    await fetchPlaylists();
    if (nav.type === 'playlist' && nav.id === id) {
      handleSelectNav({ type: 'library' });
    }
  };

  const handleAddTrackToPlaylist = async (playlistId: number, trackId: number) => {
    const res = await fetch(`/api/playlists/${playlistId}/tracks`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ trackId }),
    });
    if (res.ok) {
      await fetchPlaylists();
      notify('Added track to playlist.', 'success');
    }
  };

  const handleAddToQueue = (track: TrackRecord) => {
    const current = playQueueRef.current;
    let nextQueue: TrackRecord[];
    if (currentTrack) {
      const currentIdx = current.findIndex((t) => t.id === currentTrack.id);
      if (currentIdx >= 0) {
        nextQueue = [
          ...current.slice(0, currentIdx + 1),
          track,
          ...current.slice(currentIdx + 1),
        ];
      } else {
        nextQueue = [currentTrack, track, ...current];
      }
    } else {
      nextQueue = [track, ...current];
    }
    playQueueRef.current = nextQueue;
    setPlayQueue(nextQueue);
    notify(`Added "${track.title}" to top of queue.`, 'success');
  };

  const handleReorderQueue = (fromIdx: number, toIdx: number) => {
    if (fromIdx === toIdx) return;
    const current = [...playQueueRef.current];
    if (
      fromIdx < 0 ||
      toIdx < 0 ||
      fromIdx >= current.length ||
      toIdx >= current.length
    ) {
      return;
    }
    const [moved] = current.splice(fromIdx, 1);
    current.splice(toIdx, 0, moved);
    playQueueRef.current = current;
    setPlayQueue(current);
  };

  const handleReorderPlaylists = async (playlistIds: number[]) => {
    const byId = new Map(playlists.map((p) => [p.id, p]));
    const reordered = playlistIds
      .map((id) => byId.get(id))
      .filter((p): p is PlaylistRecord => Boolean(p));
    const remaining = playlists.filter((p) => !playlistIds.includes(p.id));
    setPlaylists([...reordered, ...remaining]);

    const res = await fetch('/api/playlists/reorder', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ playlistIds }),
    });
    if (res.ok) {
      const json = (await res.json()) as { playlists?: PlaylistRecord[] };
      if (json.playlists) {
        setPlaylists(json.playlists);
      }
    } else {
      await fetchPlaylists();
    }
  };

  const handleReorderPlaylistTracks = async (playlistId: number, trackIds: number[]) => {
    const byId = new Map(tracks.map((t) => [t.id, t]));
    const reordered = trackIds
      .map((id) => byId.get(id))
      .filter((t): t is TrackRecord => Boolean(t));
    const remaining = tracks.filter((t) => !trackIds.includes(t.id));
    setTracks([...reordered, ...remaining]);

    const res = await fetch(`/api/playlists/${playlistId}/tracks/reorder`, {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ trackIds }),
    });
    if (res.ok) {
      if (sortColumn !== 'default') {
        setSortColumn('default');
        setSortDirection('asc');
      }
    } else {
      await fetchTracks(true);
    }
  };

  const handleRemoveTrackFromPlaylist = async (playlistId: number, trackId: number) => {
    const res = await fetch(`/api/playlists/${playlistId}/tracks/${trackId}`, {
      method: 'DELETE',
    });
    if (res.ok) {
      await Promise.all([fetchPlaylists(), fetchTracks()]);
    }
  };

  const handleRemoveTrackFromSmartPlaylist = async (
    smartKey: SmartPlaylistKey,
    trackId: number
  ) => {
    if (smartKey === 'never_played' && heldNeverPlayedIdRef.current === trackId) {
      heldNeverPlayedIdRef.current = null;
    }
    if (smartKey === 'random_mix' && heldRandomMixIdRef.current === trackId) {
      heldRandomMixIdRef.current = null;
    }
    const res = await fetch(`/api/smart/${encodeURIComponent(smartKey)}/tracks/${trackId}`, {
      method: 'DELETE',
    });
    if (res.ok) {
      const json = (await res.json()) as { counts: SmartPlaylistCounts };
      setCounts(json.counts);
      await fetchTracks(true);
      notify('Removed track from smart playlist.', 'info');
    }
  };

  const handleSortChange = (col: SortColumn) => {
    setLibraryLimit(LIBRARY_PAGE_SIZE);
    if (sortColumn === col) {
      setSortDirection((d) => (d === 'asc' ? 'desc' : 'asc'));
    } else {
      setSortColumn(col);
      setSortDirection(col === 'play_count' || col === 'last_played_at' ? 'desc' : 'asc');
    }
  };

  const scrobbleProgressPct = useMemo(() => {
    if (!currentTrack) return 0;
    const effDuration = (duration > 0 ? duration : currentTrack.duration_sec) || 30;
    const threshold = Math.min(
      240,
      Math.max(effDuration < 20 ? effDuration * 0.5 : 15, effDuration * 0.5)
    );
    return threshold > 0 ? (listenedSeconds / threshold) * 100 : 0;
  }, [currentTrack, duration, listenedSeconds]);

  const activePlaylist =
    nav.type === 'playlist' ? playlists.find((p) => p.id === nav.id) ?? null : null;

  return (
    <div className="h-screen w-screen overflow-hidden flex flex-col bg-white text-slate-900 dark:bg-[#111322] dark:text-slate-100 select-none">
      {/* Hidden audio element & directory fallback input */}
      <audio ref={audioRef} preload="metadata" />
      <input
        ref={folderInputRef}
        type="file"
        multiple
        onChange={handleFallbackFolderFiles}
        className="hidden"
        aria-hidden="true"
      />

      {/* Mobile Header Bar */}
      <div className="lg:hidden flex items-center justify-between px-4 py-3 border-b border-slate-200 dark:border-white/[0.08] bg-slate-50 dark:bg-[#0D0E15] shrink-0">
        <button
          type="button"
          onClick={() => setMobileMenuOpen(true)}
          className="p-1.5 rounded-lg text-slate-700 dark:text-slate-200 hover:bg-slate-200 dark:hover:bg-white/10"
          aria-label="Open menu"
        >
          <Menu size={20} />
        </button>
        <div className="flex items-center gap-2">
          <div className="w-6 h-6 rounded-lg bg-gradient-to-br from-indigo-500 to-violet-600 flex items-center justify-center text-white shadow-xs">
            <KratediggerIcon className="w-3.5 h-3.5" />
          </div>
          <span className="font-display text-sm font-bold tracking-tight">Kratedigger</span>
        </div>
        <div className="w-8" />
      </div>

      {/* Main Workspace */}
      <div className="flex-1 min-h-0 flex overflow-hidden">
        <Sidebar
          active={nav}
          onSelect={handleSelectNav}
          counts={counts}
          playlists={playlists}
          onCreatePlaylist={handleCreatePlaylist}
          onDeletePlaylist={handleDeletePlaylist}
          onReorderPlaylists={handleReorderPlaylists}
          mobileOpen={mobileMenuOpen}
          onCloseMobile={() => setMobileMenuOpen(false)}
        />

        <main className="flex-1 min-w-0 flex flex-col overflow-hidden bg-white dark:bg-[#111322]">
          {(nav.type === 'library' || nav.type === 'smart' || nav.type === 'playlist') && (
            <TrackLibraryView
              viewKind={nav.type}
              smartKey={nav.type === 'smart' ? nav.key : undefined}
              playlist={activePlaylist}
              tracks={tracks}
              totalCount={nav.type === 'library' ? libraryTotals.totalCount : undefined}
              totalDurationSec={nav.type === 'library' ? libraryTotals.totalDurationSec : undefined}
              libraryFormats={nav.type === 'library' ? libraryTotals.formats : undefined}
              loading={tracksLoading}
              indexedDirectoryName={settings.indexed_directory_name}
              lastIndexedAt={settings.last_indexed_at}
              needsFolderRelink={needsFolderRelink}
              hasSavedHandle={hasSavedHandle}
              scanning={scanning}
              scanProgress={scanProgress}
              currentTrack={currentTrack}
              isPlaying={isPlaying}
              searchQuery={searchQuery}
              sortColumn={sortColumn}
              sortDirection={sortDirection}
              playlists={playlists}
              onSearchChange={(q) => {
                setLibraryLimit(LIBRARY_PAGE_SIZE);
                setSearchQuery(q);
              }}
              onSortChange={handleSortChange}
              onPlayTrack={(t, list) => {
                dynamicSmartQueueRef.current =
                  nav.type === 'smart' &&
                  (nav.key === 'never_played' ||
                    nav.key === 'random_mix' ||
                    nav.key === 'forgotten')
                    ? nav.key
                    : null;
                startTrackPlayback(t, list);
              }}
              onPlayAll={handlePlayAll}
              onToggleLike={handleToggleLike}
              onSelectFolder={handleSelectFolder}
              onResumeSavedFolder={handleResumeSavedFolder}
              onAddToQueue={handleAddToQueue}
              onAddTrackToPlaylist={handleAddTrackToPlaylist}
              onRemoveTrackFromPlaylist={handleRemoveTrackFromPlaylist}
              onRemoveTrackFromSmartPlaylist={handleRemoveTrackFromSmartPlaylist}
              onReorderPlaylistTracks={handleReorderPlaylistTracks}
              onLoadMore={() => setLibraryLimit((prev) => prev + LIBRARY_PAGE_SIZE)}
            />
          )}

          {nav.type === 'stats' && (
            <StatisticsView
              stats={stats}
              loading={statsLoading}
              period={statsPeriod}
              onPeriodChange={setStatsPeriod}
              onPlayTrack={(t, list) => {
                dynamicSmartQueueRef.current = null;
                startTrackPlayback(t, list);
              }}
            />
          )}

          {nav.type === 'settings' && (
            <SettingsView
              settings={settings}
              themeMode={themeMode}
              resolvedTheme={resolvedTheme}
              scanning={scanning}
              providers={providers}
              scrobbleQueue={scrobbleQueue}
              onChangeTheme={handleChangeTheme}
              onUpdateSettings={handleUpdateSettings}
              onSelectFolder={handleSelectFolder}
              onScanForChanges={handleScanForChanges}
              onImportClementine={handleImportClementine}
              onClearLibrary={handleClearLibrary}
              onRefreshScrobbling={fetchScrobbling}
              onNotify={notify}
            />
          )}
        </main>

        <QueueDrawer
          open={queueOpen}
          onClose={() => setQueueOpen(false)}
          queue={playQueue}
          currentTrack={currentTrack}
          onSelectTrack={(t) => startTrackPlayback(t)}
          onReorderQueue={handleReorderQueue}
        />
      </div>

      {/* Persistent Bottom Transport Bar */}
      <TransportBar
        currentTrack={currentTrack}
        canPlay={Boolean(currentTrack || playQueue.length > 0)}
        isPlaying={isPlaying}
        currentTime={currentTime}
        duration={duration}
        volume={volume}
        isMuted={isMuted}
        shuffle={shuffle}
        repeatMode={repeatMode}
        scrobbledThisPlay={scrobbledThisPlay}
        scrobbleProgressPct={scrobbleProgressPct}
        queueOpen={queueOpen}
        onTogglePlay={handleTogglePlay}
        onPrev={handlePrev}
        onNext={handleNext}
        onSeek={handleSeek}
        onVolumeChange={handleVolumeChange}
        onToggleMute={handleToggleMute}
        onToggleShuffle={() => setShuffle((s) => !s)}
        onCycleRepeat={() =>
          setRepeatMode((m) => (m === 'off' ? 'all' : m === 'all' ? 'one' : 'off'))
        }
        onToggleLike={handleToggleLike}
        onToggleQueue={() => setQueueOpen((q) => !q)}
      />

      {/* Non-intrusive Toast Stack */}
      {toasts.length > 0 && (
        <div className="fixed bottom-24 right-5 z-50 space-y-2 max-w-sm pointer-events-none">
          {toasts.map((t) => (
            <div
              key={t.id}
              className={`px-4 py-2.5 rounded-xl text-xs font-medium shadow-lg border backdrop-blur-md ${
                t.tone === 'success'
                  ? 'bg-emerald-950/90 text-emerald-100 border-emerald-500/30'
                  : t.tone === 'error'
                    ? 'bg-rose-950/90 text-rose-100 border-rose-500/30'
                    : 'bg-slate-900/90 text-slate-100 border-white/10'
              }`}
            >
              {t.text}
            </div>
          ))}
        </div>
      )}
    </div>
  );
}
