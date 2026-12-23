import Konva from 'konva';
import { useEffect, useRef, useState } from 'react';
import { Group, Image as KonvaImage, Layer, Line, Rect, Stage, Text, Transformer } from 'react-konva';
import { fetchAuthorizedImageBlobUrl } from '../../services/fragmentsApi';
import type { FragmentDetailDto } from '../../types/fragments';
import type { CandidateMatchDto } from '../../types/matching';
import type { CanvasBoundsDto, PlacedFragmentPoseDto } from '../../types/reconstruction';

export interface KonvaCanvasProps {
  placements: PlacedFragmentPoseDto[];
  fragmentsById: Record<string, FragmentDetailDto>;
  matches: CandidateMatchDto[];
  canvasBounds?: CanvasBoundsDto;
  selectedFragmentId: string | null;
  showBoundaries: boolean;
  showConfidence: boolean;
  showCandidateLinks: boolean;
  snapEnabled: boolean;
  stageWidth?: number;
  stageHeight?: number;
  stageScale: number;
  stagePos: { x: number; y: number };
  onStageScaleChange: (scale: number) => void;
  onStagePosChange: (pos: { x: number; y: number }) => void;
  onSelectFragment: (fragmentId: string | null) => void;
  onUpdatePose: (fragmentId: string, next: { x: number; y: number; rotation: number }) => void;
}

function confidenceStrokeColor(pose: PlacedFragmentPoseDto): string {
  if (pose.isLocked) return '#facc15';
  if (pose.confidence >= 0.8) return '#34d399';
  if (pose.confidence >= 0.65) return '#38bdf8';
  return '#fb7185';
}

function snapCoordinate(
  candidateX: number,
  candidateY: number,
  selfId: string,
  selfW: number,
  selfH: number,
  allPlacements: PlacedFragmentPoseDto[],
  fragmentsById: Record<string, FragmentDetailDto>,
): { x: number; y: number } {
  const threshold = 12;
  let x = candidateX;
  let y = candidateY;

  for (const other of allPlacements) {
    if (other.fragmentId === selfId) continue;
    const od = fragmentsById[other.fragmentId];
    const ow = (od?.width ?? 100) * other.scale;
    const oh = (od?.height ?? 100) * other.scale;

    // Snap right edge of self to left edge of other, or left edge of self to right edge of other
    if (Math.abs(x + selfW - other.x) <= threshold) x = other.x - selfW;
    else if (Math.abs(x - (other.x + ow)) <= threshold) x = other.x + ow;
    else if (Math.abs(x - other.x) <= threshold) x = other.x;

    if (Math.abs(y + selfH - other.y) <= threshold) y = other.y - selfH;
    else if (Math.abs(y - (other.y + oh)) <= threshold) y = other.y + oh;
    else if (Math.abs(y - other.y) <= threshold) y = other.y;
  }

  return { x: Math.round(x * 10) / 10, y: Math.round(y * 10) / 10 };
}

function KonvaFragmentItem({
  pose,
  frag,
  isSelected,
  showBoundaries,
  showConfidence,
  snapEnabled,
  allPlacements,
  fragmentsById,
  onSelect,
  onUpdatePose,
}: {
  pose: PlacedFragmentPoseDto;
  frag?: FragmentDetailDto;
  isSelected: boolean;
  showBoundaries: boolean;
  showConfidence: boolean;
  snapEnabled: boolean;
  allPlacements: PlacedFragmentPoseDto[];
  fragmentsById: Record<string, FragmentDetailDto>;
  onSelect: () => void;
  onUpdatePose: (next: { x: number; y: number; rotation: number }) => void;
}) {
  const groupRef = useRef<Konva.Group>(null);
  const trRef = useRef<Konva.Transformer>(null);
  const [loadedImg, setLoadedImg] = useState<HTMLImageElement | null>(null);

  const width = Math.max(40, frag?.width ?? frag?.sourceWidth ?? 120);
  const height = Math.max(40, frag?.height ?? frag?.sourceHeight ?? 120);

  useEffect(() => {
    let active = true;
    let blobUrl: string | null = null;
    fetchAuthorizedImageBlobUrl(`/api/v1/fragments/${pose.fragmentId}/image`)
      .then((url) => {
        blobUrl = url;
        const img = new window.Image();
        img.onload = () => {
          if (active) setLoadedImg(img);
        };
        img.src = url;
      })
      .catch(() => {
        if (active) setLoadedImg(null);
      });

    return () => {
      active = false;
      if (blobUrl && typeof URL.revokeObjectURL === 'function') {
        URL.revokeObjectURL(blobUrl);
      }
    };
  }, [pose.fragmentId]);

  useEffect(() => {
    if (isSelected && !pose.isLocked && trRef.current && groupRef.current) {
      trRef.current.nodes([groupRef.current]);
      trRef.current.getLayer()?.batchDraw();
    }
  }, [isSelected, pose.isLocked]);

  const flatPolygon =
    showBoundaries && frag?.localPolygon && frag.localPolygon.length >= 3
      ? frag.localPolygon.flatMap((pt) => [pt[0], pt[1]])
      : [0, 0, width, 0, width, height, 0, height];

  const strokeColor = isSelected ? '#ffffff' : confidenceStrokeColor(pose);

  return (
    <>
      <Group
        ref={groupRef}
        x={pose.x}
        y={pose.y}
        rotation={pose.rotation}
        scaleX={pose.scale}
        scaleY={pose.scale}
        draggable={!pose.isLocked}
        onClick={(e) => {
          e.cancelBubble = true;
          onSelect();
        }}
        onTap={(e) => {
          e.cancelBubble = true;
          onSelect();
        }}
        onDragEnd={(e) => {
          const rawX = e.target.x();
          const rawY = e.target.y();
          const snapped = snapEnabled
            ? snapCoordinate(rawX, rawY, pose.fragmentId, width, height, allPlacements, fragmentsById)
            : { x: Math.round(rawX * 10) / 10, y: Math.round(rawY * 10) / 10 };
          e.target.x(snapped.x);
          e.target.y(snapped.y);
          onUpdatePose({ x: snapped.x, y: snapped.y, rotation: pose.rotation });
        }}
        onTransformEnd={() => {
          const node = groupRef.current;
          if (!node) return;
          // Preserve aspect ratio & scale strictly; capture rotation & translated top-left
          node.scaleX(pose.scale);
          node.scaleY(pose.scale);
          onUpdatePose({
            x: Math.round(node.x() * 10) / 10,
            y: Math.round(node.y() * 10) / 10,
            rotation: Math.round(node.rotation() * 10) / 10,
          });
        }}
      >
        {loadedImg ? (
          <KonvaImage image={loadedImg} width={width} height={height} />
        ) : (
          <Rect width={width} height={height} fill="#1e293b" opacity={0.85} />
        )}

        {showBoundaries && (
          <Line
            points={flatPolygon}
            closed
            stroke={strokeColor}
            strokeWidth={isSelected ? 2.5 : 1.5}
          />
        )}

        {showConfidence && (
          <>
            <Rect
              x={2}
              y={2}
              width={Math.min(width - 4, 118)}
              height={18}
              fill="rgba(15, 23, 42, 0.82)"
              cornerRadius={3}
            />
            <Text
              x={6}
              y={5}
              text={`${pose.fragmentCode} ${Math.round(pose.confidence * 100)}%${pose.isLocked ? ' L' : ''}`}
              fontSize={10}
              fill="#f8fafc"
              fontFamily="monospace"
            />
          </>
        )}
      </Group>

      {isSelected && !pose.isLocked && (
        <Transformer
          ref={trRef}
          resizeEnabled={false}
          rotateEnabled
          borderStroke="#38bdf8"
          anchorStroke="#38bdf8"
        />
      )}
    </>
  );
}

export function KonvaReconstructionCanvas({
  placements,
  fragmentsById,
  matches,
  canvasBounds,
  selectedFragmentId,
  showBoundaries,
  showConfidence,
  showCandidateLinks,
  snapEnabled,
  stageWidth = 760,
  stageHeight = 520,
  stageScale,
  stagePos,
  onStageScaleChange,
  onStagePosChange,
  onSelectFragment,
  onUpdatePose,
}: KonvaCanvasProps) {
  const placedMap = new Map(placements.map((p) => [p.fragmentId, p]));

  function handleWheel(e: Konva.KonvaEventObject<WheelEvent>) {
    e.evt.preventDefault();
    const stage = e.target.getStage();
    if (!stage) return;
    const pointer = stage.getPointerPosition();
    if (!pointer) return;

    const scaleBy = 1.08;
    const oldScale = stageScale;
    const nextScale = e.evt.deltaY < 0 ? Math.min(4, oldScale * scaleBy) : Math.max(0.15, oldScale / scaleBy);

    const mousePointTo = {
      x: (pointer.x - stagePos.x) / oldScale,
      y: (pointer.y - stagePos.y) / oldScale,
    };
    onStageScaleChange(nextScale);
    onStagePosChange({
      x: pointer.x - mousePointTo.x * nextScale,
      y: pointer.y - mousePointTo.y * nextScale,
    });
  }

  return (
    <Stage
      width={stageWidth}
      height={stageHeight}
      scaleX={stageScale}
      scaleY={stageScale}
      x={stagePos.x}
      y={stagePos.y}
      draggable
      onDragEnd={(e) => {
        if (e.target === e.target.getStage()) {
          onStagePosChange({ x: e.target.x(), y: e.target.y() });
        }
      }}
      onWheel={handleWheel}
      onMouseDown={(e) => {
        if (e.target === e.target.getStage()) {
          onSelectFragment(null);
        }
      }}
      className="bg-slate-950 rounded-lg border border-slate-800 cursor-grab active:cursor-grabbing"
    >
      <Layer>
        {canvasBounds && (
          <Rect
            x={canvasBounds.minX}
            y={canvasBounds.minY}
            width={Math.max(100, canvasBounds.width)}
            height={Math.max(100, canvasBounds.height)}
            stroke="#334155"
            strokeWidth={2}
            dash={[10, 6]}
          />
        )}

        {placements.map((pose) => (
          <KonvaFragmentItem
            key={pose.fragmentId}
            pose={pose}
            frag={fragmentsById[pose.fragmentId]}
            isSelected={selectedFragmentId === pose.fragmentId}
            showBoundaries={showBoundaries}
            showConfidence={showConfidence}
            snapEnabled={snapEnabled}
            allPlacements={placements}
            fragmentsById={fragmentsById}
            onSelect={() => onSelectFragment(pose.fragmentId)}
            onUpdatePose={(next) => onUpdatePose(pose.fragmentId, next)}
          />
        ))}

        {showCandidateLinks &&
          matches.map((m) => {
            const pa = placedMap.get(m.fragmentAId);
            const pb = placedMap.get(m.fragmentBId);
            if (!pa || !pb) return null;
            const fa = fragmentsById[pa.fragmentId];
            const fb = fragmentsById[pb.fragmentId];
            const ax = pa.x + ((fa?.width ?? 100) * pa.scale) / 2;
            const ay = pa.y + ((fa?.height ?? 100) * pa.scale) / 2;
            const bx = pb.x + ((fb?.width ?? 100) * pb.scale) / 2;
            const by = pb.y + ((fb?.height ?? 100) * pb.scale) / 2;
            const color =
              m.status === 'Accepted' ? '#34d399' : m.status === 'Rejected' ? '#fb7185' : '#818cf8';
            return (
              <Line
                key={m.id}
                points={[ax, ay, bx, by]}
                stroke={color}
                strokeWidth={m.status === 'Accepted' ? 2.5 : 1.5}
                dash={m.status === 'Accepted' ? [] : [6, 4]}
                opacity={0.75}
              />
            );
          })}
      </Layer>
    </Stage>
  );
}
