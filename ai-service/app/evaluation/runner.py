"""Repeatable evaluation suite measuring segmentation, matching, reconstruction, and performance."""

from __future__ import annotations

import json
import math
import time
import tracemalloc
from pathlib import Path

import numpy as np

from app.enhancement_export.models import ENHANCEMENT_VERSION, EXPORT_VERSION
from app.evaluation.dataset_generator import generate_synthetic_sample
from app.evaluation.models import (
    EVALUATION_VERSION,
    AlgorithmVersionManifest,
    EvaluationSuiteReport,
    MatchingMetricsReport,
    ReconstructionMetricsReport,
    ScenarioBenchmarkResult,
    SegmentationMetricsReport,
    SyntheticDatasetSample,
    WorkerQueueMetricsReport,
)
from app.feature_extraction.models import FEATURE_VERSION
from app.feature_extraction.pipeline import extract_fragment_features
from app.matching.models import MATCHING_VERSION, FragmentMatchInput, MatchingConfig
from app.matching.pipeline import run_pairwise_matching
from app.reconstruction.models import SOLVER_VERSION, SolverCandidateEdge, SolverConfig, SolverFragmentNode
from app.reconstruction.solver import solve_global_layout
from app.rendering.models import RENDERER_VERSION
from app.segmentation.models import SEGMENTATION_VERSION, SegmentationConfig
from app.segmentation.pipeline import segment_working_image


def get_algorithm_manifest() -> AlgorithmVersionManifest:
    """Return tracked algorithm and evaluation versions across the entire pipeline."""
    return AlgorithmVersionManifest(
        evaluation_version=EVALUATION_VERSION,
        segmentation_version=SEGMENTATION_VERSION,
        feature_version=FEATURE_VERSION,
        matching_version=MATCHING_VERSION,
        solver_version=SOLVER_VERSION,
        rendering_version=RENDERER_VERSION,
        enhancement_version=ENHANCEMENT_VERSION,
        export_version=EXPORT_VERSION,
    )


def _box_iou(a: tuple[int, int, int, int], b: tuple[int, int, int, int]) -> float:
    ax0, ay0, aw, ah = a
    bx0, by0, bw, bh = b
    ax1, ay1 = ax0 + aw, ay0 + ah
    bx1, by1 = bx0 + bw, by0 + bh
    ix0, iy0 = max(ax0, bx0), max(ay0, by0)
    ix1, iy1 = min(ax1, bx1), min(ay1, by1)
    if ix1 <= ix0 or iy1 <= iy0:
        return 0.0
    inter = float((ix1 - ix0) * (iy1 - iy0))
    union = float(aw * ah + bw * bh - inter)
    return inter / max(union, 1e-6)


def _canonical_pair(a: str, b: str) -> tuple[str, str]:
    return (a, b) if a <= b else (b, a)


def _wrap_angle_deg(angle: float) -> float:
    w = ((angle + 180.0) % 360.0) - 180.0
    return 180.0 if w == -180.0 else w


def evaluate_segmentation_sample(sample: SyntheticDatasetSample) -> SegmentationMetricsReport:
    """Evaluate segmentation precision, recall, mean IoU, count accuracy, latency, and peak memory."""
    tracemalloc.start()
    t0 = time.perf_counter()
    seg_out = segment_working_image(
        sample.combined_sheet_png_bytes,
        SegmentationConfig(
            upload_type="combined",
            segmentation_mode="combined",
            detect_overlapping_pieces=True,
            minimum_fragment_area=1000,
        ),
    )
    elapsed_ms = round((time.perf_counter() - t0) * 1000.0, 2)
    _, peak_bytes = tracemalloc.get_traced_memory()
    tracemalloc.stop()

    pred_boxes = [
        (f.metadata.bounding_box.x, f.metadata.bounding_box.y, f.metadata.bounding_box.width, f.metadata.bounding_box.height)
        for f in seg_out.fragments
    ]
    truth_boxes = sample.combined_truth_boxes

    # Greedy optimal 1-to-1 IoU assignment between predicted and ground-truth boxes
    pairs: list[tuple[float, int, int]] = []
    for pi, pb in enumerate(pred_boxes):
        for ti, tb in enumerate(truth_boxes):
            iou = _box_iou(pb, tb)
            if iou >= 0.45:
                pairs.append((iou, pi, ti))
    pairs.sort(reverse=True)

    used_p: set[int] = set()
    used_t: set[int] = set()
    matched_ious: list[float] = []
    for iou, pi, ti in pairs:
        if pi in used_p or ti in used_t:
            continue
        used_p.add(pi)
        used_t.add(ti)
        matched_ious.append(iou)

    tp = len(matched_ious)
    prec = tp / max(len(pred_boxes), 1)
    rec = tp / max(len(truth_boxes), 1)
    mean_iou = sum(matched_ious) / len(matched_ious) if matched_ious else 0.0
    count_err = abs(len(pred_boxes) - len(truth_boxes)) / max(len(truth_boxes), 1)
    count_acc = max(0.0, 1.0 - count_err)

    return SegmentationMetricsReport(
        precision=round(prec, 4),
        recall=round(rec, 4),
        mean_iou=round(mean_iou, 4),
        predicted_count=len(pred_boxes),
        truth_count=len(truth_boxes),
        count_accuracy=round(count_acc, 4),
        latency_ms=elapsed_ms,
        peak_memory_mb=round(peak_bytes / (1024 * 1024), 3),
    )


def _kabsch_alignment_error(pred_xy: np.ndarray, truth_xy: np.ndarray) -> float:
    """Compute RMSE (px) after optimal 2D rigid alignment between predicted and truth fragment positions."""
    if len(pred_xy) < 2:
        return 0.0
    pc = pred_xy - pred_xy.mean(axis=0)
    tc = truth_xy - truth_xy.mean(axis=0)
    cov = pc.T @ tc
    u, _, vt = np.linalg.svd(cov)
    rot = vt.T @ u.T
    if np.linalg.det(rot) < 0:
        vt[-1, :] *= -1
        rot = vt.T @ u.T
    aligned = pc @ rot.T
    diffs = np.linalg.norm(aligned - tc, axis=1)
    return float(np.mean(diffs))


def evaluate_sample_end_to_end(
    sample: SyntheticDatasetSample,
    *,
    run_segmentation: bool = True,
    ocr_enabled: bool = False,
    top_k: int = 4,
    matching_config: MatchingConfig | None = None,
    solver_config: SolverConfig | None = None,
) -> ScenarioBenchmarkResult:
    """Evaluate segmentation, feature extraction, matching, and global layout reconstruction on one sample."""
    seg_report = evaluate_segmentation_sample(sample) if run_segmentation else None

    tracemalloc.start()
    t_feat0 = time.perf_counter()
    match_inputs: list[FragmentMatchInput] = []
    solver_nodes: list[SolverFragmentNode] = []
    frag_map = {f.fragment_id: f for f in sample.fragments}

    for f in sample.fragments:
        feat_out = extract_fragment_features(
            fragment_id=f.fragment_id,
            fragment_code=f.fragment_code,
            cutout_png_bytes=f.crop_rgba_png_bytes,
            mask_png_bytes=f.mask_png_bytes,
            ocr_enabled=ocr_enabled,
        )
        rep = feat_out.report
        match_inputs.append(
            FragmentMatchInput(
                fragment_id=f.fragment_id,
                fragment_code=f.fragment_code,
                edge_type=rep.edges.overall_edge_class,
                boundary_polygon=f.local_polygon,
                geometry=rep.geometry,
                edges=rep.edges,
                visual=rep.visual,
                ocr=rep.ocr,
            )
        )
        solver_nodes.append(
            SolverFragmentNode(
                fragment_id=f.fragment_id,
                fragment_code=f.fragment_code,
                width=f.width,
                height=f.height,
                area_px=rep.geometry.area_px,
                boundary_polygon=f.local_polygon,
            )
        )

    feat_ms = round((time.perf_counter() - t_feat0) * 1000.0, 2)

    m_cfg = matching_config or MatchingConfig(
        top_k_per_fragment=top_k,
        max_candidates_total=max(500, len(sample.fragments) * top_k * 2),
        min_score_threshold=0.18,
    )
    t_match0 = time.perf_counter()
    match_res = run_pairwise_matching(match_inputs, config=m_cfg)
    match_ms = round((time.perf_counter() - t_match0) * 1000.0, 2)

    _, match_peak = tracemalloc.get_traced_memory()
    tracemalloc.stop()

    truth_pairs = {_canonical_pair(a, b) for a, b in sample.ground_truth_pairs}
    ranked_pairs = [_canonical_pair(c.fragment_a_id, c.fragment_b_id) for c in match_res.candidates]

    p_at_1 = 1.0 if (ranked_pairs and ranked_pairs[0] in truth_pairs) else 0.0
    # Top-K per fragment recall & precision across returned candidates
    top_slice = ranked_pairs[: max(len(truth_pairs), top_k)]
    hits = sum(1 for p in top_slice if p in truth_pairs)
    p_at_k = hits / max(len(top_slice), 1)
    recall_window = ranked_pairs[: max(top_k, len(truth_pairs) * 2)]
    recall_hits = sum(1 for gt in truth_pairs if gt in recall_window)
    r_at_k = recall_hits / max(len(truth_pairs), 1)

    rr = 0.0
    for r_idx, pair in enumerate(ranked_pairs, start=1):
        if pair in truth_pairs:
            rr = 1.0 / r_idx
            break

    false_join = max(0.0, 1.0 - p_at_k)
    total_match_stage_s = max((feat_ms + match_ms) / 1000.0, 1e-6)

    match_report = MatchingMetricsReport(
        precision_at_1=round(p_at_1, 4),
        precision_at_k=round(p_at_k, 4),
        recall_at_k=round(r_at_k, 4),
        false_join_rate=round(false_join, 4),
        mrr=round(rr, 4),
        pairs_considered=match_res.pairs_considered,
        pairs_filtered_out=match_res.pairs_filtered_out,
        candidates_returned=len(match_res.candidates),
        feature_extraction_ms=feat_ms,
        matching_ms=match_ms,
        throughput_frags_per_sec=round(len(sample.fragments) / total_match_stage_s, 2),
        peak_memory_mb=round(match_peak / (1024 * 1024), 3),
    )

    solver_edges = [
        SolverCandidateEdge(
            match_id=f"m-{i}",
            fragment_a_id=c.fragment_a_id,
            fragment_b_id=c.fragment_b_id,
            score=c.score,
            status="proposed",
            confidence_tier=c.score_breakdown.confidence_tier,
            relative_rotation_deg=c.transform.relative_rotation_deg,
            translation_xy=c.transform.translation_xy,
            anchor_a_xy=c.transform.anchor_a_xy,
            anchor_b_xy=c.transform.anchor_b_xy,
            seam_length_px=c.transform.seam_length_px,
            overlap_penalty_ratio=c.transform.overlap_penalty_ratio,
        )
        for i, c in enumerate(match_res.candidates)
    ]

    tracemalloc.start()
    t_solve0 = time.perf_counter()
    solve_res = solve_global_layout(solver_nodes, solver_edges, config=solver_config or SolverConfig())
    solve_ms = round((time.perf_counter() - t_solve0) * 1000.0, 2)
    _, solve_peak = tracemalloc.get_traced_memory()
    tracemalloc.stop()

    # Compute placement geometric alignment & rotation error over largest connected component
    comp_counts: dict[str, int] = {}
    for p in solve_res.placements:
        comp_counts[p.component_id] = comp_counts.get(p.component_id, 0) + 1
    main_comp = max(comp_counts, key=comp_counts.get) if comp_counts else None

    comp_placements = [p for p in solve_res.placements if p.component_id == main_comp]
    mean_trans_err = 0.0
    mean_rot_err = 0.0
    if len(comp_placements) >= 2:
        pred_pts = np.array([[p.x, p.y] for p in comp_placements], dtype=np.float64)
        truth_pts = np.array(
            [[frag_map[p.fragment_id].true_x, frag_map[p.fragment_id].true_y] for p in comp_placements],
            dtype=np.float64,
        )
        mean_trans_err = _kabsch_alignment_error(pred_pts, truth_pts)
        rot_diffs = [
            abs(_wrap_angle_deg(p.rotation - frag_map[p.fragment_id].applied_crop_rotation_deg))
            for p in comp_placements
        ]
        # Relative variance from dominant global page orientation
        base_rot = rot_diffs[0]
        mean_rot_err = float(np.mean([abs(_wrap_angle_deg(r - base_rot)) for r in rot_diffs]))

    manual_review_cnt = len(solve_res.unplaced_fragments) + sum(1 for p in solve_res.placements if p.needs_review)
    effort_ratio = manual_review_cnt / max(len(sample.fragments), 1)
    placed_ratio = len(solve_res.placements) / max(len(sample.fragments), 1)

    recon_report = ReconstructionMetricsReport(
        placed_count=len(solve_res.placements),
        truth_count=len(sample.fragments),
        placed_ratio=round(placed_ratio, 4),
        manual_review_count=manual_review_cnt,
        manual_correction_effort_ratio=round(effort_ratio, 4),
        mean_translation_error_px=round(mean_trans_err, 2),
        mean_rotation_error_deg=round(mean_rot_err, 2),
        global_consistency_score=solve_res.diagnostics.global_consistency_score,
        solver_ms=solve_ms,
        peak_memory_mb=round(solve_peak / (1024 * 1024), 3),
    )

    seg_ms = seg_report.latency_ms if seg_report else 0.0
    max_mem = max(
        seg_report.peak_memory_mb if seg_report else 0.0,
        match_report.peak_memory_mb,
        recon_report.peak_memory_mb,
    )
    return ScenarioBenchmarkResult(
        sample_id=sample.sample_id,
        name=sample.name,
        fragment_count=len(sample.fragments),
        cut_pattern=sample.cut_pattern,
        content_type=sample.content_type,
        degradation=sample.degradation,
        segmentation=seg_report,
        matching=match_report,
        reconstruction=recon_report,
        total_pipeline_ms=round(seg_ms + feat_ms + match_ms + solve_ms, 2),
        peak_memory_mb=round(max_mem, 3),
    )


def build_default_benchmark_matrix(split_name: str = "phase14_val") -> list[tuple[int, str, str, str, int, bool]]:
    """Return repeatable benchmark matrix: (count, cut, content, degradation, seed, run_seg)."""
    return [
        # Project scale progression (5, 10, 20, 50, 100, 120)
        (5, "straight", "printed", "clean", 101, True),
        (10, "straight", "printed", "clean", 102, True),
        (10, "torn", "mixed", "clean", 103, True),
        (20, "mixed", "printed", "clean", 104, True),
        (50, "mixed", "mixed", "clean", 105, True),
        (100, "straight", "printed", "clean", 106, True),
        (120, "mixed", "printed", "clean", 107, False),
        # Content types coverage
        (10, "torn", "handwriting", "clean", 201, True),
        (10, "straight", "table", "clean", 202, True),
        (10, "torn", "diagram", "clean", 203, True),
        (10, "mixed", "image", "clean", 204, True),
        # Degradation and edge cases
        (10, "torn", "mixed", "rotated", 301, True),
        (10, "mixed", "printed", "shadowed", 302, True),
        (10, "mixed", "printed", "blurred", 303, True),
        (10, "torn", "mixed", "missing", 304, True),
        (10, "straight", "printed", "overlapping", 305, True),
    ]


def run_benchmark_suite(
    split_name: str = "phase14_val",
    *,
    worker_metrics: WorkerQueueMetricsReport | None = None,
    output_json_path: Path | None = None,
) -> EvaluationSuiteReport:
    """Execute the full repeatable Phase 14 dataset evaluation and compile summary metrics."""
    scenarios: list[ScenarioBenchmarkResult] = []
    for count, cut, content, deg, seed, run_seg in build_default_benchmark_matrix(split_name):
        sample = generate_synthetic_sample(
            fragment_count=count,
            cut_pattern=cut,  # type: ignore[arg-type]
            content_type=content,  # type: ignore[arg-type]
            degradation=deg,  # type: ignore[arg-type]
            seed=seed,
            split_name=split_name,
        )
        scenarios.append(evaluate_sample_end_to_end(sample, run_segmentation=run_seg, ocr_enabled=False))

    seg_items = [s.segmentation for s in scenarios if s.segmentation is not None]
    summary = {
        "mean_seg_precision": round(sum(x.precision for x in seg_items) / max(len(seg_items), 1), 4),
        "mean_seg_recall": round(sum(x.recall for x in seg_items) / max(len(seg_items), 1), 4),
        "mean_seg_iou": round(sum(x.mean_iou for x in seg_items) / max(len(seg_items), 1), 4),
        "mean_match_precision_at_k": round(sum(s.matching.precision_at_k for s in scenarios) / len(scenarios), 4),
        "mean_match_recall_at_k": round(sum(s.matching.recall_at_k for s in scenarios) / len(scenarios), 4),
        "mean_false_join_rate": round(sum(s.matching.false_join_rate for s in scenarios) / len(scenarios), 4),
        "mean_placed_ratio": round(sum(s.reconstruction.placed_ratio for s in scenarios) / len(scenarios), 4),
        "max_100plus_pipeline_ms": round(
            max((s.total_pipeline_ms for s in scenarios if s.fragment_count >= 100), default=0.0), 2
        ),
        "max_peak_memory_mb": round(max(s.peak_memory_mb for s in scenarios), 3),
    }

    report = EvaluationSuiteReport(
        algorithm_versions=get_algorithm_manifest(),
        dataset_split=split_name,
        total_scenarios=len(scenarios),
        scenarios=scenarios,
        worker_queue=worker_metrics,
        summary=summary,
    )

    if output_json_path is not None:
        output_json_path.parent.mkdir(parents=True, exist_ok=True)
        output_json_path.write_text(json.dumps(report.model_dump(mode="json"), indent=2), encoding="utf-8")

    return report
