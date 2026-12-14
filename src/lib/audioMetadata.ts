import type { AudioFormat, TrackUpsertInput } from '../types/music.ts';

export const SUPPORTED_EXTENSIONS = ['.mp3', '.flac', '.ogg', '.wav'] as const;

export function detectFormatFromName(fileName: string): AudioFormat | null {
  const lower = fileName.toLowerCase();
  if (lower.endsWith('.mp3')) return 'MP3';
  if (lower.endsWith('.flac')) return 'FLAC';
  if (lower.endsWith('.ogg')) return 'OGG';
  if (lower.endsWith('.wav')) return 'WAV';
  return null;
}

function bytesToBase64(bytes: Uint8Array): string {
  let binary = '';
  const chunkSize = 0x8000;
  for (let i = 0; i < bytes.length; i += chunkSize) {
    const chunk = bytes.subarray(i, i + chunkSize);
    binary += String.fromCharCode(...chunk);
  }
  return btoa(binary);
}

function makeCoverDataUrl(mime: string, data: Uint8Array): string | null {
  if (!data || data.length === 0 || data.length > 1_000_000) return null;
  const normalizedMime = mime.toLowerCase().includes('png')
    ? 'image/png'
    : mime.toLowerCase().includes('webp')
      ? 'image/webp'
      : mime.toLowerCase().includes('gif')
        ? 'image/gif'
        : 'image/jpeg';
  return `data:${normalizedMime};base64,${bytesToBase64(data)}`;
}

function decodeText(bytes: Uint8Array, encodingByte = 3): string {
  if (bytes.length === 0) return '';
  let charset = 'utf-8';
  let slice = bytes;

  if (encodingByte === 0) {
    charset = 'iso-8859-1';
  } else if (encodingByte === 1) {
    if (bytes.length >= 2 && bytes[0] === 0xff && bytes[1] === 0xfe) {
      charset = 'utf-16le';
      slice = bytes.subarray(2);
    } else if (bytes.length >= 2 && bytes[0] === 0xfe && bytes[1] === 0xff) {
      charset = 'utf-16be';
      slice = bytes.subarray(2);
    } else {
      charset = 'utf-16le';
    }
  } else if (encodingByte === 2) {
    charset = 'utf-16be';
  } else {
    charset = 'utf-8';
  }

  try {
    return new TextDecoder(charset).decode(slice).replace(/\0+$/g, '').trim();
  } catch {
    return new TextDecoder('utf-8').decode(slice).replace(/\0+$/g, '').trim();
  }
}

function readSynchsafeInt(view: DataView, offset: number): number {
  return (
    ((view.getUint8(offset) & 0x7f) << 21) |
    ((view.getUint8(offset + 1) & 0x7f) << 14) |
    ((view.getUint8(offset + 2) & 0x7f) << 7) |
    (view.getUint8(offset + 3) & 0x7f)
  );
}

function inferFromPath(relativePath: string, fileName: string): {
  title: string;
  artist: string;
  album: string;
  trackNumber: number | null;
} {
  const withoutExt = fileName.replace(/\.(mp3|flac|ogg|wav)$/i, '').trim();
  const segments = relativePath.split('/').filter(Boolean);
  const parentFolder = segments.length >= 2 ? segments[segments.length - 2] : '';
  const grandParentFolder = segments.length >= 3 ? segments[segments.length - 3] : '';

  let trackNumber: number | null = null;
  let cleaned = withoutExt;
  const numMatch = cleaned.match(/^(\d{1,3})\s*[.\-_ ]\s*(.+)$/);
  if (numMatch) {
    trackNumber = Number(numMatch[1]);
    cleaned = numMatch[2].trim();
  }

  let artist = grandParentFolder || 'Unknown Artist';
  let title = cleaned || withoutExt;
  const dashSplit = cleaned.split(/\s+-\s+/);
  if (dashSplit.length >= 2) {
    artist = dashSplit[0].trim() || artist;
    title = dashSplit.slice(1).join(' - ').trim() || title;
  }

  return {
    title,
    artist,
    album: parentFolder || 'Local Library',
    trackNumber,
  };
}

const UUID_RE = /[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/gi;

function extractFirstMbid(raw: string): string | null {
  const match = raw.match(UUID_RE);
  return match && match.length > 0 ? match[0].toLowerCase() : null;
}

function mergeArtistMbids(existing: string | null | undefined, raw: string): string | null {
  const found = raw.match(UUID_RE) ?? [];
  if (found.length === 0) return existing ?? null;
  const set = new Set<string>(
    (existing ?? '')
      .split(',')
      .map((s) => s.trim().toLowerCase())
      .filter(Boolean)
  );
  for (const id of found) {
    set.add(id.toLowerCase());
  }
  return set.size > 0 ? Array.from(set).join(',') : null;
}

function decodeTxxxFrame(frameData: Uint8Array): { description: string; value: string } | null {
  if (frameData.length < 2) return null;
  const enc = frameData[0];
  let sepIdx = -1;
  let valStart = frameData.length;

  if (enc === 1 || enc === 2) {
    for (let i = 1; i + 1 < frameData.length; i += 2) {
      if (frameData[i] === 0 && frameData[i + 1] === 0) {
        sepIdx = i;
        valStart = i + 2;
        break;
      }
    }
  } else {
    sepIdx = frameData.indexOf(0, 1);
    valStart = sepIdx >= 0 ? sepIdx + 1 : frameData.length;
  }

  if (sepIdx < 1 || valStart >= frameData.length) return null;
  const description = decodeText(frameData.subarray(1, sepIdx), enc);
  const rawValSlice = frameData.subarray(valStart);
  // ID3v2.4 can separate multi-value strings with null bytes; replace internal nulls with spaces so UUID regex finds all of them
  const value = decodeText(rawValSlice, enc).replace(/\0+/g, ' ').trim();
  return { description, value };
}

interface ParsedPartialTags {
  title?: string;
  artist?: string;
  album?: string;
  track_number?: number | null;
  year?: number | null;
  genre?: string | null;
  duration_sec?: number;
  sample_rate?: number | null;
  bit_depth?: number | null;
  bitrate?: number | null;
  cover_data_url?: string | null;
  mbid_recording?: string | null;
  mbid_release?: string | null;
  mbid_artist?: string | null;
}

function parseId3v2(buffer: ArrayBuffer): ParsedPartialTags & { tagSize: number } {
  const bytes = new Uint8Array(buffer);
  const view = new DataView(buffer);
  const result: ParsedPartialTags & { tagSize: number } = { tagSize: 0 };

  if (
    bytes.length < 10 ||
    bytes[0] !== 0x49 ||
    bytes[1] !== 0x44 ||
    bytes[2] !== 0x33
  ) {
    return result;
  }

  const majorVersion = bytes[3];
  const flags = bytes[5];
  const tagSize = readSynchsafeInt(view, 6);
  result.tagSize = tagSize + 10;

  let offset = 10;
  if ((flags & 0x40) !== 0 && offset + 4 <= bytes.length) {
    const extSize =
      majorVersion === 4 ? readSynchsafeInt(view, offset) : view.getUint32(offset);
    offset += majorVersion === 4 ? extSize : extSize + 4;
  }

  const end = Math.min(bytes.length, 10 + tagSize);

  while (offset + (majorVersion === 2 ? 6 : 10) <= end) {
    if (bytes[offset] === 0) break;

    let frameId = '';
    let frameSize = 0;
    let headerLen = 10;

    if (majorVersion === 2) {
      frameId = String.fromCharCode(bytes[offset], bytes[offset + 1], bytes[offset + 2]);
      frameSize =
        (bytes[offset + 3] << 16) | (bytes[offset + 4] << 8) | bytes[offset + 5];
      headerLen = 6;
    } else {
      frameId = String.fromCharCode(
        bytes[offset],
        bytes[offset + 1],
        bytes[offset + 2],
        bytes[offset + 3]
      );
      frameSize =
        majorVersion === 4
          ? readSynchsafeInt(view, offset + 4)
          : view.getUint32(offset + 4);
    }

    if (frameSize <= 0 || offset + headerLen + frameSize > end) break;
    const frameData = bytes.subarray(offset + headerLen, offset + headerLen + frameSize);
    offset += headerLen + frameSize;

    if (frameId === 'TIT2' || frameId === 'TT2') {
      result.title = decodeText(frameData.subarray(1), frameData[0]);
    } else if (frameId === 'TPE1' || frameId === 'TP1') {
      result.artist = decodeText(frameData.subarray(1), frameData[0]);
    } else if (frameId === 'TALB' || frameId === 'TAL') {
      result.album = decodeText(frameData.subarray(1), frameData[0]);
    } else if (frameId === 'TRCK' || frameId === 'TRK') {
      const raw = decodeText(frameData.subarray(1), frameData[0]);
      const n = parseInt(raw.split('/')[0], 10);
      if (Number.isFinite(n)) result.track_number = n;
    } else if (frameId === 'TYER' || frameId === 'TDRC' || frameId === 'TYE') {
      const raw = decodeText(frameData.subarray(1), frameData[0]);
      const y = parseInt(raw.slice(0, 4), 10);
      if (Number.isFinite(y) && y > 1800 && y < 2200) result.year = y;
    } else if (frameId === 'TCON' || frameId === 'TCO') {
      result.genre = decodeText(frameData.subarray(1), frameData[0]) || null;
    } else if ((frameId === 'APIC' || frameId === 'PIC') && !result.cover_data_url) {
      const enc = frameData[0];
      let pos = 1;
      let mime = 'image/jpeg';
      if (frameId === 'PIC') {
        mime = String.fromCharCode(frameData[1], frameData[2], frameData[3]).toLowerCase();
        pos = 4;
      } else {
        const mimeEnd = frameData.indexOf(0, pos);
        if (mimeEnd > pos) {
          mime = new TextDecoder('ascii').decode(frameData.subarray(pos, mimeEnd));
          pos = mimeEnd + 1;
        }
      }
      pos += 1; // picture type
      // skip description (1 or 2 null bytes depending on UTF-16)
      if (enc === 1 || enc === 2) {
        while (pos + 1 < frameData.length) {
          if (frameData[pos] === 0 && frameData[pos + 1] === 0) {
            pos += 2;
            break;
          }
          pos += 2;
        }
      } else {
        const descEnd = frameData.indexOf(0, pos);
        pos = descEnd >= 0 ? descEnd + 1 : frameData.length;
      }
      if (pos < frameData.length) {
        result.cover_data_url = makeCoverDataUrl(mime, frameData.subarray(pos));
      }
    } else if (frameId === 'UFID' || frameId === 'UFI') {
      const sep = frameData.indexOf(0);
      if (sep > 0 && sep + 1 < frameData.length) {
        const owner = new TextDecoder('ascii').decode(frameData.subarray(0, sep)).trim().toLowerCase();
        if (owner === 'http://musicbrainz.org') {
          const ident = new TextDecoder('ascii')
            .decode(frameData.subarray(sep + 1))
            .replace(/\0+$/g, '')
            .trim();
          const mbid = extractFirstMbid(ident);
          if (mbid) result.mbid_recording = mbid;
        }
      }
    } else if (frameId === 'TXXX' || frameId === 'TXX') {
      const txxx = decodeTxxxFrame(frameData);
      if (txxx) {
        const desc = txxx.description.trim().toLowerCase();
        if (
          !result.mbid_recording &&
          (desc === 'musicbrainz recording id' ||
            desc === 'musicbrainz track id' ||
            desc === 'musicbrainz_trackid' ||
            desc === 'musicbrainz_recordingid')
        ) {
          const mbid = extractFirstMbid(txxx.value);
          if (mbid) result.mbid_recording = mbid;
        } else if (
          desc === 'musicbrainz album id' ||
          desc === 'musicbrainz release id' ||
          desc === 'musicbrainz_albumid'
        ) {
          const mbid = extractFirstMbid(txxx.value);
          if (mbid) result.mbid_release = mbid;
        } else if (
          desc === 'musicbrainz artist id' ||
          desc === 'musicbrainz_artistid'
        ) {
          result.mbid_artist = mergeArtistMbids(result.mbid_artist, txxx.value);
        }
      }
    }
  }

  return result;
}

function parseMp3FrameHeader(bytes: Uint8Array, startOffset: number): {
  sample_rate?: number;
  bitrate?: number;
} {
  const srTableMpeg1 = [44100, 48000, 32000];
  const srTableMpeg2 = [22050, 24000, 16000];
  const brTableV1L3 = [
    0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0,
  ];
  const brTableV2L3 = [
    0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0,
  ];

  const limit = Math.min(bytes.length - 4, startOffset + 65536);
  for (let i = Math.max(0, startOffset); i < limit; i++) {
    if (bytes[i] === 0xff && (bytes[i + 1] & 0xe0) === 0xe0) {
      const versionBits = (bytes[i + 1] >> 3) & 0x03;
      const layerBits = (bytes[i + 1] >> 1) & 0x03;
      const brIdx = (bytes[i + 2] >> 4) & 0x0f;
      const srIdx = (bytes[i + 2] >> 2) & 0x03;
      if (versionBits === 1 || layerBits !== 1 || brIdx === 0 || brIdx === 15 || srIdx === 3) {
        continue;
      }
      const isMpeg1 = versionBits === 3;
      const sample_rate = isMpeg1 ? srTableMpeg1[srIdx] : srTableMpeg2[srIdx];
      const bitrate = isMpeg1 ? brTableV1L3[brIdx] : brTableV2L3[brIdx];
      return { sample_rate, bitrate };
    }
  }
  return {};
}

function parseVorbisComments(
  bytes: Uint8Array,
  startOffset: number,
  maxLen: number
): ParsedPartialTags {
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  const result: ParsedPartialTags = {};
  let pos = startOffset;
  const end = Math.min(bytes.length, startOffset + maxLen);
  if (pos + 4 > end) return result;

  const vendorLen = view.getUint32(pos, true);
  pos += 4 + vendorLen;
  if (pos + 4 > end) return result;

  const commentCount = view.getUint32(pos, true);
  pos += 4;

  for (let i = 0; i < commentCount && pos + 4 <= end; i++) {
    const len = view.getUint32(pos, true);
    pos += 4;
    if (len < 0 || pos + len > end) break;
    const raw = new TextDecoder('utf-8').decode(bytes.subarray(pos, pos + len));
    pos += len;

    const eq = raw.indexOf('=');
    if (eq <= 0) continue;
    const key = raw.slice(0, eq).toUpperCase();
    const val = raw.slice(eq + 1).trim();
    if (!val) continue;

    if (key === 'TITLE') result.title = val;
    else if (key === 'ARTIST') result.artist = val;
    else if (key === 'ALBUM') result.album = val;
    else if (key === 'GENRE') result.genre = val;
    else if (key === 'TRACKNUMBER') {
      const n = parseInt(val.split('/')[0], 10);
      if (Number.isFinite(n)) result.track_number = n;
    } else if (key === 'DATE' || key === 'YEAR') {
      const y = parseInt(val.slice(0, 4), 10);
      if (Number.isFinite(y) && y > 1800 && y < 2200) result.year = y;
    } else if (key === 'MUSICBRAINZ_TRACKID' || key === 'MUSICBRAINZ_RECORDINGID') {
      const mbid = extractFirstMbid(val);
      if (mbid && (!result.mbid_recording || key === 'MUSICBRAINZ_RECORDINGID')) {
        result.mbid_recording = mbid;
      }
    } else if (key === 'MUSICBRAINZ_ALBUMID' || key === 'MUSICBRAINZ_RELEASEID') {
      const mbid = extractFirstMbid(val);
      if (mbid) result.mbid_release = mbid;
    } else if (key === 'MUSICBRAINZ_ARTISTID') {
      result.mbid_artist = mergeArtistMbids(result.mbid_artist, val);
    }
  }
  return result;
}

function parseFlac(buffer: ArrayBuffer): ParsedPartialTags {
  const bytes = new Uint8Array(buffer);
  const view = new DataView(buffer);
  const result: ParsedPartialTags = {};

  if (
    bytes.length < 8 ||
    bytes[0] !== 0x66 ||
    bytes[1] !== 0x4c ||
    bytes[2] !== 0x61 ||
    bytes[3] !== 0x43
  ) {
    return result;
  }

  let offset = 4;
  let isLast = false;

  while (!isLast && offset + 4 <= bytes.length) {
    const header = bytes[offset];
    isLast = (header & 0x80) !== 0;
    const blockType = header & 0x7f;
    const blockLen =
      (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3];
    offset += 4;
    if (offset + blockLen > bytes.length) break;

    if (blockType === 0 && blockLen >= 18) {
      // STREAMINFO
      const b10 = bytes[offset + 10];
      const b11 = bytes[offset + 11];
      const b12 = bytes[offset + 12];
      const b13 = bytes[offset + 13];
      const sampleRate = (b10 << 12) | (b11 << 4) | (b12 >> 4);
      const bitDepth = (((b12 & 0x01) << 4) | (b13 >> 4)) + 1;
      const totalSamplesHigh = b13 & 0x0f;
      const totalSamplesLow = view.getUint32(offset + 14);
      const totalSamples = totalSamplesHigh * 2 ** 32 + totalSamplesLow;
      if (sampleRate > 0) {
        result.sample_rate = sampleRate;
        result.bit_depth = bitDepth;
        if (totalSamples > 0) {
          result.duration_sec = totalSamples / sampleRate;
        }
      }
    } else if (blockType === 4) {
      const comments = parseVorbisComments(bytes, offset, blockLen);
      Object.assign(result, comments);
    } else if (blockType === 6 && !result.cover_data_url && blockLen > 32) {
      // PICTURE block
      let p = offset + 4;
      const mimeLen = view.getUint32(p);
      p += 4;
      if (p + mimeLen + 4 <= offset + blockLen) {
        const mime = new TextDecoder('ascii').decode(bytes.subarray(p, p + mimeLen));
        p += mimeLen;
        const descLen = view.getUint32(p);
        p += 4 + descLen + 16; // skip desc + width/height/depth/colors
        if (p + 4 <= offset + blockLen) {
          const dataLen = view.getUint32(p);
          p += 4;
          if (p + dataLen <= offset + blockLen) {
            result.cover_data_url = makeCoverDataUrl(mime, bytes.subarray(p, p + dataLen));
          }
        }
      }
    }

    offset += blockLen;
  }

  return result;
}

function parseOgg(buffer: ArrayBuffer): ParsedPartialTags {
  const bytes = new Uint8Array(buffer);
  const view = new DataView(buffer);
  const result: ParsedPartialTags = {};

  // Assemble first few Ogg packets from pages
  let offset = 0;
  let packetChunks: Uint8Array[] = [];
  let packetsParsed = 0;

  while (offset + 27 <= bytes.length && packetsParsed < 3) {
    if (
      bytes[offset] !== 0x4f ||
      bytes[offset + 1] !== 0x67 ||
      bytes[offset + 2] !== 0x67 ||
      bytes[offset + 3] !== 0x53
    ) {
      break;
    }
    const segCount = bytes[offset + 26];
    const segTableStart = offset + 27;
    let bodyStart = segTableStart + segCount;
    if (bodyStart > bytes.length) break;

    let dataOffset = bodyStart;
    for (let s = 0; s < segCount; s++) {
      const segLen = bytes[segTableStart + s];
      if (dataOffset + segLen > bytes.length) break;
      packetChunks.push(bytes.subarray(dataOffset, dataOffset + segLen));
      dataOffset += segLen;

      if (segLen < 255) {
        const totalLen = packetChunks.reduce((acc, c) => acc + c.length, 0);
        const packet = new Uint8Array(totalLen);
        let p = 0;
        for (const c of packetChunks) {
          packet.set(c, p);
          p += c.length;
        }
        packetChunks = [];
        packetsParsed++;

        // Identify Vorbis / Opus packets
        if (
          packet.length >= 16 &&
          packet[0] === 0x01 &&
          new TextDecoder('ascii').decode(packet.subarray(1, 7)) === 'vorbis'
        ) {
          const pv = new DataView(packet.buffer, packet.byteOffset, packet.byteLength);
          result.sample_rate = pv.getUint32(12, true);
        } else if (
          packet.length >= 19 &&
          new TextDecoder('ascii').decode(packet.subarray(0, 8)) === 'OpusHead'
        ) {
          const pv = new DataView(packet.buffer, packet.byteOffset, packet.byteLength);
          result.sample_rate = pv.getUint32(12, true) || 48000;
        } else if (
          packet.length >= 7 &&
          packet[0] === 0x03 &&
          new TextDecoder('ascii').decode(packet.subarray(1, 7)) === 'vorbis'
        ) {
          Object.assign(result, parseVorbisComments(packet, 7, packet.length - 7));
        } else if (
          packet.length >= 8 &&
          new TextDecoder('ascii').decode(packet.subarray(0, 8)) === 'OpusTags'
        ) {
          Object.assign(result, parseVorbisComments(packet, 8, packet.length - 8));
        }
      }
    }
    offset = dataOffset;
  }

  return result;
}

function parseWav(buffer: ArrayBuffer): ParsedPartialTags {
  const bytes = new Uint8Array(buffer);
  const view = new DataView(buffer);
  const result: ParsedPartialTags = {};

  if (
    bytes.length < 12 ||
    new TextDecoder('ascii').decode(bytes.subarray(0, 4)) !== 'RIFF' ||
    new TextDecoder('ascii').decode(bytes.subarray(8, 12)) !== 'WAVE'
  ) {
    return result;
  }

  let offset = 12;
  let byteRate = 0;
  let dataSize = 0;

  while (offset + 8 <= bytes.length) {
    const chunkId = new TextDecoder('ascii').decode(bytes.subarray(offset, offset + 4));
    const chunkSize = view.getUint32(offset + 4, true);
    const dataStart = offset + 8;

    if (chunkId === 'fmt ' && chunkSize >= 16 && dataStart + 16 <= bytes.length) {
      result.sample_rate = view.getUint32(dataStart + 4, true);
      byteRate = view.getUint32(dataStart + 8, true);
      result.bit_depth = view.getUint16(dataStart + 14, true);
    } else if (chunkId === 'data') {
      dataSize = chunkSize;
    } else if (chunkId === 'LIST' && dataStart + 4 <= bytes.length) {
      const listType = new TextDecoder('ascii').decode(bytes.subarray(dataStart, dataStart + 4));
      if (listType === 'INFO') {
        let p = dataStart + 4;
        const listEnd = Math.min(bytes.length, dataStart + chunkSize);
        while (p + 8 <= listEnd) {
          const subId = new TextDecoder('ascii').decode(bytes.subarray(p, p + 4));
          const subLen = view.getUint32(p + 4, true);
          const subStart = p + 8;
          const subEnd = Math.min(listEnd, subStart + subLen);
          const val = new TextDecoder('utf-8')
            .decode(bytes.subarray(subStart, subEnd))
            .replace(/\0+$/g, '')
            .trim();
          if (val) {
            if (subId === 'INAM') result.title = val;
            else if (subId === 'IART') result.artist = val;
            else if (subId === 'IPRD') result.album = val;
            else if (subId === 'IGNR') result.genre = val;
            else if (subId === 'ICRD') {
              const y = parseInt(val.slice(0, 4), 10);
              if (Number.isFinite(y)) result.year = y;
            }
          }
          p = subStart + subLen + (subLen % 2);
        }
      }
    } else if ((chunkId === 'id3 ' || chunkId === 'ID3 ') && dataStart < bytes.length) {
      const slice = buffer.slice(dataStart, Math.min(bytes.length, dataStart + chunkSize));
      const id3Tags = parseId3v2(slice);
      Object.assign(result, id3Tags);
    }

    offset = dataStart + chunkSize + (chunkSize % 2);
  }

  if (byteRate > 0 && dataSize > 0) {
    result.duration_sec = dataSize / byteRate;
  }

  return result;
}

async function probeDurationViaAudioElement(file: File): Promise<number> {
  return new Promise((resolve) => {
    const url = URL.createObjectURL(file);
    const audio = new Audio();
    audio.preload = 'metadata';
    const timer = window.setTimeout(() => {
      cleanup();
      resolve(0);
    }, 1500);

    const cleanup = () => {
      window.clearTimeout(timer);
      audio.removeEventListener('loadedmetadata', onLoaded);
      audio.removeEventListener('error', onError);
      audio.src = '';
      URL.revokeObjectURL(url);
    };

    const onLoaded = () => {
      const dur = Number.isFinite(audio.duration) ? audio.duration : 0;
      cleanup();
      resolve(dur);
    };

    const onError = () => {
      cleanup();
      resolve(0);
    };

    audio.addEventListener('loadedmetadata', onLoaded);
    audio.addEventListener('error', onError);
    audio.src = url;
  });
}

export async function parseAudioFileMetadata(
  file: File,
  relativePath: string,
  format: AudioFormat
): Promise<TrackUpsertInput> {
  const fallback = inferFromPath(relativePath, file.name);
  let tags: ParsedPartialTags = {};

  try {
    // Read up to first 1.5MB for tags & embedded artwork
    const headSize = Math.min(file.size, 1_500_000);
    const headBuffer = await file.slice(0, headSize).arrayBuffer();

    if (format === 'MP3') {
      const id3v2 = parseId3v2(headBuffer);
      const mp3Header = parseMp3FrameHeader(
        new Uint8Array(headBuffer),
        id3v2.tagSize
      );
      tags = {
        ...id3v2,
        sample_rate: mp3Header.sample_rate ?? 44100,
        bitrate: mp3Header.bitrate ?? null,
      };
      if (mp3Header.bitrate && mp3Header.bitrate > 0 && file.size > id3v2.tagSize) {
        const audioBytes = file.size - id3v2.tagSize;
        tags.duration_sec = (audioBytes * 8) / (mp3Header.bitrate * 1000);
      }
      // Check ID3v1 tail if core tags missing
      if ((!tags.title || !tags.artist) && file.size >= 128) {
        const tail = new Uint8Array(await file.slice(file.size - 128).arrayBuffer());
        if (tail[0] === 0x54 && tail[1] === 0x41 && tail[2] === 0x47) {
          const dec = new TextDecoder('iso-8859-1');
          const t = dec.decode(tail.subarray(3, 33)).replace(/\0+$/g, '').trim();
          const a = dec.decode(tail.subarray(33, 63)).replace(/\0+$/g, '').trim();
          const al = dec.decode(tail.subarray(63, 93)).replace(/\0+$/g, '').trim();
          if (!tags.title && t) tags.title = t;
          if (!tags.artist && a) tags.artist = a;
          if (!tags.album && al) tags.album = al;
        }
      }
    } else if (format === 'FLAC') {
      tags = parseFlac(headBuffer);
    } else if (format === 'OGG') {
      tags = parseOgg(headBuffer);
    } else if (format === 'WAV') {
      tags = parseWav(headBuffer);
    }
  } catch {
    // Graceful fallback to filename inference
  }

  let durationSec = tags.duration_sec && tags.duration_sec > 0 ? tags.duration_sec : 0;
  if (durationSec <= 0) {
    durationSec = await probeDurationViaAudioElement(file);
  }

  return {
    relative_path: relativePath,
    file_name: file.name,
    file_mtime: file.lastModified,
    file_size: file.size,
    title: tags.title || fallback.title,
    artist: tags.artist || fallback.artist,
    album: tags.album || fallback.album,
    track_number: tags.track_number ?? fallback.trackNumber,
    year: tags.year ?? null,
    genre: tags.genre ?? null,
    duration_sec: durationSec,
    format,
    sample_rate: tags.sample_rate ?? null,
    bit_depth: tags.bit_depth ?? null,
    bitrate: tags.bitrate ?? null,
    cover_data_url: tags.cover_data_url ?? null,
    mbid_recording: tags.mbid_recording ?? null,
    mbid_release: tags.mbid_release ?? null,
    mbid_artist: tags.mbid_artist ?? null,
  };
}
