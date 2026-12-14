import type {
  AudioFormat,
  SyncResult,
  TrackFingerprint,
  TrackUpsertInput,
} from '../types/music.ts';
import { detectFormatFromName, parseAudioFileMetadata } from './audioMetadata.ts';

const IDB_NAME = 'aether-audio-fs';
const IDB_STORE = 'handles';
const DIR_HANDLE_KEY = 'music_root_dir';

// In-memory map of relative_path -> File for instant browser playback
const liveFileRegistry = new Map<string, File>();

export function getLiveAudioFile(relativePath: string): File | undefined {
  return liveFileRegistry.get(relativePath);
}

export function clearLiveAudioFiles(): void {
  liveFileRegistry.clear();
}

export function getLiveFileCount(): number {
  return liveFileRegistry.size;
}

export function supportsDirectoryPicker(): boolean {
  return typeof window !== 'undefined' && 'showDirectoryPicker' in window;
}

function openHandleDb(): Promise<IDBDatabase> {
  return new Promise((resolve, reject) => {
    const req = indexedDB.open(IDB_NAME, 1);
    req.onupgradeneeded = () => {
      if (!req.result.objectStoreNames.contains(IDB_STORE)) {
        req.result.createObjectStore(IDB_STORE);
      }
    };
    req.onsuccess = () => resolve(req.result);
    req.onerror = () => reject(req.error);
  });
}

export async function saveDirectoryHandle(
  handle: FileSystemDirectoryHandle
): Promise<void> {
  try {
    const db = await openHandleDb();
    await new Promise<void>((resolve, reject) => {
      const tx = db.transaction(IDB_STORE, 'readwrite');
      tx.objectStore(IDB_STORE).put(handle, DIR_HANDLE_KEY);
      tx.oncomplete = () => resolve();
      tx.onerror = () => reject(tx.error);
    });
    db.close();
  } catch {
    // Ignore IndexedDB quota/private browsing issues
  }
}

export async function loadSavedDirectoryHandle(): Promise<FileSystemDirectoryHandle | null> {
  try {
    const db = await openHandleDb();
    const handle = await new Promise<FileSystemDirectoryHandle | null>((resolve, reject) => {
      const tx = db.transaction(IDB_STORE, 'readonly');
      const req = tx.objectStore(IDB_STORE).get(DIR_HANDLE_KEY);
      req.onsuccess = () => resolve((req.result as FileSystemDirectoryHandle) ?? null);
      req.onerror = () => reject(req.error);
    });
    db.close();
    return handle;
  } catch {
    return null;
  }
}

export async function clearSavedDirectoryHandle(): Promise<void> {
  try {
    const db = await openHandleDb();
    await new Promise<void>((resolve, reject) => {
      const tx = db.transaction(IDB_STORE, 'readwrite');
      tx.objectStore(IDB_STORE).delete(DIR_HANDLE_KEY);
      tx.oncomplete = () => resolve();
      tx.onerror = () => reject(tx.error);
    });
    db.close();
  } catch {
    // Ignore
  }
}

export async function queryDirectoryPermission(
  handle: FileSystemDirectoryHandle,
  requestIfNeeded: boolean
): Promise<'granted' | 'prompt' | 'denied'> {
  const fsHandle = handle as FileSystemDirectoryHandle & {
    queryPermission?: (opts: { mode: 'read' }) => Promise<'granted' | 'prompt' | 'denied'>;
    requestPermission?: (opts: { mode: 'read' }) => Promise<'granted' | 'prompt' | 'denied'>;
  };
  if (fsHandle.queryPermission) {
    const state = await fsHandle.queryPermission({ mode: 'read' });
    if (state === 'granted') return 'granted';
    if (requestIfNeeded && fsHandle.requestPermission) {
      return await fsHandle.requestPermission({ mode: 'read' });
    }
    return state;
  }
  return 'granted';
}

export interface ScanProgress {
  phase: 'walking' | 'parsing' | 'syncing';
  total: number;
  processed: number;
  addedSoFar?: number;
  currentFile?: string;
}

export interface ScanBatchInfo {
  addedOrUpdatedInBatch: number;
  totalUpserted: number;
  summary: SyncResult;
}

export type ScanBatchCallback = (info: ScanBatchInfo) => void | Promise<void>;

async function postSyncBatch(
  directoryName: string,
  upserts: TrackUpsertInput[],
  presentPaths: string[],
  fullScan: boolean
): Promise<SyncResult> {
  const syncRes = await fetch('/api/library/sync', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      directoryName,
      upserts,
      presentPaths,
      fullScan,
    }),
  });

  if (!syncRes.ok) {
    throw new Error('Failed to save indexed tracks to local database.');
  }

  const syncJson = (await syncRes.json()) as { summary: SyncResult };
  return syncJson.summary;
}

async function createStreamingSyncContext(
  directoryName: string,
  knownTotal: number,
  onProgress?: (progress: ScanProgress) => void,
  onBatchSynced?: ScanBatchCallback
) {
  liveFileRegistry.clear();

  const fpRes = await fetch('/api/library/fingerprints');
  const fpJson = (await fpRes.json()) as { fingerprints: TrackFingerprint[] };
  const fpMap = new Map<string, TrackFingerprint>(
    fpJson.fingerprints.map((f) => [f.relative_path, f])
  );

  const presentPaths: string[] = [];
  let pendingBatch: TrackUpsertInput[] = [];
  let isFirstBatch = true;
  let lastFlushAt = Date.now();
  let lastWalkProgressAt = lastFlushAt;
  let discoveredCount = 0;
  let totalUpserted = 0;
  let totalAdded = 0;
  let totalUpdated = 0;
  let totalRestored = 0;
  let totalMarkedMissing = 0;

  const flushBatch = async (fullScan: boolean): Promise<SyncResult | null> => {
    if (!fullScan && pendingBatch.length === 0) return null;
    const batchToSend = pendingBatch;
    pendingBatch = [];

    if (fullScan) {
      onProgress?.({
        phase: 'syncing',
        total: knownTotal || discoveredCount,
        processed: discoveredCount,
        addedSoFar: totalUpserted + batchToSend.length,
      });
    }

    const summary = await postSyncBatch(
      directoryName,
      batchToSend,
      fullScan ? presentPaths : [],
      fullScan
    );
    totalAdded += summary.added;
    totalUpdated += summary.updated;
    totalRestored += summary.restored;
    totalMarkedMissing += summary.markedMissing;
    isFirstBatch = false;
    lastFlushAt = Date.now();

    if (!fullScan && onBatchSynced && batchToSend.length > 0) {
      await onBatchSynced({
        addedOrUpdatedInBatch: batchToSend.length,
        totalUpserted,
        summary,
      });
    }

    return summary;
  };

  const processFile = async (
    relativePath: string,
    file: File,
    format: AudioFormat
  ): Promise<void> => {
    presentPaths.push(relativePath);
    liveFileRegistry.set(relativePath, file);
    discoveredCount++;

    const existing = fpMap.get(relativePath);
    const needsParse =
      !existing ||
      existing.missing ||
      existing.file_mtime !== file.lastModified ||
      existing.file_size !== file.size;

    if (!needsParse) {
      const now = Date.now();
      if (now - lastWalkProgressAt >= 400) {
        lastWalkProgressAt = now;
        onProgress?.({
          phase: 'walking',
          total: knownTotal,
          processed: discoveredCount,
          addedSoFar: totalUpserted,
          currentFile: file.name,
        });
      }
      return;
    }

    onProgress?.({
      phase: 'parsing',
      total: knownTotal,
      processed: discoveredCount,
      addedSoFar: totalUpserted,
      currentFile: file.name,
    });

    const parsed = await parseAudioFileMetadata(file, relativePath, format);
    pendingBatch.push(parsed);
    totalUpserted++;

    const now = Date.now();
    const flushLimit = isFirstBatch ? 10 : 25;
    if (
      pendingBatch.length >= flushLimit ||
      (pendingBatch.length > 0 && now - lastFlushAt >= 800)
    ) {
      await flushBatch(false);
    }
  };

  const finalize = async (): Promise<SyncResult> => {
    const finalSummary = await flushBatch(true);
    const totalActive = finalSummary?.totalActive ?? presentPaths.length;
    const unchanged = Math.max(
      0,
      presentPaths.length - totalAdded - totalUpdated - totalRestored
    );
    return {
      added: totalAdded,
      updated: totalUpdated,
      restored: totalRestored,
      markedMissing: totalMarkedMissing,
      unchanged,
      totalActive,
    };
  };

  return { processFile, finalize };
}

async function walkAndProcessDirectory(
  dirHandle: FileSystemDirectoryHandle,
  processFile: (relativePath: string, file: File, format: AudioFormat) => Promise<void>,
  prefix = ''
): Promise<void> {
  const iter = (
    dirHandle as FileSystemDirectoryHandle & {
      entries: () => AsyncIterable<[string, FileSystemHandle]>;
    }
  ).entries();

  for await (const [name, entry] of iter) {
    if (name.startsWith('.')) continue;
    const rel = prefix ? `${prefix}/${name}` : name;
    if (entry.kind === 'directory') {
      await walkAndProcessDirectory(entry as FileSystemDirectoryHandle, processFile, rel);
    } else if (entry.kind === 'file') {
      const fmt = detectFormatFromName(name);
      if (fmt) {
        const file = await (entry as FileSystemFileHandle).getFile();
        await processFile(rel, file, fmt);
      }
    }
  }
}

export async function indexDirectoryHandle(
  dirHandle: FileSystemDirectoryHandle,
  onProgress?: (progress: ScanProgress) => void,
  onBatchSynced?: ScanBatchCallback
): Promise<{ directoryName: string; summary: SyncResult }> {
  onProgress?.({ phase: 'walking', total: 0, processed: 0, addedSoFar: 0 });
  const ctx = await createStreamingSyncContext(
    dirHandle.name,
    0,
    onProgress,
    onBatchSynced
  );
  await walkAndProcessDirectory(dirHandle, ctx.processFile);
  const summary = await ctx.finalize();
  return { directoryName: dirHandle.name, summary };
}

export async function indexFileList(
  files: FileList,
  onProgress?: (progress: ScanProgress) => void,
  onBatchSynced?: ScanBatchCallback
): Promise<{ directoryName: string; summary: SyncResult }> {
  onProgress?.({ phase: 'walking', total: files.length, processed: 0, addedSoFar: 0 });
  let rootName = 'Selected Music Folder';
  const audioItems: Array<{ relPath: string; file: File; fmt: AudioFormat }> = [];

  for (let i = 0; i < files.length; i++) {
    const file = files[i];
    const fmt = detectFormatFromName(file.name);
    if (!fmt) continue;

    const relRaw =
      (file as File & { webkitRelativePath?: string }).webkitRelativePath || file.name;
    const parts = relRaw.split('/').filter(Boolean);
    if (parts.length > 1) {
      rootName = parts[0];
    }
    const relPath = parts.length > 1 ? parts.slice(1).join('/') : relRaw;
    audioItems.push({ relPath, file, fmt });
  }

  const ctx = await createStreamingSyncContext(
    rootName,
    audioItems.length,
    onProgress,
    onBatchSynced
  );
  for (const item of audioItems) {
    await ctx.processFile(item.relPath, item.file, item.fmt);
  }
  const summary = await ctx.finalize();
  return { directoryName: rootName, summary };
}
