"""Fast geometric filtering to prune impossible pairs before fine scoring."""

from __future__ import annotations

from dataclasses import dataclass

import numpy as np

from app.feature_extraction.models import BoundaryEdgeSegment
from app.matching.models import FragmentMatchInput, MatchingConfig


@dataclass(frozen=True)
class EdgePairCandidate:
    """Pair of fragment indices and specific boundary segment indices that pass cheap filters."""

    idx_a: int
    idx_b: int
    seg_a: BoundaryEdgeSegment
    seg_b: BoundaryEdgeSegment
    implied_rotation_deg: float
    length_ratio: float


def wrap_angle_deg(angle: float) -> float:
    """Wrap angle cleanly to (-180, 180]."""
    wrapped = ((angle + 180.0) % 360.0) - 180.0
    return 180.0 if wrapped == -180.0 else wrapped


def compute_edge_pair_rotation(seg_a: BoundaryEdgeSegment, seg_b: BoundaryEdgeSegment) -> float:
    """Return rotation (deg) aligning B's segment anti-parallel to A's segment for seam contact."""
    # Opposite traversal vectors meet cleanly face-to-face along a shared seam.
    target_b_tangent = seg_a.tangent_deg + 180.0
    return wrap_angle_deg(target_b_tangent - seg_b.tangent_deg)


def generate_filtered_edge_pairs(
    fragments: list[FragmentMatchInput],
    config: MatchingConfig,
) -> tuple[list[tuple[int, int, list[EdgePairCandidate]]], int]:
    """Generate plausibly compatible fragment pairs using length and rotation indexing.

    Returns ([(idx_a, idx_b, [candidate_edge_pairs...]), ...], filtered_out_count).
    """
    n = len(fragments)
    if n < 2:
        return [], 0

    allowed_peers: set[tuple[int, int]] | None = None
    coarse_filtered = 0
    enable_coarse = getattr(config, "enable_coarse_prefilter", True)
    coarse_min = int(getattr(config, "coarse_prefilter_min_fragments", 80))
    if enable_coarse and n >= coarse_min:
        from app.large_scale.indexing import compute_coarse_candidate_peers

        allowed_peers, _ = compute_coarse_candidate_peers(
            fragments,
            top_peers_per_fragment=int(getattr(config, "coarse_top_peers_per_fragment", 32)),
            max_lab_distance=float(getattr(config, "coarse_max_lab_distance", 68.0)),
            min_edge_length_ratio=config.min_edge_length_ratio,
            min_edge_length_px=config.min_edge_length_px,
        )
        total_pairs = n * (n - 1) // 2
        coarse_filtered = max(0, total_pairs - len(allowed_peers))

    if allowed_peers is not None:
        total_pairs = n * (n - 1) // 2
        coarse_filtered = max(0, total_pairs - len(allowed_peers))
        pair_buckets: dict[tuple[int, int], list[EdgePairCandidate]] = {}
        filtered_out = coarse_filtered
        for a_idx, b_idx in sorted(allowed_peers):
            segs_a = [s for s in fragments[a_idx].edges.segments if s.length_px >= config.min_edge_length_px]
            segs_b = [s for s in fragments[b_idx].edges.segments if s.length_px >= config.min_edge_length_px]
            for s_a in segs_a:
                for s_b in segs_b:
                    length_ratio = min(s_a.length_px, s_b.length_px) / max(s_a.length_px, s_b.length_px, 1e-6)
                    if length_ratio < config.min_edge_length_ratio:
                        filtered_out += 1
                        continue
                    rot_deg = compute_edge_pair_rotation(s_a, s_b)
                    if not config.allow_rotation and abs(rot_deg) > 18.0:
                        filtered_out += 1
                        continue
                    pair_buckets.setdefault((a_idx, b_idx), []).append(
                        EdgePairCandidate(
                            idx_a=a_idx,
                            idx_b=b_idx,
                            seg_a=s_a,
                            seg_b=s_b,
                            implied_rotation_deg=rot_deg,
                            length_ratio=length_ratio,
                        )
                    )
        grouped: list[tuple[int, int, list[EdgePairCandidate]]] = []
        cap = config.max_edge_pairs_per_fragment_pair
        for (a, b), cands in sorted(pair_buckets.items()):
            if len(cands) > cap:
                cands.sort(
                    key=lambda c: (
                        2 if c.seg_a.edge_class == c.seg_b.edge_class == "irregular" else (1 if c.seg_a.edge_class == c.seg_b.edge_class else 0),
                        c.length_ratio,
                    ),
                    reverse=True,
                )
                filtered_out += len(cands) - cap
                cands = cands[:cap]
            grouped.append((a, b, cands))
        return grouped, filtered_out

    # Standard sorted-segment path for small/medium fragment counts
    seg_records: list[tuple[int, BoundaryEdgeSegment]] = []
    for idx, frag in enumerate(fragments):
        for seg in frag.edges.segments:
            if seg.length_px >= config.min_edge_length_px:
                seg_records.append((idx, seg))

    pair_buckets: dict[tuple[int, int], list[EdgePairCandidate]] = {}
    filtered_out = coarse_filtered

    # Sort segments by length so each segment only scans compatible-length peers (O(N * window) instead of blind work).
    seg_records.sort(key=lambda item: item[1].length_px)
    m = len(seg_records)

    for i in range(m):
        idx_1, seg_1 = seg_records[i]
        max_len = seg_1.length_px / max(config.min_edge_length_ratio, 0.1)

        for j in range(i + 1, m):
            idx_2, seg_2 = seg_records[j]
            if seg_2.length_px > max_len:
                # Sorted ascending: remaining j will exceed max_len too.
                if allowed_peers is None:
                    filtered_out += (m - j)
                break

            if idx_1 == idx_2:
                continue

            # Canonicalize undirected fragment pair order so each pair appears cleanly once
            if idx_1 < idx_2:
                a_idx, b_idx = idx_1, idx_2
                s_a, s_b = seg_1, seg_2
            else:
                a_idx, b_idx = idx_2, idx_1
                s_a, s_b = seg_2, seg_1

            if allowed_peers is not None and (a_idx, b_idx) not in allowed_peers:
                continue

            length_ratio = min(s_a.length_px, s_b.length_px) / max(s_a.length_px, s_b.length_px, 1e-6)
            if length_ratio < config.min_edge_length_ratio:
                filtered_out += 1
                continue

            rot_deg = compute_edge_pair_rotation(s_a, s_b)
            if not config.allow_rotation and abs(rot_deg) > 18.0:
                filtered_out += 1
                continue

            pair_buckets.setdefault((a_idx, b_idx), []).append(
                EdgePairCandidate(
                    idx_a=a_idx,
                    idx_b=b_idx,
                    seg_a=s_a,
                    seg_b=s_b,
                    implied_rotation_deg=rot_deg,
                    length_ratio=length_ratio,
                )
            )

    grouped: list[tuple[int, int, list[EdgePairCandidate]]] = []
    cap = config.max_edge_pairs_per_fragment_pair
    for (a, b), cands in sorted(pair_buckets.items()):
        if len(cands) > cap:
            # Prioritize same-class edges (especially irregular-irregular) and closest length ratio
            cands.sort(
                key=lambda c: (
                    2 if c.seg_a.edge_class == c.seg_b.edge_class == "irregular" else (1 if c.seg_a.edge_class == c.seg_b.edge_class else 0),
                    c.length_ratio,
                ),
                reverse=True,
            )
            filtered_out += len(cands) - cap
            cands = cands[:cap]
        grouped.append((a, b, cands))
    return grouped, filtered_out
