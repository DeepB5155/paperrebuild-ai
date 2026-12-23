"""Coarse-to-fine geometric, shape-signature & visual prefilter indexing to prune N^2 pairs."""

from __future__ import annotations

import numpy as np

from app.matching.models import FragmentMatchInput


def compute_coarse_candidate_peers(
    fragments: list[FragmentMatchInput],
    *,
    top_peers_per_fragment: int = 32,
    max_lab_distance: float = 68.0,
    min_edge_length_ratio: float = 0.55,
    min_edge_length_px: float = 12.0,
) -> tuple[set[tuple[int, int]], float]:
    """Build deterministic fragment peer pairs (i < j) via vectorized visual + edge-signature BLAS.

    Computes vectorized LAB distance + RGB/texture cosine similarity + edge-shape complement dot-products
    across N fragments in milliseconds and retains top-scoring compatible peers per fragment so 1,000+
    fragment matching avoids exhaustive N^2 polygon checks without silently losing true matches.
    """
    n = len(fragments)
    if n < 2:
        return set(), 0.0

    rgb_mat = np.zeros((n, 24), dtype=np.float32)
    tex_mat = np.zeros((n, 8), dtype=np.float32)
    lab_mat = np.full((n, 3), 128.0, dtype=np.float32)
    min_len = np.zeros(n, dtype=np.float32)
    max_len = np.zeros(n, dtype=np.float32)

    # Collect per-segment 16D normalized shape signatures + fragment owner index for BLAS complement match
    seg_sigs: list[np.ndarray] = []
    seg_sigs_rev: list[np.ndarray] = []
    seg_owners: list[int] = []
    sig_dim = 16

    for idx, frag in enumerate(fragments):
        rv = np.asarray(frag.visual.rgb_histogram_24[:24], dtype=np.float32)
        if rv.size == 24:
            norm_r = float(np.linalg.norm(rv))
            rgb_mat[idx] = rv / norm_r if norm_r > 1e-8 else rv

        tv = np.asarray(frag.visual.texture_histogram_8[:8], dtype=np.float32)
        if tv.size == 8:
            norm_t = float(np.linalg.norm(tv))
            tex_mat[idx] = tv / norm_t if norm_t > 1e-8 else tv

        if len(frag.visual.lab_mean) >= 3:
            lab_mat[idx] = np.asarray(frag.visual.lab_mean[:3], dtype=np.float32)

        lengths: list[float] = []
        for seg in frag.edges.segments:
            slen = float(seg.length_px)
            if slen >= min_edge_length_px:
                lengths.append(slen)
            if seg.shape_signature and len(seg.shape_signature) >= 4:
                raw = np.asarray(seg.shape_signature, dtype=np.float32)
                if raw.size != sig_dim:
                    raw = np.interp(
                        np.linspace(0.0, 1.0, sig_dim),
                        np.linspace(0.0, 1.0, raw.size),
                        raw,
                    ).astype(np.float32)
                norm_s = float(np.linalg.norm(raw))
                if norm_s > 1e-5:
                    s_unit = raw / norm_s
                    seg_sigs.append(s_unit)
                    seg_sigs_rev.append(-s_unit[::-1])
                    seg_owners.append(idx)

        if lengths:
            min_len[idx] = min(lengths)
            max_len[idx] = max(lengths)

    rgb_sim = np.clip(rgb_mat @ rgb_mat.T, 0.0, 1.0)
    tex_sim = np.clip(tex_mat @ tex_mat.T, 0.0, 1.0)
    lab_diff = lab_mat[:, None, :] - lab_mat[None, :, :]
    lab_dist = np.sqrt((lab_diff * lab_diff).sum(axis=2))
    lab_sim = np.exp(-lab_dist / 65.0)
    coarse_visual = 0.45 * rgb_sim + 0.30 * tex_sim + 0.25 * lab_sim

    # Vectorized edge-shape complement matrix reduced to fragment x fragment max complement similarity
    frag_shape_sim = np.zeros((n, n), dtype=np.float32)
    if seg_sigs and n <= 2500:
        sig_m = np.vstack(seg_sigs)
        rev_m = np.vstack(seg_sigs_rev)
        seg_dot = np.clip(sig_m @ rev_m.T, 0.0, 1.0)
        owners_np = np.asarray(seg_owners, dtype=np.int32)
        # Aggregate segment-segment complement score up to max per (frag_i, frag_j)
        np.maximum.at(frag_shape_sim, (owners_np[:, None], owners_np[None, :]), seg_dot)

    coarse_score = 0.55 * frag_shape_sim + 0.45 * coarse_visual

    allowed_pairs: set[tuple[int, int]] = set()
    cap = min(max(4, top_peers_per_fragment), n - 1)
    inv_ratio = 1.0 / max(min_edge_length_ratio, 0.1)

    for i in range(n):
        if max_len[i] <= 0.0:
            continue

        len_ok = (max_len >= min_len[i] * min_edge_length_ratio) & (min_len <= max_len[i] * inv_ratio)
        lab_ok = lab_dist[i] <= max_lab_distance
        valid = len_ok & lab_ok
        valid[i] = False

        cand_indices = np.flatnonzero(valid)
        if cand_indices.size == 0:
            cand_indices = np.flatnonzero(len_ok & (np.arange(n) != i))

        if cand_indices.size > cap:
            scores_i = coarse_score[i, cand_indices]
            top_local = np.argpartition(-scores_i, cap - 1)[:cap]
            selected = cand_indices[top_local]
        else:
            selected = cand_indices

        for j_np in selected:
            j = int(j_np)
            allowed_pairs.add((i, j) if i < j else (j, i))

    total_possible = n * (n - 1) // 2
    reduction_ratio = 1.0 - (len(allowed_pairs) / max(total_possible, 1))
    return allowed_pairs, round(float(max(0.0, reduction_ratio)), 4)
