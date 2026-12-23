import { useEffect, useState } from 'react';
import { ChevronLeft, ChevronRight, Film, Pause, Play } from 'lucide-react';
import { fetchAssemblyStepImageUrl, fetchAssemblySteps } from '../services/reconstructionApi';
import type { AssemblyStepFrameDto } from '../types/reconstruction';

interface AssemblyReplayPlayerProps {
  versionId: string;
  initialSteps?: AssemblyStepFrameDto[];
}

const SPEED_OPTIONS = [
  { label: '0.8s', ms: 800 },
  { label: '1.5s', ms: 1500 },
  { label: '2.5s', ms: 2500 },
];

const METRIC_LABELS: Record<string, (v: number) => string> = {
  angle_deg: (v) => `Angle: ${v.toFixed(1)}°`,
  torn_torn_px: (v) => `Torn-rim contact: ${Math.round(v)} px`,
  stroke_hits: (v) => `Stroke hits: ${Math.round(v)}`,
  overlap_px: (v) => `Overlap: ${Math.round(v)} px`,
  score: (v) => `Match score: ${v.toFixed(3)}`,
  cluster_count: (v) => `Clusters: ${Math.round(v)}`,
  fragment_count: (v) => `Fragments: ${Math.round(v)}`,
};

function stageBadgeClass(stage: string): string {
  if (stage === 'clusters_initial') return 'bg-sky-500/20 text-sky-200 border-sky-500/40';
  if (stage === 'final_seamless') return 'bg-emerald-500/20 text-emerald-200 border-emerald-500/40';
  return 'bg-indigo-500/20 text-indigo-200 border-indigo-500/40';
}

export function AssemblyReplayPlayer({ versionId, initialSteps }: AssemblyReplayPlayerProps) {
  const [steps, setSteps] = useState<AssemblyStepFrameDto[]>(initialSteps ?? []);
  const [loadingSteps, setLoadingSteps] = useState<boolean>(false);
  const [imageUrls, setImageUrls] = useState<Record<number, string>>({});
  const [currentIndex, setCurrentIndex] = useState<number>(0);
  const [isPlaying, setIsPlaying] = useState<boolean>(false);
  const [speedMs, setSpeedMs] = useState<number>(1500);

  useEffect(() => {
    setCurrentIndex(0);
    setIsPlaying(false);

    if (initialSteps && initialSteps.length > 0) {
      setSteps(initialSteps);
      return;
    }

    if (!versionId) {
      setSteps([]);
      return;
    }

    let active = true;
    setLoadingSteps(true);
    fetchAssemblySteps(versionId)
      .then((res) => {
        if (active) setSteps(res);
      })
      .catch(() => {
        if (active) setSteps([]);
      })
      .finally(() => {
        if (active) setLoadingSteps(false);
      });

    return () => {
      active = false;
    };
  }, [versionId, initialSteps]);

  useEffect(() => {
    if (!versionId || steps.length === 0) {
      setImageUrls({});
      return;
    }

    let active = true;
    const allocated: string[] = [];

    Promise.all(
      steps.map(async (step) => {
        try {
          const url = await fetchAssemblyStepImageUrl(versionId, step.stepIndex);
          allocated.push(url);
          return [step.stepIndex, url] as const;
        } catch {
          return null;
        }
      }),
    ).then((entries) => {
      if (!active) return;
      const map: Record<number, string> = {};
      for (const entry of entries) {
        if (entry) map[entry[0]] = entry[1];
      }
      setImageUrls(map);
    });

    return () => {
      active = false;
      if (typeof URL.revokeObjectURL === 'function') {
        for (const u of allocated) URL.revokeObjectURL(u);
      }
    };
  }, [versionId, steps]);

  useEffect(() => {
    if (!isPlaying || steps.length <= 1) return;
    const timer = window.setInterval(() => {
      setCurrentIndex((prev) => {
        if (prev + 1 >= steps.length) {
          setIsPlaying(false);
          return prev;
        }
        return prev + 1;
      });
    }, speedMs);

    return () => window.clearInterval(timer);
  }, [isPlaying, speedMs, steps.length]);

  if (loadingSteps) {
    return (
      <div className="rounded-lg border border-slate-800 bg-slate-950 p-6 min-h-80 flex items-center justify-center text-xs text-slate-400">
        Loading assembly replay frames...
      </div>
    );
  }

  if (steps.length === 0) {
    return (
      <div className="rounded-lg border border-slate-800 bg-slate-950 p-6 min-h-80 flex flex-col items-center justify-center gap-2 text-center">
        <Film className="h-6 w-6 text-slate-500" />
        <p className="text-xs text-slate-300 font-medium">No assembly replay frames recorded for this version yet.</p>
        <p className="text-[11px] text-slate-500 max-w-md">
          Run <span className="text-emerald-300">1-Click Auto-Assemble Final Image</span> (or <span className="text-amber-200">Re-segment &amp; Rebuild</span>) from the Upload Workspace to capture step-by-step joining snapshots.
        </p>
      </div>
    );
  }

  const activeStep = steps[Math.min(currentIndex, steps.length - 1)];
  const activeUrl = imageUrls[activeStep.stepIndex];
  const metricEntries = Object.entries(activeStep.metrics ?? {});

  return (
    <div className="rounded-lg border border-indigo-500/30 bg-slate-950 p-4 space-y-3">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex items-center gap-2">
          <span className={`text-[11px] px-2 py-0.5 rounded border font-medium ${stageBadgeClass(activeStep.stage)}`}>
            Step {currentIndex + 1} / {steps.length} • {activeStep.stage.replace(/_/g, ' ')}
          </span>
          <span className="text-xs font-semibold text-slate-100">{activeStep.title}</span>
        </div>

        <div className="flex items-center gap-1.5 text-[11px]">
          <span className="text-slate-400">Speed:</span>
          {SPEED_OPTIONS.map((opt) => (
            <button
              key={opt.ms}
              type="button"
              onClick={() => setSpeedMs(opt.ms)}
              className={`px-2 py-0.5 rounded border cursor-pointer ${
                speedMs === opt.ms
                  ? 'border-indigo-400 bg-indigo-500/20 text-indigo-100'
                  : 'border-slate-700 text-slate-400 hover:text-slate-200'
              }`}
            >
              {opt.label}
            </button>
          ))}
        </div>
      </div>

      <p className="text-[11px] text-slate-400">{activeStep.description}</p>

      <div className="rounded-lg border border-slate-800 bg-slate-900/70 min-h-72 flex items-center justify-center p-2 overflow-hidden">
        {activeUrl ? (
          <img
            src={activeUrl}
            alt={`Assembly step ${currentIndex + 1}: ${activeStep.title}`}
            className="max-h-96 w-auto object-contain rounded"
          />
        ) : (
          <span className="text-xs text-slate-500">Loading snapshot...</span>
        )}
      </div>

      {metricEntries.length > 0 && (
        <div className="flex flex-wrap gap-1.5">
          {metricEntries.map(([key, val]) => (
            <span
              key={key}
              className="px-2 py-0.5 rounded bg-slate-900 border border-slate-700 text-[10px] font-mono text-slate-200"
            >
              {METRIC_LABELS[key] ? METRIC_LABELS[key](val) : `${key}: ${Number.isInteger(val) ? val : val.toFixed(3)}`}
            </span>
          ))}
        </div>
      )}

      <div className="flex flex-wrap items-center justify-between gap-3 pt-1">
        <div className="flex items-center gap-1.5">
          <button
            type="button"
            aria-label="Previous step"
            disabled={currentIndex === 0}
            onClick={() => {
              setIsPlaying(false);
              setCurrentIndex((prev) => Math.max(0, prev - 1));
            }}
            className="inline-flex items-center gap-1 px-2.5 py-1.5 rounded border border-slate-700 bg-slate-900 hover:bg-slate-800 disabled:opacity-40 text-xs text-slate-200 cursor-pointer"
          >
            <ChevronLeft className="h-3.5 w-3.5" /> Back
          </button>

          <button
            type="button"
            aria-label={isPlaying ? 'Pause replay' : 'Play replay'}
            onClick={() => {
              if (!isPlaying && currentIndex >= steps.length - 1) {
                setCurrentIndex(0);
              }
              setIsPlaying((prev) => !prev);
            }}
            className="inline-flex items-center gap-1 px-3 py-1.5 rounded bg-indigo-600 hover:bg-indigo-500 text-xs font-medium text-white cursor-pointer"
          >
            {isPlaying ? <Pause className="h-3.5 w-3.5" /> : <Play className="h-3.5 w-3.5" />}
            {isPlaying ? 'Pause' : 'Play'}
          </button>

          <button
            type="button"
            aria-label="Next step"
            disabled={currentIndex >= steps.length - 1}
            onClick={() => {
              setIsPlaying(false);
              setCurrentIndex((prev) => Math.min(steps.length - 1, prev + 1));
            }}
            className="inline-flex items-center gap-1 px-2.5 py-1.5 rounded border border-slate-700 bg-slate-900 hover:bg-slate-800 disabled:opacity-40 text-xs text-slate-200 cursor-pointer"
          >
            Next <ChevronRight className="h-3.5 w-3.5" />
          </button>
        </div>

        <input
          type="range"
          aria-label="Assembly timeline scrubber"
          min={0}
          max={Math.max(0, steps.length - 1)}
          value={currentIndex}
          onChange={(e) => {
            setIsPlaying(false);
            setCurrentIndex(Number(e.target.value));
          }}
          className="flex-1 min-w-36 accent-indigo-500"
        />
      </div>

      <div className="flex flex-wrap gap-1.5 pt-1">
        {steps.map((s, idx) => (
          <button
            key={s.stepIndex}
            type="button"
            onClick={() => {
              setIsPlaying(false);
              setCurrentIndex(idx);
            }}
            className={`px-2 py-1 rounded text-[10px] border transition cursor-pointer ${
              idx === currentIndex
                ? 'border-indigo-400 bg-indigo-600/30 text-white font-semibold'
                : 'border-slate-800 bg-slate-900 text-slate-400 hover:text-slate-200'
            }`}
          >
            {idx + 1}. {s.title}
          </button>
        ))}
      </div>
    </div>
  );
}
