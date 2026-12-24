/**
 * Zero-dependency IndexedDB persistence for the V2 Workspace.
 * Stores uploaded File blobs, detected overlays, cut pieces, Step 3 orientations,
 * and Step 4 joined pairs locally in the browser so page reloads never lose work.
 */

const DB_NAME = 'paperrebuild_v2_workspace';
const DB_VERSION = 1;
const STORE_NAME = 'state';
const STATE_KEY = 'current';

export interface PersistedV2Image {
  id: string;
  file: File;
  width: number | null;
  height: number | null;
}

export interface PersistedV2Overlay {
  sourceImageId: string;
  filename: string;
  pieceCount: number;
  processingMs: number;
  overlayDataUrl: string;
}

export interface PersistedV2Orientation {
  angleDeg: number;
  width: number;
  height: number;
  imagePngBase64: string;
  dataUrl: string;
  confidence: number;
  method: string;
  reason: string;
  detectedText: string;
  ruledLineAngleDeg: number | null;
  dictWordHits: number;
  needsReview: boolean;
  isManual: boolean;
  processingMs: number;
}

export interface PersistedV2Piece {
  id: string;
  sourceImageId: string;
  sourceFilename: string;
  pieceNumber: number;
  index: number;
  width: number;
  height: number;
  sourceX: number;
  sourceY: number;
  areaPx: number;
  edgeType: string;
  qualityScore: number;
  isTouchingSplit: boolean;
  imagePngBase64: string;
  dataUrl: string;
  oriented?: PersistedV2Orientation;
}

export interface PersistedV2JoinedPair {
  id: string;
  pieceAId: string;
  pieceBId: string;
  pieceANumber: number;
  pieceBNumber: number;
  score: number;
  confidence: number;
  angleAppliedDeg: number;
  bFlipped180: boolean;
  reason: string;
  metrics: Record<string, number>;
  width: number;
  height: number;
  mergedPngBase64: string;
  mergedDataUrl: string;
  isManual: boolean;
  processingMs: number;
}

export interface PersistedV2CandidatePair {
  pieceAId: string;
  pieceBId: string;
  pieceANumber: number;
  pieceBNumber: number;
  matched: boolean;
  score: number;
  confidence: number;
  bFlipped180: boolean;
  reason: string;
}

export interface PersistedV2RoundNode {
  id: string;
  label: string; // e.g. "#1+#5" or "(#1+#5)+(#2+#3)"
  pieceNumbers: number[];
  width: number;
  height: number;
  imagePngBase64: string;
  dataUrl: string;
  needsReview: boolean;
  isPassThrough?: boolean;
  sourcePairId?: string;
  score?: number;
  confidence?: number;
  bFlipped180?: boolean;
  reason?: string;
  metrics?: Record<string, number>;
}

export interface PersistedV2Round {
  roundNumber: number;
  inputCount: number;
  outputCount: number;
  isFinal: boolean;
  pairs: PersistedV2JoinedPair[];
  nodes: PersistedV2RoundNode[];
  passThroughNodes: PersistedV2RoundNode[];
  candidatePairs: PersistedV2CandidatePair[];
}

export interface PersistedV2WorkspaceState {
  version: number;
  savedAt: string;
  mode: 'combined' | 'individual';
  allowFineSkew: boolean;
  images: PersistedV2Image[];
  overlays: PersistedV2Overlay[];
  pieces: PersistedV2Piece[];
  showBeforeMap: Record<string, boolean>;
  joinedPairs: PersistedV2JoinedPair[];
  candidatePairs: PersistedV2CandidatePair[];
  unpairedPieceIds: string[];
  rounds?: PersistedV2Round[];
}

function openDb(): Promise<IDBDatabase> {
  return new Promise((resolve, reject) => {
    if (typeof indexedDB === 'undefined') {
      reject(new Error('IndexedDB unavailable'));
      return;
    }
    const req = indexedDB.open(DB_NAME, DB_VERSION);
    req.onupgradeneeded = () => {
      const db = req.result;
      if (!db.objectStoreNames.contains(STORE_NAME)) {
        db.createObjectStore(STORE_NAME);
      }
    };
    req.onsuccess = () => resolve(req.result);
    req.onerror = () => reject(req.error ?? new Error('Failed to open IndexedDB'));
  });
}

export async function loadV2WorkspaceState(): Promise<PersistedV2WorkspaceState | null> {
  try {
    const db = await openDb();
    return await new Promise<PersistedV2WorkspaceState | null>((resolve, reject) => {
      const tx = db.transaction(STORE_NAME, 'readonly');
      const store = tx.objectStore(STORE_NAME);
      const req = store.get(STATE_KEY);
      req.onsuccess = () => {
        const val = req.result as PersistedV2WorkspaceState | undefined;
        resolve(val && val.version === 1 ? val : null);
      };
      req.onerror = () => reject(req.error ?? new Error('Failed to read V2 state'));
      tx.oncomplete = () => db.close();
    });
  } catch {
    return null;
  }
}

export async function saveV2WorkspaceState(state: PersistedV2WorkspaceState): Promise<boolean> {
  try {
    const db = await openDb();
    return await new Promise<boolean>((resolve, reject) => {
      const tx = db.transaction(STORE_NAME, 'readwrite');
      const store = tx.objectStore(STORE_NAME);
      const req = store.put(state, STATE_KEY);
      req.onsuccess = () => resolve(true);
      req.onerror = () => reject(req.error ?? new Error('Failed to save V2 state'));
      tx.oncomplete = () => db.close();
    });
  } catch {
    return false;
  }
}

export async function clearV2WorkspaceState(): Promise<void> {
  try {
    const db = await openDb();
    await new Promise<void>((resolve, reject) => {
      const tx = db.transaction(STORE_NAME, 'readwrite');
      const store = tx.objectStore(STORE_NAME);
      const req = store.delete(STATE_KEY);
      req.onsuccess = () => resolve();
      req.onerror = () => reject(req.error ?? new Error('Failed to clear V2 state'));
      tx.oncomplete = () => db.close();
    });
  } catch {
    // Ignore storage cleanup failures in restricted browser modes
  }
}
