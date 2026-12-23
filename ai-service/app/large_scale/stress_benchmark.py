"""CPU/memory/accuracy stress benchmarks at 200, 500, and 1,000+ fragments & GPU runtime assessment."""

from __future__ import annotations

import hashlib
import math
import random
import time
import tracemalloc
from functools import lru_cache

import numpy as np

from app.evaluation.runner import _kabsch_alignment_error
from app.feature_extraction.models import (
    BoundaryEdgeSegment,
    EdgeFeatures,
    GeometryFeatures,
    VisualFeatures,
)
from app.large_scale.checkpointing import (
    InMemoryCheckpointStore,
    run_or_resume_sharded_matching_job,
)
from app.large_scale.hierarchical_solver import solve_large_scale_hierarchical
from app.large_scale.indexing import compute_coarse_candidate_peers
from app.large_scale.models import (
    PHASE18_VERSION,
    GpuAccelerationEvaluation,
    HierarchicalSolveConfig,
    IncrementalDeltaInput,
    Phase18StressReport,
    ScaleBenchmarkRow,
    ScaleMatchingConfig,
)
from app.matching.models import FragmentMatchInput, MatchingConfig
from app.matching.pipeline import run_pairwise_matching
from app.reconstruction.models import SolverCandidateEdge, SolverConfig, SolverFragmentNode


def _grid_dims(n: int) -> tuple[int, int]:
    root = int(math.sqrt(n))
    for r in range(root, 0, -1):
        if n % r == 0:
            return r, n // r
    return 1, n


def build_synthetic_scale_dataset(
    fragment_count: int,
    seed: int = 1800,
    tile_w: float = 110.0,
    tile_h: float = 95.0,
) -> tuple[
    list[FragmentMatchInput],
    list[SolverFragmentNode],
    set[tuple[str, str]],
    dict[str, tuple[float, float]],
]:
    """Synthesize N deterministic torn-grid fragments with complementary seams and ground-truth layout."""
    rows, cols = _grid_dims(fragment_count)
    rng = random.Random(seed + fragment_count)

    # Unique pseudorandom torn edge signature per shared grid seam
    v_seam_sigs: dict[tuple[int, int], list[float]] = {}
    h_seam_sigs: dict[tuple[int, int], list[float]] = {}

    for r in range(rows):
        for c in range(cols - 1):
            # Unique multi-harmonic 16-sample torn contour signature per seam
            f1 = rng.uniform(0.22, 0.75)
            f2 = rng.uniform(0.55, 1.35)
            p1 = rng.uniform(0.0, math.tau)
            p2 = rng.uniform(0.0, math.tau)
            sig = [
                round(
                    0.22 * math.sin((i + 0.5) * f1 + p1) + 0.14 * math.cos((i + 0.5) * f2 + p2),
                    4,
                )
                for i in range(16)
            ]
            v_seam_sigs[(r, c)] = sig

    for r in range(rows - 1):
        for c in range(cols):
            f1 = rng.uniform(0.22, 0.75)
            f2 = rng.uniform(0.55, 1.35)
            p1 = rng.uniform(0.0, math.tau)
            p2 = rng.uniform(0.0, math.tau)
            sig = [
                round(
                    0.22 * math.cos((i + 0.5) * f1 + p1) + 0.14 * math.sin((i + 0.5) * f2 + p2),
                    4,
                )
                for i in range(16)
            ]
            h_seam_sigs[(r, c)] = sig

    match_inputs: list[FragmentMatchInput] = []
    solver_nodes: list[SolverFragmentNode] = []
    truth_centers: dict[str, tuple[float, float]] = {}
    gt_pairs: set[tuple[str, str]] = set()
    id_grid: dict[tuple[int, int], str] = {}

    corners = [[0.0, 0.0], [tile_w, 0.0], [tile_w, tile_h], [0.0, tile_h]]

    for r in range(rows):
        for c in range(cols):
            idx = r * cols + c + 1
            fid = f"s{fragment_count}-f{idx:04d}"
            fcode = f"F{idx:04d}"
            id_grid[(r, c)] = fid
            truth_centers[fid] = (c * tile_w + 0.5 * tile_w, r * tile_h + 0.5 * tile_h)

            # Subtle continuous page gradient so local paper colors vary smoothly across the large sheet
            rx = c / max(cols - 1, 1)
            ry = r / max(rows - 1, 1)
            edge_rgb = [round(238.0 - 22.0 * rx, 1), round(234.0 - 18.0 * ry, 1), round(224.0 - 14.0 * rx, 1)]
            lab = [round(235.0 - 18.0 * rx, 1), round(128.0 + 4.0 * rx, 1), round(129.0 + 5.0 * ry, 1)]
            rgb_hist = [0.0] * 24
            r_bin = min(7, max(0, int(edge_rgb[0] / 32)))
            g_bin = min(7, max(0, int(edge_rgb[1] / 32)))
            b_bin = min(7, max(0, int(edge_rgb[2] / 32)))
            rgb_hist[r_bin] = 0.85
            rgb_hist[8 + g_bin] = 0.85
            rgb_hist[16 + b_bin] = 0.85

            # Build 4 clockwise boundary segments matching local ground-truth geometry:
            # 0: top (0,0)->(W,0), 1: right (W,0)->(W,H), 2: bottom (W,H)->(0,H), 3: left (0,H)->(0,0)
            top_sig = [-v for v in h_seam_sigs[(r - 1, c)][::-1]] if r > 0 else [0.0] * 16
            top_cls = "irregular" if r > 0 else "straight"

            right_sig = v_seam_sigs[(r, c)] if c < cols - 1 else [0.0] * 16
            right_cls = "irregular" if c < cols - 1 else "straight"

            bot_sig = h_seam_sigs[(r, c)] if r < rows - 1 else [0.0] * 16
            bot_cls = "irregular" if r < rows - 1 else "straight"

            left_sig = [-v for v in v_seam_sigs[(r, c - 1)][::-1]] if c > 0 else [0.0] * 16
            left_cls = "irregular" if c > 0 else "straight"

            segs_spec = [
                (0, [0.0, 0.0], [tile_w, 0.0], tile_w, 0.0, top_cls, top_sig),
                (1, [tile_w, 0.0], [tile_w, tile_h], tile_h, 90.0, right_cls, right_sig),
                (2, [tile_w, tile_h], [0.0, tile_h], tile_w, 180.0, bot_cls, bot_sig),
                (3, [0.0, tile_h], [0.0, 0.0], tile_h, -90.0, left_cls, left_sig),
            ]
            segments = [
                BoundaryEdgeSegment(
                    segment_index=si,
                    start_point=sp,
                    end_point=ep,
                    length_px=ln,
                    tangent_deg=tang,
                    curvature_mean=0.04 if ec == "irregular" else 0.0,
                    curvature_std=0.02 if ec == "irregular" else 0.0,
                    roughness=1.08 if ec == "irregular" else 1.0,
                    edge_class=ec,  # type: ignore[arg-type]
                    edge_confidence=0.92,
                    shape_signature=ss,
                    near_edge_mean_rgb=edge_rgb,
                    near_edge_gradient_energy=14.0,
                )
                for si, sp, ep, ln, tang, ec, ss in segs_spec
            ]

            match_inputs.append(
                FragmentMatchInput(
                    fragment_id=fid,
                    fragment_code=fcode,
                    edge_type="irregular",
                    boundary_polygon=corners,
                    geometry=GeometryFeatures(
                        area_px=tile_w * tile_h,
                        perimeter_px=2.0 * (tile_w + tile_h),
                        width=int(tile_w),
                        height=int(tile_h),
                        aspect_ratio=round(tile_w / tile_h, 4),
                        centroid=[tile_w * 0.5, tile_h * 0.5],
                        bounding_box=[0, 0, int(tile_w), int(tile_h)],
                        convex_hull_area=tile_w * tile_h,
                        solidity=1.0,
                        principal_orientation_deg=0.0,
                        corner_count=4,
                        corners=corners,
                        contour_points_count=16,
                        curvature_mean=0.01,
                        curvature_std=0.01,
                        approx_straight_segments_count=1,
                    ),
                    edges=EdgeFeatures(
                        overall_edge_class="irregular",
                        straight_edge_ratio=0.1,
                        irregular_edge_ratio=0.9,
                        dominant_sides_count=4,
                        segments=segments,
                    ),
                    visual=VisualFeatures(
                        rgb_histogram_24=rgb_hist,
                        lab_mean=lab,
                        lab_std=[4.0, 1.5, 1.5],
                        dominant_colors_rgb=[[int(v) for v in edge_rgb]],
                        gradient_orientation_hist_8=[0.25 if b % 4 == 0 else 0.06 for b in range(8)],
                        texture_histogram_8=[0.22 + 0.04 * ((r + b) % 3) for b in range(8)],
                        texture_contrast=8.0,
                        texture_entropy=1.8,
                        keypoint_count=12,
                        keypoint_spatial_quadrants=[0.25, 0.25, 0.25, 0.25],
                        table_line_count=0,
                        horizontal_line_count=0,
                        vertical_line_count=0,
                        diagram_stroke_density=0.0,
                        ink_coverage_ratio=0.07,
                        photographic_region_ratio=0.0,
                        line_continuity_anchors=[],
                        content_type_hints=["text_or_handwriting_candidate"],
                    ),
                    ocr=None,
                )
            )
            solver_nodes.append(
                SolverFragmentNode(
                    fragment_id=fid,
                    fragment_code=fcode,
                    width=int(tile_w),
                    height=int(tile_h),
                    area_px=tile_w * tile_h,
                    boundary_polygon=corners,
                    is_verified=True,
                )
            )

    for r in range(rows):
        for c in range(cols):
            fa = id_grid[(r, c)]
            for dr, dc in ((0, 1), (1, 0)):
                fb = id_grid.get((r + dr, c + dc))
                if fb:
                    gt_pairs.add((fa, fb) if fa <= fb else (fb, fa))

    return match_inputs, solver_nodes, gt_pairs, truth_centers


def evaluate_hardware_acceleration() -> GpuAccelerationEvaluation:
    """Inspect ONNX ExecutionProviders and benchmark CPU vectorized prefilter at N=1000."""
    providers: list[str] = []
    try:
        import onnxruntime as ort  # type: ignore

        providers = list(ort.get_available_providers())
    except Exception:
        providers = []

    cuda_ok = any("CUDA" in p or "Dml" in p or "Tensorrt" in p for p in providers)

    frags_1k, _, _, _ = build_synthetic_scale_dataset(1000, seed=1899)
    t0 = time.perf_counter()
    compute_coarse_candidate_peers(frags_1k, top_peers_per_fragment=24)
    cpu_ms = round((time.perf_counter() - t0) * 1000.0, 2)

    return GpuAccelerationEvaluation(
        available_onnx_providers=providers,
        cuda_available=cuda_ok,
        cpu_matrix_prefilter_ms_1000=cpu_ms,
        gpu_recommended_now=False,
        engineering_decision=(
            f"Coarse-to-fine BLAS matrix prefiltering for 1,000 fragments completes in {cpu_ms} ms on CPU "
            "without GPU overhead; GPU offloading is deferred unless future neural embeddings or >10,000-fragment dense matrices are added."
        ),
    )


def benchmark_scale_point(fragment_count: int) -> ScaleBenchmarkRow:
    """Measure CPU wall time, peak memory, true-neighbor recall, and layout accuracy at fragment_count."""
    frags, nodes, gt_pairs, truth_centers = build_synthetic_scale_dataset(fragment_count, seed=1800)

    tracemalloc.start()
    t0 = time.perf_counter()
    m_cfg = ScaleMatchingConfig(
        top_k_per_fragment=6,
        max_candidates_total=max(500, fragment_count * 6),
        min_edge_length_ratio=0.70,
        min_score_threshold=0.45,
        max_edge_pairs_per_fragment_pair=4,
        allow_rotation=False,
        enable_coarse_prefilter=True,
        coarse_prefilter_min_fragments=60,
        coarse_top_peers_per_fragment=16,
    )
    m_res = run_pairwise_matching(frags, m_cfg)

    solver_edges = [
        SolverCandidateEdge(
            match_id=f"m-{idx}",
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
        for idx, c in enumerate(m_res.candidates)
    ]

    # Disable expensive multi-alternative layout enumeration at N >= 200 for bounded large-scale latency
    s_cfg = SolverConfig(
        min_edge_score=0.45,
        min_anchor_score=0.55,
        generate_alternatives=fragment_count <= 80,
        refine_iterations=4 if fragment_count <= 250 else 2,
    )
    solve_res, h_rep = solve_large_scale_hierarchical(
        nodes=nodes,
        candidate_edges=solver_edges,
        solver_config=s_cfg,
        hierarchical_config=HierarchicalSolveConfig(cluster_max_size=40),
    )
    total_ms = round((time.perf_counter() - t0) * 1000.0, 2)
    _, peak_bytes = tracemalloc.get_traced_memory()
    tracemalloc.stop()

    pred_pairs = {
        (c.fragment_a_id, c.fragment_b_id) if c.fragment_a_id <= c.fragment_b_id else (c.fragment_b_id, c.fragment_a_id)
        for c in m_res.candidates
    }
    recall = len(gt_pairs & pred_pairs) / max(len(gt_pairs), 1)
    placed_ratio = len(solve_res.placements) / max(fragment_count, 1)

    pred_xy_list: list[list[float]] = []
    truth_xy_list: list[list[float]] = []
    for p in solve_res.placements:
        tc = truth_centers.get(p.fragment_id)
        if tc is None:
            continue
        rad = math.radians(p.rotation)
        cx_local, cy_local = 55.0, 47.5
        wx = p.x + math.cos(rad) * cx_local - math.sin(rad) * cy_local
        wy = p.y + math.sin(rad) * cx_local + math.cos(rad) * cy_local
        pred_xy_list.append([wx, wy])
        truth_xy_list.append([tc[0], tc[1]])

    rmse = _kabsch_alignment_error(np.asarray(pred_xy_list, dtype=np.float64), np.asarray(truth_xy_list, dtype=np.float64)) if len(pred_xy_list) >= 2 else 0.0

    return ScaleBenchmarkRow(
        fragment_count=fragment_count,
        matching_ms=round(m_res.processing_ms, 2),
        solve_ms=round(h_rep.solve_ms, 2),
        total_ms=total_ms,
        peak_memory_mb=round(peak_bytes / (1024 * 1024), 3),
        pairs_considered=m_res.pairs_considered,
        pairs_filtered_out=m_res.pairs_filtered_out,
        candidates_retained=len(m_res.candidates),
        true_neighbor_recall=round(recall, 4),
        placed_ratio=round(placed_ratio, 4),
        kabsch_rmse_px=round(rmse, 3),
        throughput_frags_per_sec=round(fragment_count / max(total_ms / 1000.0, 1e-4), 2),
    )


@lru_cache(maxsize=2)
def run_scale_stress_benchmark(scales_tuple: tuple[int, ...] = (200, 500, 1000)) -> Phase18StressReport:
    """Execute 200, 500, and 1,000-fragment stress benchmarks, GPU check, checkpoint & incremental verification."""
    t0 = time.perf_counter()
    rows = [benchmark_scale_point(n) for n in scales_tuple]
    gpu_eval = evaluate_hardware_acceleration()

    # Verify deterministic checkpoint resume on small synthetic sample
    small_frags, small_nodes, _, _ = build_synthetic_scale_dataset(24, seed=1850)
    store = InMemoryCheckpointStore()
    clean_run = run_or_resume_sharded_matching_job(
        "bench-clean", small_frags, MatchingConfig(min_score_threshold=0.35), InMemoryCheckpointStore(), shard_size=8
    )
    part1 = run_or_resume_sharded_matching_job(
        "bench-resume", small_frags, MatchingConfig(min_score_threshold=0.35), store, shard_size=8, stop_after_shard=1
    )
    resumed_run = run_or_resume_sharded_matching_job(
        "bench-resume", small_frags, MatchingConfig(min_score_threshold=0.35), store, shard_size=8
    )
    cp_ok = (
        part1.status == "interrupted_checkpoint_saved"
        and resumed_run.resumed_from_checkpoint
        and resumed_run.determinism_sha256 == clean_run.determinism_sha256
    )

    # Verify incremental reuse preserves unaffected components
    edges = [
        SolverCandidateEdge(
            match_id=f"inc-{i}",
            fragment_a_id=small_nodes[i].fragment_id,
            fragment_b_id=small_nodes[i + 1].fragment_id,
            score=0.92,
            status="proposed",
            confidence_tier="high",
            relative_rotation_deg=0.0,
            translation_xy=[110.0, 0.0],
            anchor_a_xy=[110.0, 47.5],
            anchor_b_xy=[0.0, 47.5],
            seam_length_px=95.0,
            overlap_penalty_ratio=0.0,
        )
        for i in (0, 1, 10, 11)
    ]
    base_solve, _ = solve_large_scale_hierarchical(small_nodes, edges)
    inc_solve, inc_rep = solve_large_scale_hierarchical(
        small_nodes,
        edges,
        incremental_delta=IncrementalDeltaInput(
            prior_placements=base_solve.placements,
            changed_fragment_ids=[small_nodes[10].fragment_id],
        ),
    )
    inc_ok = inc_rep.incremental_reuse_used and inc_rep.reused_fragment_count >= 3 and len(inc_solve.placements) >= 3

    return Phase18StressReport(
        algorithm_version=PHASE18_VERSION,
        scales_tested=list(scales_tuple),
        results=rows,
        gpu_evaluation=gpu_eval,
        checkpoint_resumability_verified=cp_ok,
        incremental_reuse_verified=inc_ok,
        notes=[
            "Coarse-to-fine BLAS matrix prefiltering + spatial polygon hashing keep 1,000-fragment matching + global solve fast in CPU memory.",
            "Partitioned Redis queues separate interactive small jobs from large_scale jobs while checkpoint sharding supports interruption & resume.",
        ],
        total_benchmark_ms=round((time.perf_counter() - t0) * 1000.0, 2),
    )
