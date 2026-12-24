import { useEffect, useRef, useState, type ChangeEvent, type DragEvent } from 'react';
import {
  AlertTriangle,
  ArrowRight,
  CheckCircle2,
  Compass,
  Download,
  FlaskConical,
  FlipVertical2,
  HardDrive,
  ImageIcon,
  Layers,
  Link2,
  Loader2,
  Play,
  Puzzle,
  RotateCcw,
  RotateCw,
  Scissors,
  Sparkles,
  Trash2,
  Undo2,
  UploadCloud,
  X,
} from 'lucide-react';
import { ApiClientError } from '../../services/apiClient';
import {
  joinV2Pair,
  rotateV2Piece,
  segmentV2Pieces,
  straightenV2Piece,
} from '../../services/v2Api';
import {
  clearV2WorkspaceState,
  loadV2WorkspaceState,
  saveV2WorkspaceState,
  type PersistedV2CandidatePair,
  type PersistedV2JoinedPair,
  type PersistedV2Orientation,
  type PersistedV2Overlay,
  type PersistedV2Piece,
  type PersistedV2Round,
  type PersistedV2RoundNode,
} from '../../services/v2Storage';

interface V2UploadedImage {
  id: string;
  file: File;
  previewUrl: string;
  width: number | null;
  height: number | null;
}

type PreviewBgMode = 'checker' | 'white' | 'dark';

const ACCEPTED_MIME_PREFIX = 'image/';
const ACCEPTED_EXTENSIONS = new Set(['.jpg', '.jpeg', '.png', '.webp', '.tif', '.tiff']);

const CHECKERBOARD_STYLE = {
  backgroundImage:
    'linear-gradient(45deg, #1e293b 25%, transparent 25%), ' +
    'linear-gradient(-45deg, #1e293b 25%, transparent 25%), ' +
    'linear-gradient(45deg, transparent 75%, #1e293b 75%), ' +
    'linear-gradient(-45deg, transparent 75%, #1e293b 75%)',
  backgroundSize: '16px 16px',
  backgroundPosition: '0 0, 0 8px, 8px -8px, -8px 0px',
  backgroundColor: '#0f172a',
};

function getPreviewBgStyle(mode: PreviewBgMode) {
  if (mode === 'white') return { backgroundColor: '#ffffff' };
  if (mode === 'dark') return { backgroundColor: '#020617' };
  return CHECKERBOARD_STYLE;
}

function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
}

function wrap180(deg: number): number {
  let v = ((deg + 180) % 360) - 180;
  if (v <= -180) v += 360;
  return Math.round(v * 100) / 100;
}

function formatMethodLabel(method: string): string {
  switch (method) {
    case 'ocr_and_ruled_lines':
      return 'OCR + Ruled Lines';
    case 'ocr_upright':
      return 'OCR Upright';
    case 'ruled_lines_only':
      return 'Ruled Lines Only';
    case 'straight_edge':
      return 'Straight Edge';
    case 'manual':
      return 'Manual Adjust';
    default:
      return 'Kept Original';
  }
}

function computePyramidPlan(n: number): number[] {
  if (n <= 0) return [];
  const plan = [n];
  let cur = n;
  while (cur > 1) {
    cur = Math.ceil(cur / 2);
    plan.push(cur);
  }
  return plan;
}

function piecesToNodes(pieces: PersistedV2Piece[]): PersistedV2RoundNode[] {
  return pieces.map((p) => {
    const o = p.oriented;
    return {
      id: p.id,
      label: `#${p.pieceNumber}`,
      pieceNumbers: [p.pieceNumber],
      width: o?.width ?? p.width,
      height: o?.height ?? p.height,
      imagePngBase64: o?.imagePngBase64 ?? p.imagePngBase64,
      dataUrl: o?.dataUrl ?? p.dataUrl,
      needsReview: Boolean(o?.needsReview),
    };
  });
}

/**
 * Exact maximum-weight disjoint 2-node pairing via bitmask DP for N <= 12.
 * Falls back to greedy max-weight matching for N > 12.
 */
function selectOptimalDisjointPairs(
  nodeIds: string[],
  candidates: PersistedV2CandidatePair[],
): { chosen: PersistedV2CandidatePair[]; unpairedIds: string[] } {
  const n = nodeIds.length;
  const idxMap = new Map<string, number>();
  nodeIds.forEach((id, i) => idxMap.set(id, i));

  const valid = candidates.filter((c) => c.matched && idxMap.has(c.pieceAId) && idxMap.has(c.pieceBId));

  if (n > 12) {
    const used = new Set<string>();
    const chosen: PersistedV2CandidatePair[] = [];
    const sorted = [...valid].sort((a, b) => b.score - a.score);
    for (const c of sorted) {
      if (used.has(c.pieceAId) || used.has(c.pieceBId)) continue;
      used.add(c.pieceAId);
      used.add(c.pieceBId);
      chosen.push(c);
    }
    return { chosen, unpairedIds: nodeIds.filter((id) => !used.has(id)) };
  }

  const edgeByPair = new Map<number, PersistedV2CandidatePair>();
  for (const c of valid) {
    const i = idxMap.get(c.pieceAId)!;
    const j = idxMap.get(c.pieceBId)!;
    const key = (1 << i) | (1 << j);
    const existing = edgeByPair.get(key);
    if (!existing || c.score > existing.score) {
      edgeByPair.set(key, c);
    }
  }

  const totalMasks = 1 << n;
  const dp = new Float64Array(totalMasks);
  const dpCount = new Int16Array(totalMasks);
  const choice = new Int32Array(totalMasks).fill(-1);
  dp.fill(Number.NEGATIVE_INFINITY);
  dpCount.fill(-1);
  dp[0] = 0;
  dpCount[0] = 0;

  for (let mask = 0; mask < totalMasks; mask++) {
    if (dpCount[mask] < 0) continue;
    let first = -1;
    for (let i = 0; i < n; i++) {
      if ((mask & (1 << i)) === 0) {
        first = i;
        break;
      }
    }
    if (first === -1) continue;

    const skipMask = mask | (1 << first);
    if (
      dpCount[mask] > dpCount[skipMask] ||
      (dpCount[mask] === dpCount[skipMask] && dp[mask] > dp[skipMask])
    ) {
      dpCount[skipMask] = dpCount[mask];
      dp[skipMask] = dp[mask];
      choice[skipMask] = -2 - first;
    }

    for (let j = first + 1; j < n; j++) {
      if ((mask & (1 << j)) !== 0) continue;
      const pairKey = (1 << first) | (1 << j);
      const edge = edgeByPair.get(pairKey);
      if (!edge) continue;
      const nextMask = mask | pairKey;
      const nextCount = dpCount[mask] + 1;
      const nextScore = dp[mask] + edge.score;
      if (
        nextCount > dpCount[nextMask] ||
        (nextCount === dpCount[nextMask] && nextScore > dp[nextMask])
      ) {
        dpCount[nextMask] = nextCount;
        dp[nextMask] = nextScore;
        choice[nextMask] = pairKey;
      }
    }
  }

  const chosen: PersistedV2CandidatePair[] = [];
  const used = new Set<string>();
  let cur = totalMasks - 1;
  while (cur > 0) {
    const c = choice[cur];
    if (c === -1) break;
    if (c <= -2) {
      const skippedBit = -(c + 2);
      cur &= ~(1 << skippedBit);
      continue;
    }
    const edge = edgeByPair.get(c);
    if (edge) {
      chosen.push(edge);
      used.add(edge.pieceAId);
      used.add(edge.pieceBId);
    }
    cur &= ~c;
  }

  chosen.sort((a, b) => b.score - a.score);
  return { chosen, unpairedIds: nodeIds.filter((id) => !used.has(id)) };
}

function getConfBadgeStyle(conf: number): string {
  const pct = Math.round(conf * 100);
  if (pct >= 70) return 'bg-emerald-500/15 text-emerald-200 border-emerald-500/35';
  if (pct >= 45) return 'bg-amber-500/15 text-amber-200 border-amber-500/35';
  return 'bg-rose-500/15 text-rose-200 border-rose-500/35';
}

export function V2WorkspacePage() {
  const inputRef = useRef<HTMLInputElement | null>(null);
  const [hydrated, setHydrated] = useState(false);
  const [lastSavedText, setLastSavedText] = useState<string | null>(null);

  const [images, setImages] = useState<V2UploadedImage[]>([]);
  const [isDragging, setIsDragging] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const [mode, setMode] = useState<'combined' | 'individual'>('combined');
  const [isDetecting, setIsDetecting] = useState(false);
  const [overlays, setOverlays] = useState<PersistedV2Overlay[]>([]);
  const [pieces, setPieces] = useState<PersistedV2Piece[]>([]);

  // Step 3 state
  const [allowFineSkew, setAllowFineSkew] = useState(true);
  const [isStraightening, setIsStraightening] = useState(false);
  const [straightenProgress, setStraightenProgress] = useState<{ done: number; total: number } | null>(null);
  const [busyPieceId, setBusyPieceId] = useState<string | null>(null);
  const [showBeforeMap, setShowBeforeMap] = useState<Record<string, boolean>>({});

  // Step 4 state (hierarchical N -> ... -> 4 -> 2 -> 1 pyramid joining)
  const [rounds, setRounds] = useState<PersistedV2Round[]>([]);
  const [isPairing, setIsPairing] = useState(false);
  const [pairProgress, setPairProgress] = useState<{ stage: string; done: number; total: number } | null>(null);
  const [previewBg, setPreviewBg] = useState<PreviewBgMode>('white');
  const [openCandidatesRound, setOpenCandidatesRound] = useState<number | null>(null);

  // Manual pair selector (works on the latest active pool!)
  const [manualAId, setManualAId] = useState<string>('');
  const [manualBId, setManualBId] = useState<string>('');
  const [manualFlipCheck, setManualFlipCheck] = useState(true);
  const [isManualJoining, setIsManualJoining] = useState(false);
  const [manualPairPreview, setManualPairPreview] = useState<PersistedV2JoinedPair | null>(null);

  const imagesRef = useRef<V2UploadedImage[]>([]);
  imagesRef.current = images;

  // Hydrate V2 workspace locally from IndexedDB on mount
  useEffect(() => {
    let active = true;
    void (async () => {
      const saved = await loadV2WorkspaceState();
      if (!active) return;
      if (saved) {
        const restoredImages: V2UploadedImage[] = saved.images.map((img) => ({
          id: img.id,
          file: img.file,
          previewUrl: URL.createObjectURL(img.file),
          width: img.width,
          height: img.height,
        }));
        setMode(saved.mode);
        setAllowFineSkew(saved.allowFineSkew);
        setImages(restoredImages);
        setOverlays(saved.overlays ?? []);
        setPieces(saved.pieces ?? []);
        setShowBeforeMap(saved.showBeforeMap ?? {});
        setRounds(saved.rounds ?? []);
        const timeStr = new Date(saved.savedAt).toLocaleTimeString([], {
          hour: '2-digit',
          minute: '2-digit',
        });
        setLastSavedText(`Restored (${timeStr})`);
      }
      setHydrated(true);
    })();

    return () => {
      active = false;
      for (const img of imagesRef.current) {
        URL.revokeObjectURL(img.previewUrl);
      }
    };
  }, []);

  // Determine the active node pool feeding the next round
  const latestRound = rounds.length > 0 ? rounds[rounds.length - 1] : null;
  const activePoolNodes: PersistedV2RoundNode[] = latestRound
    ? latestRound.nodes
    : piecesToNodes(pieces);
  const pyramidPlan = computePyramidPlan(pieces.length);
  const finalNode = latestRound && latestRound.nodes.length === 1 ? latestRound.nodes[0] : null;
  const nextRoundNumber = rounds.length + 1;

  // Keep manual dropdowns aligned to the current active pool
  useEffect(() => {
    if (activePoolNodes.length < 2) {
      setManualAId(activePoolNodes[0]?.id ?? '');
      setManualBId('');
      return;
    }
    if (!activePoolNodes.some((n) => n.id === manualAId)) {
      setManualAId(activePoolNodes[0].id);
    }
    if (!activePoolNodes.some((n) => n.id === manualBId) || manualBId === manualAId) {
      const alt = activePoolNodes.find((n) => n.id !== (manualAId || activePoolNodes[0].id));
      setManualBId(alt ? alt.id : '');
    }
  }, [activePoolNodes, manualAId, manualBId]);

  // Debounced auto-save to IndexedDB whenever V2 state changes
  useEffect(() => {
    if (!hydrated) return;
    const timer = window.setTimeout(() => {
      const hasContent =
        images.length > 0 || overlays.length > 0 || pieces.length > 0 || rounds.length > 0;
      if (!hasContent) {
        void clearV2WorkspaceState();
        setLastSavedText(null);
        return;
      }

      const nowIso = new Date().toISOString();
      void saveV2WorkspaceState({
        version: 1,
        savedAt: nowIso,
        mode,
        allowFineSkew,
        images: images.map((img) => ({
          id: img.id,
          file: img.file,
          width: img.width,
          height: img.height,
        })),
        overlays,
        pieces,
        showBeforeMap,
        joinedPairs: rounds.flatMap((r) => r.pairs),
        candidatePairs: latestRound?.candidatePairs ?? [],
        unpairedPieceIds: [],
        rounds,
      }).then((ok) => {
        if (ok) {
          const timeStr = new Date(nowIso).toLocaleTimeString([], {
            hour: '2-digit',
            minute: '2-digit',
          });
          setLastSavedText(`Saved locally (${timeStr})`);
        }
      });
    }, 250);

    return () => window.clearTimeout(timer);
  }, [hydrated, mode, allowFineSkew, images, overlays, pieces, showBeforeMap, rounds, latestRound]);

  function addFiles(fileList: FileList | File[]) {
    const incoming = Array.from(fileList);
    if (incoming.length === 0) return;

    const valid: V2UploadedImage[] = [];
    const rejected: string[] = [];

    for (const file of incoming) {
      const ext = file.name.includes('.') ? file.name.slice(file.name.lastIndexOf('.')).toLowerCase() : '';
      const isImage = file.type.startsWith(ACCEPTED_MIME_PREFIX) || ACCEPTED_EXTENSIONS.has(ext);
      if (!isImage) {
        rejected.push(file.name);
        continue;
      }

      const id = crypto.randomUUID ? crypto.randomUUID() : `${Date.now()}-${Math.random()}`;
      const previewUrl = URL.createObjectURL(file);
      valid.push({ id, file, previewUrl, width: null, height: null });

      const probe = new Image();
      probe.onload = () => {
        setImages((prev) =>
          prev.map((item) =>
            item.id === id ? { ...item, width: probe.naturalWidth, height: probe.naturalHeight } : item,
          ),
        );
      };
      probe.src = previewUrl;
    }

    if (rejected.length > 0) {
      setError(`Skipped unsupported file(s): ${rejected.join(', ')}. Use JPG, PNG, WebP, or TIFF.`);
    } else {
      setError(null);
    }

    if (valid.length > 0) {
      setImages((prev) => [...prev, ...valid]);
    }
  }

  function handleFileChange(e: ChangeEvent<HTMLInputElement>) {
    if (e.target.files) {
      addFiles(e.target.files);
      e.target.value = '';
    }
  }

  function handleDrop(e: DragEvent<HTMLDivElement>) {
    e.preventDefault();
    setIsDragging(false);
    if (e.dataTransfer.files) {
      addFiles(e.dataTransfer.files);
    }
  }

  function removeImage(id: string) {
    setImages((prev) => {
      const target = prev.find((item) => item.id === id);
      if (target) URL.revokeObjectURL(target.previewUrl);
      return prev.filter((item) => item.id !== id);
    });
    setOverlays((prev) => prev.filter((o) => o.sourceImageId !== id));
    setPieces((prev) => prev.filter((p) => p.sourceImageId !== id));
    setRounds([]);
    setManualPairPreview(null);
  }

  function clearAll() {
    for (const img of images) {
      URL.revokeObjectURL(img.previewUrl);
    }
    setImages([]);
    setOverlays([]);
    setPieces([]);
    setShowBeforeMap({});
    setStraightenProgress(null);
    setRounds([]);
    setPairProgress(null);
    setManualPairPreview(null);
    setError(null);
    setLastSavedText(null);
    void clearV2WorkspaceState();
  }

  async function handleFindAndCutPieces() {
    if (images.length === 0 || isDetecting) return;

    setIsDetecting(true);
    setError(null);
    const nextOverlays: PersistedV2Overlay[] = [];
    const nextPieces: PersistedV2Piece[] = [];
    let counter = 1;

    try {
      for (const img of images) {
        const res = await segmentV2Pieces(img.file, mode, 120);
        nextOverlays.push({
          sourceImageId: img.id,
          filename: img.file.name,
          pieceCount: res.pieceCount,
          processingMs: res.processingMs,
          overlayDataUrl: `data:image/png;base64,${res.overlayPngBase64}`,
        });

        for (const p of res.pieces) {
          nextPieces.push({
            ...p,
            id: `${img.id}-p-${p.index}`,
            sourceImageId: img.id,
            sourceFilename: img.file.name,
            pieceNumber: counter++,
            dataUrl: `data:image/png;base64,${p.imagePngBase64}`,
          });
        }
      }

      setOverlays(nextOverlays);
      setPieces(nextPieces);
      setShowBeforeMap({});
      setRounds([]);
      setManualPairPreview(null);
      if (nextPieces.length === 0) {
        setError('No paper pieces were detected. Try switching the mode or uploading a clearer contrast photo.');
      }
    } catch (err) {
      const msg = err instanceof ApiClientError ? err.message : 'Failed to detect and cut pieces.';
      setError(msg);
    } finally {
      setIsDetecting(false);
    }
  }

  function removePiece(id: string) {
    setPieces((prev) => prev.filter((p) => p.id !== id));
    setRounds([]);
    setManualPairPreview(null);
  }

  async function handleStraightenAll() {
    if (pieces.length === 0 || isStraightening) return;
    setIsStraightening(true);
    setError(null);
    setStraightenProgress({ done: 0, total: pieces.length });

    try {
      for (let i = 0; i < pieces.length; i++) {
        const target = pieces[i];
        const res = await straightenV2Piece(
          target.imagePngBase64,
          `v2_piece_${target.pieceNumber}.png`,
          allowFineSkew,
        );

        const oriented: PersistedV2Orientation = {
          angleDeg: res.angleAppliedDeg,
          width: res.width,
          height: res.height,
          imagePngBase64: res.imagePngBase64,
          dataUrl: `data:image/png;base64,${res.imagePngBase64}`,
          confidence: res.confidence,
          method: res.method,
          reason: res.reason,
          detectedText: res.detectedText,
          ruledLineAngleDeg: res.ruledLineAngleDeg,
          dictWordHits: res.dictWordHits,
          needsReview: res.needsReview,
          isManual: false,
          processingMs: res.processingMs,
        };

        setPieces((prev) =>
          prev.map((item) => (item.id === target.id ? { ...item, oriented } : item)),
        );
        setShowBeforeMap((prev) => ({ ...prev, [target.id]: false }));
        setStraightenProgress({ done: i + 1, total: pieces.length });
      }
      // Reset old rounds since piece orientations changed
      setRounds([]);
      setManualPairPreview(null);
    } catch (err) {
      const msg = err instanceof ApiClientError ? err.message : 'Failed to straighten pieces.';
      setError(msg);
    } finally {
      setIsStraightening(false);
    }
  }

  async function handleAutoStraightenOne(piece: PersistedV2Piece) {
    if (busyPieceId || isStraightening) return;
    setBusyPieceId(piece.id);
    setError(null);
    try {
      const res = await straightenV2Piece(
        piece.imagePngBase64,
        `v2_piece_${piece.pieceNumber}.png`,
        allowFineSkew,
      );
      const oriented: PersistedV2Orientation = {
        angleDeg: res.angleAppliedDeg,
        width: res.width,
        height: res.height,
        imagePngBase64: res.imagePngBase64,
        dataUrl: `data:image/png;base64,${res.imagePngBase64}`,
        confidence: res.confidence,
        method: res.method,
        reason: res.reason,
        detectedText: res.detectedText,
        ruledLineAngleDeg: res.ruledLineAngleDeg,
        dictWordHits: res.dictWordHits,
        needsReview: res.needsReview,
        isManual: false,
        processingMs: res.processingMs,
      };
      setPieces((prev) =>
        prev.map((item) => (item.id === piece.id ? { ...item, oriented } : item)),
      );
      setShowBeforeMap((prev) => ({ ...prev, [piece.id]: false }));
      setRounds([]);
    } catch (err) {
      const msg = err instanceof ApiClientError ? err.message : 'Failed to auto-straighten piece.';
      setError(msg);
    } finally {
      setBusyPieceId(null);
    }
  }

  async function handleManualRotate(piece: PersistedV2Piece, deltaDeg: number) {
    if (busyPieceId || isStraightening) return;
    setBusyPieceId(piece.id);
    setError(null);
    try {
      const currentAngle = piece.oriented?.angleDeg ?? 0;
      const nextAngle = wrap180(currentAngle + deltaDeg);
      const res = await rotateV2Piece(piece.imagePngBase64, nextAngle);

      const oriented: PersistedV2Orientation = {
        angleDeg: nextAngle,
        width: res.width,
        height: res.height,
        imagePngBase64: res.imagePngBase64,
        dataUrl: `data:image/png;base64,${res.imagePngBase64}`,
        confidence: piece.oriented?.confidence ?? 1.0,
        method: 'manual',
        reason: `Manually rotated to ${nextAngle > 0 ? '+' : ''}${nextAngle.toFixed(1)}° from original cut.`,
        detectedText: piece.oriented?.detectedText ?? '',
        ruledLineAngleDeg: piece.oriented?.ruledLineAngleDeg ?? null,
        dictWordHits: piece.oriented?.dictWordHits ?? 0,
        needsReview: false,
        isManual: true,
        processingMs: 0,
      };

      setPieces((prev) =>
        prev.map((item) => (item.id === piece.id ? { ...item, oriented } : item)),
      );
      setShowBeforeMap((prev) => ({ ...prev, [piece.id]: false }));
      setRounds([]);
    } catch (err) {
      const msg = err instanceof ApiClientError ? err.message : 'Failed to rotate piece.';
      setError(msg);
    } finally {
      setBusyPieceId(null);
    }
  }

  function handleResetOrientation(pieceId: string) {
    setPieces((prev) =>
      prev.map((item) => (item.id === pieceId ? { ...item, oriented: undefined } : item)),
    );
    setShowBeforeMap((prev) => ({ ...prev, [pieceId]: false }));
    setRounds([]);
  }

  /** Executes a single tournament round: N input nodes -> ceil(N/2) tight zero-gap nodes. */
  async function executeOneRound(
    pool: PersistedV2RoundNode[],
    roundNumber: number,
  ): Promise<PersistedV2Round | null> {
    if (pool.length < 2) return null;

    const totalPairs = (pool.length * (pool.length - 1)) / 2;
    setPairProgress({
      stage: `Round ${roundNumber}: comparing`,
      done: 0,
      total: totalPairs,
    });

    const anyStraightened = pieces.some((p) => p.oriented !== undefined);
    const scored: PersistedV2CandidatePair[] = [];

    let checked = 0;
    for (let i = 0; i < pool.length; i++) {
      for (let j = i + 1; j < pool.length; j++) {
        const a = pool[i];
        const b = pool[j];
        // Only try 180-deg flip when at least one side is still blank/low-confidence
        const allowFlip = Boolean(a.needsReview || b.needsReview);
        const allowFree = roundNumber === 1 && !anyStraightened;

        const res = await joinV2Pair({
          pieceABase64: a.imagePngBase64,
          pieceBBase64: b.imagePngBase64,
          labelA: a.label,
          labelB: b.label,
          allowBFlip180: allowFlip,
          allowFreeRotation: allowFree,
          equalizeExposure: true,
          renderComposite: false,
        });

        scored.push({
          pieceAId: a.id,
          pieceBId: b.id,
          pieceANumber: a.pieceNumbers[0] ?? i + 1,
          pieceBNumber: b.pieceNumbers[0] ?? j + 1,
          matched: res.matched,
          score: res.score,
          confidence: res.confidence,
          bFlipped180: res.bFlipped180,
          reason: res.reason,
        });

        checked += 1;
        setPairProgress({
          stage: `Round ${roundNumber}: comparing`,
          done: checked,
          total: totalPairs,
        });
      }
    }

    scored.sort((x, y) => y.score - x.score);
    const { chosen, unpairedIds } = selectOptimalDisjointPairs(
      pool.map((n) => n.id),
      scored,
    );

    if (chosen.length === 0) {
      throw new Error(`Round ${roundNumber}: could not find any non-overlapping seam between remaining pieces.`);
    }

    const nodeMap = new Map(pool.map((n) => [n.id, n]));
    const pairs: PersistedV2JoinedPair[] = [];
    const outputNodes: PersistedV2RoundNode[] = [];

    setPairProgress({
      stage: `Round ${roundNumber}: sealing joints`,
      done: 0,
      total: chosen.length,
    });

    for (let k = 0; k < chosen.length; k++) {
      const c = chosen[k];
      const a = nodeMap.get(c.pieceAId);
      const b = nodeMap.get(c.pieceBId);
      if (!a || !b) continue;

      const allowFlip = Boolean(a.needsReview || b.needsReview);
      const allowFree = roundNumber === 1 && !anyStraightened;
      const res = await joinV2Pair({
        pieceABase64: a.imagePngBase64,
        pieceBBase64: b.imagePngBase64,
        labelA: a.label,
        labelB: b.label,
        allowBFlip180: allowFlip,
        allowFreeRotation: allowFree,
        equalizeExposure: true,
        renderComposite: true,
      });

      if (res.matched && res.mergedPngBase64) {
        const pairId = `r${roundNumber}__${a.id}__${b.id}`;
        const mergedLabel =
          a.pieceNumbers.length === 1 && b.pieceNumbers.length === 1
            ? `${a.label}+${b.label}`
            : `(${a.label})+(${b.label})`;
        const combinedNums = [...a.pieceNumbers, ...b.pieceNumbers].sort((x, y) => x - y);
        const dataUrl = `data:image/png;base64,${res.mergedPngBase64}`;

        pairs.push({
          id: pairId,
          pieceAId: a.id,
          pieceBId: b.id,
          pieceANumber: a.pieceNumbers[0] ?? 0,
          pieceBNumber: b.pieceNumbers[0] ?? 0,
          score: res.score,
          confidence: res.confidence,
          angleAppliedDeg: res.angleAppliedDeg,
          bFlipped180: res.bFlipped180,
          reason: res.reason,
          metrics: res.metrics,
          width: res.width,
          height: res.height,
          mergedPngBase64: res.mergedPngBase64,
          mergedDataUrl: dataUrl,
          isManual: false,
          processingMs: res.processingMs,
        });

        outputNodes.push({
          id: `node_${pairId}`,
          label: mergedLabel,
          pieceNumbers: combinedNums,
          width: res.width,
          height: res.height,
          imagePngBase64: res.mergedPngBase64,
          dataUrl,
          // Once two pieces merge with a real seam, mark confident unless both were blank
          needsReview: Boolean(a.needsReview && b.needsReview),
          sourcePairId: pairId,
          score: res.score,
          confidence: res.confidence,
          bFlipped180: res.bFlipped180,
          reason: res.reason,
          metrics: res.metrics,
        });
      }

      setPairProgress({
        stage: `Round ${roundNumber}: sealing joints`,
        done: k + 1,
        total: chosen.length,
      });
    }

    const passThroughNodes: PersistedV2RoundNode[] = unpairedIds
      .map((id) => nodeMap.get(id))
      .filter((n): n is PersistedV2RoundNode => Boolean(n))
      .map((n) => ({ ...n, isPassThrough: true }));

    const allNextNodes = [...outputNodes, ...passThroughNodes];

    return {
      roundNumber,
      inputCount: pool.length,
      outputCount: allNextNodes.length,
      isFinal: allNextNodes.length === 1,
      pairs,
      nodes: allNextNodes,
      passThroughNodes,
      candidatePairs: scored,
    };
  }

  async function handleRunNextRound() {
    if (activePoolNodes.length < 2 || isPairing || isStraightening || isManualJoining) return;
    setIsPairing(true);
    setError(null);
    setManualPairPreview(null);
    try {
      const roundRes = await executeOneRound(activePoolNodes, nextRoundNumber);
      if (roundRes) {
        setRounds((prev) => [...prev, roundRes]);
      }
    } catch (err) {
      const msg =
        err instanceof ApiClientError
          ? err.message
          : err instanceof Error
            ? err.message
            : 'Failed to join pieces in this round.';
      setError(msg);
    } finally {
      setIsPairing(false);
      setPairProgress(null);
    }
  }

  async function handleRunAllRounds() {
    if (pieces.length < 2 || isPairing || isStraightening || isManualJoining) return;
    setIsPairing(true);
    setError(null);
    setManualPairPreview(null);
    try {
      // If already finished, restart cleanly from Round 1; otherwise continue from active pool
      const startingFresh = activePoolNodes.length < 2;
      let pool = startingFresh ? piecesToNodes(pieces) : activePoolNodes;
      let roundNum = startingFresh ? 1 : nextRoundNumber;
      const accumulated = startingFresh ? [] : [...rounds];

      if (startingFresh) {
        setRounds([]);
      }

      while (pool.length >= 2) {
        const roundRes = await executeOneRound(pool, roundNum);
        if (!roundRes || roundRes.nodes.length >= pool.length) {
          break;
        }
        accumulated.push(roundRes);
        setRounds([...accumulated]);
        pool = roundRes.nodes;
        roundNum += 1;
      }
    } catch (err) {
      const msg =
        err instanceof ApiClientError
          ? err.message
          : err instanceof Error
            ? err.message
            : 'Failed to complete multi-round joining.';
      setError(msg);
    } finally {
      setIsPairing(false);
      setPairProgress(null);
    }
  }

  function handleResetToRound(keepUpToCount: number) {
    setRounds((prev) => prev.slice(0, keepUpToCount));
    setManualPairPreview(null);
    setError(null);
  }

  async function handleJoinSpecificPair() {
    if (!manualAId || !manualBId || manualAId === manualBId || isManualJoining || isPairing) return;
    const a = activePoolNodes.find((n) => n.id === manualAId);
    const b = activePoolNodes.find((n) => n.id === manualBId);
    if (!a || !b) return;

    setIsManualJoining(true);
    setError(null);
    try {
      const anyStraightened = pieces.some((p) => p.oriented !== undefined);
      const res = await joinV2Pair({
        pieceABase64: a.imagePngBase64,
        pieceBBase64: b.imagePngBase64,
        labelA: a.label,
        labelB: b.label,
        allowBFlip180: manualFlipCheck,
        allowFreeRotation: rounds.length === 0 && !anyStraightened,
        equalizeExposure: true,
        renderComposite: true,
      });

      if (!res.matched || !res.mergedPngBase64) {
        setError(`Could not find a clean joint between ${a.label} and ${b.label}.`);
        return;
      }

      setManualPairPreview({
        id: `manual__${a.id}__${b.id}__${Date.now()}`,
        pieceAId: a.id,
        pieceBId: b.id,
        pieceANumber: a.pieceNumbers[0] ?? 0,
        pieceBNumber: b.pieceNumbers[0] ?? 0,
        score: res.score,
        confidence: res.confidence,
        angleAppliedDeg: res.angleAppliedDeg,
        bFlipped180: res.bFlipped180,
        reason: `${a.label} + ${b.label}: ${res.reason}`,
        metrics: res.metrics,
        width: res.width,
        height: res.height,
        mergedPngBase64: res.mergedPngBase64,
        mergedDataUrl: `data:image/png;base64,${res.mergedPngBase64}`,
        isManual: true,
        processingMs: res.processingMs,
      });
    } catch (err) {
      const msg = err instanceof ApiClientError ? err.message : 'Failed to join selected pair.';
      setError(msg);
    } finally {
      setIsManualJoining(false);
    }
  }

  /** Promotes a previewed manual pair into the active round (replaces those two nodes in-place!). */
  function handleApplyManualPair() {
    if (!manualPairPreview) return;
    const a = activePoolNodes.find((n) => n.id === manualPairPreview.pieceAId);
    const b = activePoolNodes.find((n) => n.id === manualPairPreview.pieceBId);
    if (!a || !b) return;

    const mergedLabel =
      a.pieceNumbers.length === 1 && b.pieceNumbers.length === 1
        ? `${a.label}+${b.label}`
        : `(${a.label})+(${b.label})`;
    const mergedNode: PersistedV2RoundNode = {
      id: `node_${manualPairPreview.id}`,
      label: mergedLabel,
      pieceNumbers: [...a.pieceNumbers, ...b.pieceNumbers].sort((x, y) => x - y),
      width: manualPairPreview.width,
      height: manualPairPreview.height,
      imagePngBase64: manualPairPreview.mergedPngBase64,
      dataUrl: manualPairPreview.mergedDataUrl,
      needsReview: false,
      sourcePairId: manualPairPreview.id,
      score: manualPairPreview.score,
      confidence: manualPairPreview.confidence,
      bFlipped180: manualPairPreview.bFlipped180,
      reason: manualPairPreview.reason,
      metrics: manualPairPreview.metrics,
    };

    const remaining = activePoolNodes.filter((n) => n.id !== a.id && n.id !== b.id);
    const newRound: PersistedV2Round = {
      roundNumber: nextRoundNumber,
      inputCount: activePoolNodes.length,
      outputCount: remaining.length + 1,
      isFinal: remaining.length === 0,
      pairs: [manualPairPreview],
      nodes: [mergedNode, ...remaining.map((n) => ({ ...n, isPassThrough: true }))],
      passThroughNodes: remaining.map((n) => ({ ...n, isPassThrough: true })),
      candidatePairs: [],
    };
    setRounds((prev) => [...prev, newRound]);
    setManualPairPreview(null);
  }

  const straightenedCount = pieces.filter((p) => p.oriented !== undefined).length;
  const reviewCount = pieces.filter((p) => p.oriented?.needsReview).length;

  return (
    <div className="max-w-6xl mx-auto space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div className="flex items-center gap-3">
          <div className="h-10 w-10 rounded-xl bg-emerald-500/15 border border-emerald-400/30 flex items-center justify-center text-emerald-300">
            <FlaskConical className="h-5 w-5" />
          </div>
          <div>
            <div className="flex items-center gap-2">
              <h1 className="text-2xl font-semibold text-slate-100">V2 Workspace</h1>
              <span className="text-[10px] uppercase tracking-wider px-2 py-0.5 rounded bg-emerald-500/15 text-emerald-300 border border-emerald-500/30">
                Custom
              </span>
            </div>
            <p className="text-xs text-slate-400">
              Clean workspace separate from V1 — built step-by-step according to your exact instructions.
            </p>
          </div>
        </div>

        <div className="inline-flex items-center gap-1.5 rounded-full border border-slate-700 bg-slate-900/90 px-3 py-1 text-[11px] text-slate-300">
          <HardDrive className="h-3.5 w-3.5 text-emerald-400" />
          {lastSavedText ?? 'Auto-saves locally (survives reload)'}
        </div>
      </div>

      {/* Step 1: Image Upload */}
      <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-4">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div>
            <h2 className="text-sm font-semibold text-slate-100">Step 1: Upload Image</h2>
            <p className="text-xs text-slate-400">
              Upload one combined image with all pieces, or multiple separate piece images.
            </p>
          </div>
          {images.length > 0 && (
            <button
              type="button"
              onClick={clearAll}
              className="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg border border-rose-500/30 bg-rose-500/10 hover:bg-rose-500/20 text-xs text-rose-200 transition cursor-pointer"
            >
              <Trash2 className="h-3.5 w-3.5" />
              Clear All
            </button>
          )}
        </div>

        <input
          ref={inputRef}
          type="file"
          accept="image/*,.tif,.tiff"
          multiple
          onChange={handleFileChange}
          className="hidden"
        />

        <div
          role="button"
          tabIndex={0}
          onClick={() => inputRef.current?.click()}
          onKeyDown={(e) => {
            if (e.key === 'Enter' || e.key === ' ') {
              e.preventDefault();
              inputRef.current?.click();
            }
          }}
          onDragOver={(e) => {
            e.preventDefault();
            setIsDragging(true);
          }}
          onDragLeave={() => setIsDragging(false)}
          onDrop={handleDrop}
          className={`rounded-xl border-2 border-dashed p-8 text-center transition cursor-pointer ${
            isDragging
              ? 'border-emerald-400 bg-emerald-500/10'
              : 'border-slate-700 bg-slate-950/60 hover:border-slate-500 hover:bg-slate-950/80'
          }`}
        >
          <UploadCloud className="h-8 w-8 mx-auto text-emerald-400 mb-2" />
          <p className="text-sm font-medium text-slate-200">
            Drag &amp; drop image(s) here, or click to select
          </p>
          <p className="text-xs text-slate-400 mt-1">
            Supports JPG, PNG, WebP, TIFF • Single or multiple files
          </p>
        </div>

        {error && (
          <div className="rounded-lg border border-rose-500/30 bg-rose-950/40 px-3 py-2 text-xs text-rose-200">
            {error}
          </div>
        )}
      </div>

      {/* Uploaded Images + Step 2 Action Bar */}
      {images.length > 0 && (
        <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-4">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div className="flex items-center gap-2 text-sm font-semibold text-slate-100">
              <ImageIcon className="h-4 w-4 text-emerald-400" />
              Uploaded Images ({images.length})
            </div>

            <div className="flex flex-wrap items-center gap-2">
              <div className="inline-flex rounded-lg border border-slate-700 bg-slate-950 p-0.5 text-xs">
                <button
                  type="button"
                  onClick={() => setMode('combined')}
                  className={`px-2.5 py-1 rounded-md cursor-pointer transition ${
                    mode === 'combined' ? 'bg-indigo-600 text-white font-medium' : 'text-slate-300'
                  }`}
                >
                  Combined Photo
                </button>
                <button
                  type="button"
                  onClick={() => setMode('individual')}
                  className={`px-2.5 py-1 rounded-md cursor-pointer transition ${
                    mode === 'individual' ? 'bg-indigo-600 text-white font-medium' : 'text-slate-300'
                  }`}
                >
                  1 Piece / Photo
                </button>
              </div>

              <button
                type="button"
                disabled={isDetecting}
                onClick={() => void handleFindAndCutPieces()}
                className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg bg-emerald-600 hover:bg-emerald-500 disabled:opacity-60 text-xs font-semibold text-white transition cursor-pointer"
              >
                {isDetecting ? (
                  <Loader2 className="h-3.5 w-3.5 animate-spin" />
                ) : (
                  <Scissors className="h-3.5 w-3.5" />
                )}
                {isDetecting ? 'Finding & Cutting Pieces...' : 'Find & Cut Pieces'}
              </button>
            </div>
          </div>

          <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 gap-4">
            {images.map((img) => (
              <div
                key={img.id}
                className="relative rounded-lg border border-slate-800 bg-slate-950/80 p-2.5 space-y-2"
              >
                <button
                  type="button"
                  aria-label={`Remove ${img.file.name}`}
                  onClick={() => removeImage(img.id)}
                  className="absolute top-3.5 right-3.5 h-6 w-6 rounded-full bg-slate-900/90 border border-slate-700 hover:bg-rose-600 hover:border-rose-500 text-slate-200 flex items-center justify-center transition cursor-pointer"
                >
                  <X className="h-3.5 w-3.5" />
                </button>
                <div className="h-48 w-full rounded-md bg-slate-900 border border-slate-800 flex items-center justify-center overflow-hidden">
                  <img
                    src={img.previewUrl}
                    alt={img.file.name}
                    className="max-h-full max-w-full object-contain"
                  />
                </div>
                <div className="space-y-0.5 px-0.5">
                  <div className="text-xs font-medium text-slate-100 truncate" title={img.file.name}>
                    {img.file.name}
                  </div>
                  <div className="text-[11px] text-slate-400">
                    {img.width && img.height ? `${img.width}×${img.height} px • ` : ''}
                    {formatBytes(img.file.size)}
                  </div>
                </div>
              </div>
            ))}
          </div>
        </div>
      )}

      {/* Step 2A: Detected Outlines Overlay */}
      {overlays.length > 0 && (
        <div className="rounded-xl border border-slate-800 bg-slate-900/60 p-5 space-y-4">
          <div className="flex items-center justify-between">
            <h2 className="text-sm font-semibold text-slate-100">
              Step 2: Detected Pieces Outline
            </h2>
            <span className="text-xs text-emerald-300 font-medium">
              {pieces.length} piece(s) ready
            </span>
          </div>

          <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
            {overlays.map((ov) => (
              <div
                key={ov.sourceImageId}
                className="rounded-lg border border-slate-800 bg-slate-950/80 p-3 space-y-2"
              >
                <div className="flex items-center justify-between text-xs">
                  <span className="font-medium text-slate-200 truncate">{ov.filename}</span>
                  <span className="text-slate-400 shrink-0">
                    {ov.pieceCount} piece(s) • {ov.processingMs.toFixed(0)} ms
                  </span>
                </div>
                <div className="h-64 w-full rounded-md bg-slate-900 border border-slate-800 flex items-center justify-center overflow-hidden">
                  <img
                    src={ov.overlayDataUrl}
                    alt={`Detected pieces in ${ov.filename}`}
                    className="max-h-full max-w-full object-contain"
                  />
                </div>
              </div>
            ))}
          </div>
        </div>
      )}

      {/* Step 2B + Step 3: Individual Cut Pieces & Meaningful Straightening */}
      {pieces.length > 0 && (
        <div className="rounded-xl border border-emerald-500/30 bg-slate-900/60 p-5 space-y-4">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <div>
              <h2 className="text-sm font-semibold text-slate-100 flex items-center gap-2">
                <Compass className="h-4 w-4 text-emerald-400" />
                Step 3: Cut &amp; Straightened Pieces ({pieces.length})
              </h2>
              <p className="text-xs text-slate-400">
                Uses ruled lines + local OCR + offline English dictionary to turn each piece upright and horizontal.
              </p>
            </div>

            <div className="flex flex-wrap items-center gap-3">
              <label className="inline-flex items-center gap-1.5 text-xs text-slate-300 cursor-pointer select-none">
                <input
                  type="checkbox"
                  checked={allowFineSkew}
                  onChange={(e) => setAllowFineSkew(e.target.checked)}
                  className="rounded border-slate-600 bg-slate-950 text-emerald-500"
                />
                Fine tilt leveling
              </label>

              <button
                type="button"
                disabled={isStraightening}
                onClick={() => void handleStraightenAll()}
                className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 disabled:opacity-60 text-xs font-semibold text-white transition cursor-pointer"
              >
                {isStraightening ? (
                  <Loader2 className="h-3.5 w-3.5 animate-spin" />
                ) : (
                  <Compass className="h-3.5 w-3.5" />
                )}
                {isStraightening && straightenProgress
                  ? `Straightening ${straightenProgress.done}/${straightenProgress.total}...`
                  : straightenedCount > 0
                    ? 'Re-Straighten All Pieces'
                    : 'Auto-Straighten All Pieces'}
              </button>
            </div>
          </div>

          {straightenedCount > 0 && (
            <div className="flex flex-wrap items-center gap-3 rounded-lg border border-slate-800 bg-slate-950/70 px-3 py-2 text-xs">
              <span className="inline-flex items-center gap-1.5 text-emerald-300 font-medium">
                <CheckCircle2 className="h-3.5 w-3.5" />
                {straightenedCount}/{pieces.length} piece(s) oriented
              </span>
              {reviewCount > 0 && (
                <span className="inline-flex items-center gap-1.5 text-amber-300">
                  <AlertTriangle className="h-3.5 w-3.5" />
                  {reviewCount} blank/low-cue piece(s) — quick check with 180° / 90° buttons if needed
                </span>
              )}
            </div>
          )}

          <div className="grid grid-cols-1 sm:grid-cols-2 lg:grid-cols-3 xl:grid-cols-4 gap-4">
            {pieces.map((p) => {
              const oriented = p.oriented;
              const showingBefore = Boolean(showBeforeMap[p.id]);
              const activeDataUrl = oriented && !showingBefore ? oriented.dataUrl : p.dataUrl;
              const activeWidth = oriented && !showingBefore ? oriented.width : p.width;
              const activeHeight = oriented && !showingBefore ? oriented.height : p.height;
              const isBusy = busyPieceId === p.id;

              return (
                <div
                  key={p.id}
                  className={`relative rounded-lg border p-2.5 space-y-2.5 transition ${
                    oriented?.needsReview
                      ? 'border-amber-500/50 bg-slate-950/90'
                      : oriented
                        ? 'border-emerald-500/40 bg-slate-950/90'
                        : 'border-slate-700 bg-slate-950/80'
                  }`}
                >
                  <button
                    type="button"
                    aria-label={`Remove Piece ${p.pieceNumber}`}
                    onClick={() => removePiece(p.id)}
                    className="absolute top-3.5 right-3.5 h-6 w-6 rounded-full bg-slate-900/90 border border-slate-700 hover:bg-rose-600 hover:border-rose-500 text-slate-200 flex items-center justify-center transition cursor-pointer z-10"
                  >
                    <X className="h-3.5 w-3.5" />
                  </button>

                  <div
                    className="relative h-48 w-full rounded-md border border-slate-800 flex items-center justify-center overflow-hidden p-2"
                    style={CHECKERBOARD_STYLE}
                  >
                    {isBusy && (
                      <div className="absolute inset-0 bg-slate-950/60 flex items-center justify-center z-10">
                        <Loader2 className="h-5 w-5 animate-spin text-emerald-400" />
                      </div>
                    )}
                    <img
                      src={activeDataUrl}
                      alt={`Piece #${p.pieceNumber}`}
                      className="max-h-full max-w-full object-contain"
                    />
                    {oriented && (
                      <button
                        type="button"
                        onClick={() =>
                          setShowBeforeMap((prev) => ({ ...prev, [p.id]: !prev[p.id] }))
                        }
                        className="absolute bottom-2 left-2 px-2 py-0.5 rounded bg-slate-900/90 border border-slate-600 text-[10px] font-medium text-slate-200 hover:bg-slate-800 cursor-pointer"
                      >
                        {showingBefore ? 'Showing: Before' : 'Showing: After'}
                      </button>
                    )}
                  </div>

                  <div className="flex items-center justify-between gap-1 px-0.5">
                    <div className="min-w-0">
                      <div className="text-xs font-semibold text-slate-100 flex items-center gap-1.5">
                        Piece #{p.pieceNumber}
                        {oriented && (
                          <span
                            className={`text-[10px] px-1.5 py-0.5 rounded font-mono ${
                              oriented.angleDeg === 0
                                ? 'bg-slate-800 text-slate-300'
                                : 'bg-indigo-500/20 text-indigo-200 border border-indigo-500/30'
                            }`}
                          >
                            {oriented.angleDeg === 0
                              ? '0°'
                              : `${oriented.angleDeg > 0 ? '+' : ''}${oriented.angleDeg.toFixed(1)}°`}
                          </span>
                        )}
                      </div>
                      <div className="text-[10px] text-slate-400">
                        {activeWidth}×{activeHeight} px • {Math.round(p.areaPx).toLocaleString()} px²
                      </div>
                    </div>
                    <a
                      href={activeDataUrl}
                      download={`v2_piece_${p.pieceNumber}${oriented ? '_straight' : ''}.png`}
                      title={`Download Piece #${p.pieceNumber}`}
                      className="inline-flex items-center justify-center h-7 w-7 rounded-md border border-slate-700 bg-slate-900 hover:bg-emerald-600 hover:border-emerald-500 text-slate-200 shrink-0 transition"
                    >
                      <Download className="h-3.5 w-3.5" />
                    </a>
                  </div>

                  <div className="flex flex-wrap items-center gap-1 px-0.5">
                    <span className="text-[10px] px-1.5 py-0.5 rounded bg-slate-800 text-slate-300 border border-slate-700">
                      {p.edgeType}
                    </span>
                    {p.isTouchingSplit && (
                      <span className="text-[10px] px-1.5 py-0.5 rounded bg-amber-500/15 text-amber-200 border border-amber-500/30">
                        split
                      </span>
                    )}
                    {oriented && (
                      <span
                        className={`text-[10px] px-1.5 py-0.5 rounded border ${
                          oriented.needsReview
                            ? 'bg-amber-500/15 text-amber-200 border-amber-500/30'
                            : 'bg-emerald-500/15 text-emerald-200 border-emerald-500/30'
                        }`}
                      >
                        {formatMethodLabel(oriented.method)}
                        {!oriented.isManual ? ` • ${Math.round(oriented.confidence * 100)}%` : ''}
                      </span>
                    )}
                  </div>

                  {oriented && (
                    <div className="rounded-md bg-slate-900/90 border border-slate-800 px-2 py-1.5 space-y-0.5">
                      <p className="text-[10px] text-slate-300 leading-snug" title={oriented.reason}>
                        {oriented.reason}
                      </p>
                      {oriented.detectedText && (
                        <p className="text-[10px] text-emerald-300 font-mono truncate" title={oriented.detectedText}>
                          &ldquo;{oriented.detectedText}&rdquo;
                        </p>
                      )}
                    </div>
                  )}

                  <div className="flex items-center justify-between gap-1 pt-0.5">
                    <div className="inline-flex items-center gap-1">
                      <button
                        type="button"
                        disabled={isBusy || isStraightening}
                        onClick={() => void handleManualRotate(p, 90)}
                        title="Rotate 90° left (CCW)"
                        className="h-7 px-2 rounded border border-slate-700 bg-slate-900 hover:bg-slate-800 text-[10px] text-slate-200 inline-flex items-center gap-1 disabled:opacity-50 cursor-pointer"
                      >
                        <RotateCcw className="h-3 w-3" />
                        90°
                      </button>
                      <button
                        type="button"
                        disabled={isBusy || isStraightening}
                        onClick={() => void handleManualRotate(p, -90)}
                        title="Rotate 90° right (CW)"
                        className="h-7 px-2 rounded border border-slate-700 bg-slate-900 hover:bg-slate-800 text-[10px] text-slate-200 inline-flex items-center gap-1 disabled:opacity-50 cursor-pointer"
                      >
                        <RotateCw className="h-3 w-3" />
                        90°
                      </button>
                      <button
                        type="button"
                        disabled={isBusy || isStraightening}
                        onClick={() => void handleManualRotate(p, 180)}
                        title="Flip upside down (180°)"
                        className="h-7 px-2 rounded border border-slate-700 bg-slate-900 hover:bg-slate-800 text-[10px] text-slate-200 inline-flex items-center gap-1 disabled:opacity-50 cursor-pointer"
                      >
                        <FlipVertical2 className="h-3 w-3" />
                        180°
                      </button>
                    </div>

                    <div className="inline-flex items-center gap-1">
                      <button
                        type="button"
                        disabled={isBusy || isStraightening}
                        onClick={() => void handleAutoStraightenOne(p)}
                        title="Auto-straighten this piece"
                        className="h-7 w-7 rounded border border-indigo-500/40 bg-indigo-500/15 hover:bg-indigo-500/30 text-indigo-200 inline-flex items-center justify-center disabled:opacity-50 cursor-pointer"
                      >
                        <Compass className="h-3.5 w-3.5" />
                      </button>
                      {oriented && (
                        <button
                          type="button"
                          disabled={isBusy || isStraightening}
                          onClick={() => handleResetOrientation(p.id)}
                          title="Reset to original cut"
                          className="h-7 w-7 rounded border border-slate-700 bg-slate-900 hover:bg-slate-800 text-slate-300 inline-flex items-center justify-center disabled:opacity-50 cursor-pointer"
                        >
                          <Undo2 className="h-3.5 w-3.5" />
                        </button>
                      )}
                    </div>
                  </div>
                </div>
              );
            })}
          </div>
        </div>
      )}

      {/* Step 4: Hierarchical Pyramid Joiner (N -> ... -> 4 -> 2 -> 1) with Zero-Gap Sealing */}
      {pieces.length >= 2 && (
        <div className="rounded-xl border border-indigo-500/35 bg-slate-900/60 p-5 space-y-5">
          <div className="flex flex-wrap items-start justify-between gap-3">
            <div className="space-y-1">
              <h2 className="text-sm font-semibold text-slate-100 flex items-center gap-2">
                <Layers className="h-4 w-4 text-indigo-400" />
                Step 4: Zero-Gap Pyramid Join ({pyramidPlan.join(' → ')})
              </h2>
              <p className="text-xs text-slate-400">
                Snug-pulls torn edges closed (0–1 px gap), seals hairline tears, and merges in rounds down to 1 final page.
              </p>

              {/* Pyramid path visualizer */}
              <div className="flex flex-wrap items-center gap-1.5 pt-1 text-[11px]">
                {pyramidPlan.map((count, i) => {
                  const isDone = rounds.length >= i;
                  const isCurrent = rounds.length === i;
                  return (
                    <div key={`${i}-${count}`} className="inline-flex items-center gap-1.5">
                      <span
                        className={`px-2 py-0.5 rounded-full border font-medium ${
                          isCurrent
                            ? 'bg-indigo-500/25 border-indigo-400/60 text-indigo-100'
                            : isDone
                              ? 'bg-emerald-500/15 border-emerald-500/35 text-emerald-200'
                              : 'bg-slate-950 border-slate-700 text-slate-400'
                        }`}
                      >
                        {count === 1 ? 'Final (1)' : i === 0 ? `${count} pieces` : `R${i}: ${count}`}
                      </span>
                      {i < pyramidPlan.length - 1 && (
                        <ArrowRight className="h-3 w-3 text-slate-600" />
                      )}
                    </div>
                  );
                })}
              </div>
            </div>

            <div className="flex flex-wrap items-center gap-2">
              {rounds.length > 0 && (
                <button
                  type="button"
                  disabled={isPairing || isManualJoining}
                  onClick={() => handleResetToRound(0)}
                  className="inline-flex items-center gap-1.5 px-3 py-2 rounded-lg border border-slate-700 bg-slate-950 hover:bg-slate-800 text-xs text-slate-300 disabled:opacity-50 cursor-pointer"
                >
                  <Undo2 className="h-3.5 w-3.5" />
                  Restart Rounds
                </button>
              )}

              {activePoolNodes.length >= 2 && (
                <button
                  type="button"
                  disabled={isPairing || isStraightening || isManualJoining}
                  onClick={() => void handleRunNextRound()}
                  className="inline-flex items-center gap-1.5 px-3.5 py-2 rounded-lg bg-indigo-600 hover:bg-indigo-500 disabled:opacity-60 text-xs font-semibold text-white transition cursor-pointer"
                >
                  {isPairing ? (
                    <Loader2 className="h-3.5 w-3.5 animate-spin" />
                  ) : (
                    <Puzzle className="h-3.5 w-3.5" />
                  )}
                  {`Run Round ${nextRoundNumber} (${activePoolNodes.length} → ${Math.ceil(activePoolNodes.length / 2)})`}
                </button>
              )}

              <button
                type="button"
                disabled={isPairing || isStraightening || isManualJoining}
                onClick={() => void handleRunAllRounds()}
                className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg bg-emerald-600 hover:bg-emerald-500 disabled:opacity-60 text-xs font-semibold text-white transition cursor-pointer"
              >
                {isPairing ? (
                  <Loader2 className="h-3.5 w-3.5 animate-spin" />
                ) : (
                  <Play className="h-3.5 w-3.5" />
                )}
                {isPairing && pairProgress
                  ? `${pairProgress.stage} ${pairProgress.done}/${pairProgress.total}...`
                  : finalNode
                    ? 'Re-Run All Rounds'
                    : 'Auto-Run All (→ 1 Final)'}
              </button>
            </div>
          </div>

          {/* Preview background switcher */}
          <div className="flex flex-wrap items-center justify-between gap-2 text-xs">
            <span className="text-slate-400">
              Preview background (use <strong className="text-slate-200">White</strong> to spot any seam gaps):
            </span>
            <div className="inline-flex rounded-lg border border-slate-700 bg-slate-950 p-0.5 text-[11px]">
              {(['white', 'checker', 'dark'] as PreviewBgMode[]).map((bg) => (
                <button
                  key={bg}
                  type="button"
                  onClick={() => setPreviewBg(bg)}
                  className={`px-2.5 py-1 rounded-md capitalize cursor-pointer transition ${
                    previewBg === bg ? 'bg-indigo-600 text-white font-medium' : 'text-slate-300'
                  }`}
                >
                  {bg}
                </button>
              ))}
            </div>
          </div>

          {/* Manual override pair builder for current active pool */}
          {activePoolNodes.length >= 2 && (
            <div className="flex flex-wrap items-center gap-2 rounded-lg border border-slate-800 bg-slate-950/70 p-3">
              <span className="text-xs font-medium text-slate-300 mr-1">
                Manual pair (Round {nextRoundNumber} pool):
              </span>
              <select
                value={manualAId}
                onChange={(e) => setManualAId(e.target.value)}
                className="rounded-md border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs text-slate-100"
              >
                {activePoolNodes.map((n) => (
                  <option key={n.id} value={n.id}>
                    {n.label}
                  </option>
                ))}
              </select>
              <span className="text-xs text-slate-500">+</span>
              <select
                value={manualBId}
                onChange={(e) => setManualBId(e.target.value)}
                className="rounded-md border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs text-slate-100"
              >
                {activePoolNodes
                  .filter((n) => n.id !== manualAId)
                  .map((n) => (
                    <option key={n.id} value={n.id}>
                      {n.label}
                    </option>
                  ))}
              </select>
              <label className="inline-flex items-center gap-1.5 text-xs text-slate-300 ml-1 cursor-pointer select-none">
                <input
                  type="checkbox"
                  checked={manualFlipCheck}
                  onChange={(e) => setManualFlipCheck(e.target.checked)}
                  className="rounded border-slate-600 bg-slate-950 text-indigo-500"
                />
                Try 180° flip
              </label>
              <button
                type="button"
                disabled={!manualAId || !manualBId || manualAId === manualBId || isManualJoining || isPairing}
                onClick={() => void handleJoinSpecificPair()}
                className="ml-auto inline-flex items-center gap-1.5 px-3 py-1.5 rounded-md bg-indigo-600 hover:bg-indigo-500 disabled:opacity-60 text-xs font-medium text-white transition cursor-pointer"
              >
                {isManualJoining ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Link2 className="h-3.5 w-3.5" />}
                Preview Join
              </button>
            </div>
          )}

          {/* Manual preview card */}
          {manualPairPreview && (
            <div className="rounded-xl border border-indigo-400/50 bg-slate-950/90 p-3.5 space-y-3">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <span className="text-xs font-semibold text-indigo-200">
                  Manual Preview ({Math.round(manualPairPreview.confidence * 100)}% fit • score {manualPairPreview.score.toFixed(0)})
                </span>
                <div className="flex items-center gap-2">
                  <button
                    type="button"
                    onClick={handleApplyManualPair}
                    className="px-3 py-1 rounded bg-emerald-600 hover:bg-emerald-500 text-xs font-semibold text-white cursor-pointer"
                  >
                    Use This Join as Round {nextRoundNumber}
                  </button>
                  <button
                    type="button"
                    onClick={() => setManualPairPreview(null)}
                    className="px-2 py-1 rounded border border-slate-700 text-xs text-slate-300 hover:bg-slate-800 cursor-pointer"
                  >
                    Dismiss
                  </button>
                </div>
              </div>
              <div
                className="h-64 w-full rounded-lg border border-slate-800 flex items-center justify-center overflow-hidden p-2"
                style={getPreviewBgStyle(previewBg)}
              >
                <img
                  src={manualPairPreview.mergedDataUrl}
                  alt="Manual pair preview"
                  className="max-h-full max-w-full object-contain"
                />
              </div>
              <p className="text-[11px] text-slate-300">{manualPairPreview.reason}</p>
            </div>
          )}

          {/* Final reconstructed page hero card */}
          {finalNode && (
            <div className="rounded-xl border-2 border-emerald-500/50 bg-slate-950/95 p-4 space-y-3">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div className="flex items-center gap-2">
                  <Sparkles className="h-5 w-5 text-emerald-400" />
                  <div>
                    <h3 className="text-sm font-semibold text-emerald-200">
                      Final Reconstructed Page ({pieces.length} pieces merged in {rounds.length} round{rounds.length > 1 ? 's' : ''})
                    </h3>
                    <p className="text-[11px] text-slate-400">
                      {finalNode.width}×{finalNode.height} px • {finalNode.confidence !== undefined ? `${Math.round(finalNode.confidence * 100)}% final joint fit` : 'Complete'}
                    </p>
                  </div>
                </div>

                <a
                  href={finalNode.dataUrl}
                  download={`v2_final_reconstructed_${pieces.length}pieces.png`}
                  className="inline-flex items-center gap-1.5 px-4 py-2 rounded-lg bg-emerald-600 hover:bg-emerald-500 text-xs font-semibold text-white transition"
                >
                  <Download className="h-4 w-4" />
                  Download Final PNG
                </a>
              </div>

              <div
                className="min-h-[340px] max-h-[580px] w-full rounded-lg border border-slate-800 flex items-center justify-center overflow-hidden p-3"
                style={getPreviewBgStyle(previewBg)}
              >
                <img
                  src={finalNode.dataUrl}
                  alt="Final reconstructed page"
                  className="max-h-[540px] max-w-full object-contain"
                />
              </div>

              {finalNode.reason && (
                <p className="text-[11px] text-slate-300">{finalNode.reason}</p>
              )}
            </div>
          )}

          {/* Round-by-round results history */}
          {rounds.map((r, rIdx) => {
            const isOpen = openCandidatesRound === r.roundNumber;
            return (
              <div
                key={`round-${r.roundNumber}`}
                className="rounded-xl border border-slate-800 bg-slate-950/60 p-4 space-y-3"
              >
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div className="flex items-center gap-2">
                    <span className="text-xs font-semibold text-slate-100">
                      Round {r.roundNumber}: {r.inputCount} → {r.outputCount} {r.isFinal ? '(Final Image)' : 'chunk(s)'}
                    </span>
                    <span className="text-[10px] px-2 py-0.5 rounded bg-slate-800 text-slate-300 border border-slate-700">
                      {r.pairs.length} joint(s)
                      {r.passThroughNodes.length > 0 ? ` + ${r.passThroughNodes.length} passed through` : ''}
                    </span>
                  </div>

                  <button
                    type="button"
                    disabled={isPairing || isManualJoining}
                    onClick={() => handleResetToRound(rIdx)}
                    className="inline-flex items-center gap-1 px-2.5 py-1 rounded border border-slate-700 bg-slate-900 hover:bg-slate-800 text-[11px] text-slate-300 cursor-pointer"
                  >
                    <Undo2 className="h-3 w-3" />
                    Undo from Round {r.roundNumber}
                  </button>
                </div>

                <div className={`grid grid-cols-1 ${r.nodes.length === 1 ? 'md:grid-cols-1' : 'md:grid-cols-2'} gap-4`}>
                  {r.nodes.map((node) => {
                    const confPct = node.confidence !== undefined ? Math.round(node.confidence * 100) : null;
                    const gapBefore = node.metrics?.gap_before_px;
                    const gapAfter = node.metrics?.gap_after_px;

                    return (
                      <div
                        key={node.id}
                        className={`rounded-lg border p-3 space-y-2 ${
                          node.isPassThrough
                            ? 'border-amber-500/40 bg-amber-950/15'
                            : 'border-slate-700 bg-slate-950/90'
                        }`}
                      >
                        <div className="flex flex-wrap items-center justify-between gap-2">
                          <span className="text-xs font-semibold text-slate-100 truncate">
                            {node.label}
                          </span>
                          <div className="flex items-center gap-1.5">
                            {node.isPassThrough && (
                              <span className="text-[10px] px-2 py-0.5 rounded bg-amber-500/15 border border-amber-500/35 text-amber-200">
                                Passed through
                              </span>
                            )}
                            {confPct !== null && (
                              <span className={`text-[10px] px-2 py-0.5 rounded border font-medium ${getConfBadgeStyle(node.confidence ?? 0)}`}>
                                {confPct}% fit
                              </span>
                            )}
                          </div>
                        </div>

                        <div
                          className="h-60 w-full rounded-md border border-slate-800 flex items-center justify-center overflow-hidden p-2"
                          style={getPreviewBgStyle(previewBg)}
                        >
                          <img
                            src={node.dataUrl}
                            alt={node.label}
                            className="max-h-full max-w-full object-contain"
                          />
                        </div>

                        {node.reason && (
                          <p className="text-[10px] text-slate-300 leading-snug">{node.reason}</p>
                        )}

                        <div className="flex flex-wrap items-center gap-1.5 text-[10px]">
                          <span className="px-1.5 py-0.5 rounded bg-slate-900 border border-slate-700 text-slate-300">
                            {node.width}×{node.height} px
                          </span>
                          {node.score !== undefined && (
                            <span className="px-1.5 py-0.5 rounded bg-slate-900 border border-slate-700 text-slate-300 font-mono">
                              score {node.score.toFixed(0)}
                            </span>
                          )}
                          {gapBefore !== undefined && gapAfter !== undefined && gapBefore > 0 && (
                            <span className="px-1.5 py-0.5 rounded bg-emerald-500/15 border border-emerald-500/30 text-emerald-200">
                              gap {gapBefore.toFixed(1)}→{gapAfter.toFixed(1)}px
                            </span>
                          )}
                          {node.bFlipped180 && (
                            <span className="px-1.5 py-0.5 rounded bg-amber-500/15 border border-amber-500/30 text-amber-200">
                              B flipped 180°
                            </span>
                          )}
                          <a
                            href={node.dataUrl}
                            download={`v2_round${r.roundNumber}_${node.pieceNumbers.join('_')}.png`}
                            className="ml-auto inline-flex items-center gap-1 px-2 py-0.5 rounded bg-emerald-600/20 hover:bg-emerald-600/40 border border-emerald-500/40 text-emerald-200 transition"
                          >
                            <Download className="h-3 w-3" />
                            PNG
                          </a>
                        </div>
                      </div>
                    );
                  })}
                </div>

                {r.candidatePairs.length > 0 && (
                  <div className="space-y-1.5 pt-1">
                    <button
                      type="button"
                      onClick={() => setOpenCandidatesRound(isOpen ? null : r.roundNumber)}
                      className="text-[11px] font-medium text-indigo-300 hover:text-indigo-200 cursor-pointer"
                    >
                      {isOpen ? 'Hide' : 'Show'} Round {r.roundNumber} candidate scores ({r.candidatePairs.length})
                    </button>
                    {isOpen && (
                      <div className="overflow-x-auto rounded-lg border border-slate-800 bg-slate-950/90">
                        <table className="w-full text-left text-[11px]">
                          <thead className="border-b border-slate-800 text-slate-400">
                            <tr>
                              <th className="px-2.5 py-1.5">Pair</th>
                              <th className="px-2.5 py-1.5">Score</th>
                              <th className="px-2.5 py-1.5">Fit</th>
                              <th className="px-2.5 py-1.5">Reason</th>
                            </tr>
                          </thead>
                          <tbody className="divide-y divide-slate-800/70">
                            {r.candidatePairs.slice(0, 10).map((c) => (
                              <tr key={`${c.pieceAId}-${c.pieceBId}`} className="text-slate-200">
                                <td className="px-2.5 py-1.5 whitespace-nowrap font-medium">
                                  #{c.pieceANumber} + #{c.pieceBNumber}
                                </td>
                                <td className="px-2.5 py-1.5 font-mono">{c.matched ? c.score.toFixed(0) : '—'}</td>
                                <td className="px-2.5 py-1.5">{c.matched ? `${Math.round(c.confidence * 100)}%` : 'None'}</td>
                                <td className="px-2.5 py-1.5 text-slate-400 truncate max-w-md" title={c.reason}>
                                  {c.reason}
                                </td>
                              </tr>
                            ))}
                          </tbody>
                        </table>
                      </div>
                    )}
                  </div>
                )}
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
}
