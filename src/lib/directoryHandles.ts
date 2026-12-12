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

interface DiscoveredFile {
  relativePath: string;
  file: File;
  format: AudioFormat;
}

async function walkDirectoryHandle(
  dirHandle: FileSystemDirectoryHandle,
  prefix = ''
): Promise<DiscoveredFile[]> {
  const discovered: DiscoveredFile[] = [];
  const iter = (
    dirHandle as FileSystemDirectoryHandle & {
      entries: () => AsyncIterable<[string, FileSystemHandle]>;
    }
  ).entries();

  for await (const [name, entry] of iter) {
    if (name.startsWith('.')) continue;
    const rel = prefix ? `${prefix}/${name}` : name;
    if (entry.kind === 'directory') {
      const sub = await walkDirectoryHandle(entry as FileSystemDirectoryHandle, rel);
      discovered.push(...sub);
    } else if (entry.kind === 'file') {
      const fmt = detectFormatFromName(name);
      if (fmt) {
        const file = await (entry as FileSystemFileHandle).getFile();
        discovered.push({ relativePath: rel, file, format: fmt });
      }
    }
  }
  return discovered;
}

export interface ScanProgress {
  phase: 'walking' | 'parsing' | 'syncing';
  total: number;
  processed: number;
  currentFile?: string;
}

async function performIncrementalSync(
  directoryName: string,
  discovered: DiscoveredFile[],
  onProgress?: (progress: ScanProgress) => void
): Promise<SyncResult> {
  // Register live File references in memory for immediate playback
  liveFileRegistry.clear();
  for (const item of discovered) {
    liveFileRegistry.set(item.relativePath, item.file);
  }

  // Fetch stored fingerprints from local SQLite DB
  const fpRes = await fetch('/api/library/fingerprints');
  const fpJson = (await fpRes.json()) as { fingerprints: TrackFingerprint[] };
  const fpMap = new Map<string, TrackFingerprint>(
    fpJson.fingerprints.map((f) => [f.relative_path, f])
  );

  // Determine which files are new, restored, or have modified mtime/size
  const filesToParse = discovered.filter((d) => {
    const existing = fpMap.get(d.relativePath);
    if (!existing) return true;
    if (existing.missing) return true;
    return (
      existing.file_mtime !== d.file.lastModified || existing.file_size !== d.file.size
    );
  });

  const upserts: TrackUpsertInput[] = [];
  for (let i = 0; i < filesToParse.length; i++) {
    const item = filesToParse[i];
    onProgress?.({
      phase: 'parsing',
      total: filesToParse.length,
      processed: i + 1,
      currentFile: item.file.name,
    });
    const parsed = await parseAudioFileMetadata(
      item.file,
      item.relativePath,
      item.format
    );
    upserts.push(parsed);
  }

  onProgress?.({
    phase: 'syncing',
    total: discovered.length,
    processed: discovered.length,
  });

  const syncRes = await fetch('/api/library/sync', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      directoryName,
      upserts,
      presentPaths: discovered.map((d) => d.relativePath),
      fullScan: true,
    }),
  });

  if (!syncRes.ok) {
    throw new Error('Failed to save indexed tracks to local database.');
  }

  const syncJson = (await syncRes.json()) as { summary: SyncResult };
  return syncJson.summary;
}

export async function indexDirectoryHandle(
  dirHandle: FileSystemDirectoryHandle,
  onProgress?: (progress: ScanProgress) => void
): Promise<{ directoryName: string; summary: SyncResult }> {
  onProgress?.({ phase: 'walking', total: 0, processed: 0 });
  const discovered = await walkDirectoryHandle(dirHandle);
  const summary = await performIncrementalSync(dirHandle.name, discovered, onProgress);
  return { directoryName: dirHandle.name, summary };
}

export async function indexFileList(
  files: FileList,
  onProgress?: (progress: ScanProgress) => void
): Promise<{ directoryName: string; summary: SyncResult }> {
  onProgress?.({ phase: 'walking', total: files.length, processed: 0 });
  const discovered: DiscoveredFile[] = [];
  let rootName = 'Selected Music Folder';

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
    discovered.push({ relativePath: relPath, file, format: fmt });
  }

  const summary = await performIncrementalSync(rootName, discovered, onProgress);
  return { directoryName: rootName, summary };
}
