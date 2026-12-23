"""Relationship graph construction and priority ordering for Phase 10 layout solving."""

from __future__ import annotations

from dataclasses import dataclass

from app.reconstruction.models import SolverCandidateEdge, SolverConfig, SolverFragmentNode
from app.reconstruction.transforms import Pose2D, invert_pose


@dataclass(frozen=True)
class DirectedEdgeStep:
    """Directed SE(2) propagation step from source node u to target node v."""

    edge: GraphEdge
    src_id: str
    dst_id: str
    rel_pose: Pose2D


@dataclass(frozen=True)
class GraphEdge:
    """Validated undirected candidate join with exact forward and reverse SE(2) poses."""

    match_id: str
    a_id: str
    b_id: str
    score: float
    priority: float
    status: str
    confidence_tier: str
    pose_a_from_b: Pose2D
    pose_b_from_a: Pose2D
    anchor_a_xy: tuple[float, float]
    anchor_b_xy: tuple[float, float]
    seam_length_px: float
    overlap_penalty_ratio: float
    relative_rotation_deg: float

    def directed_from(self, src_id: str) -> DirectedEdgeStep:
        """Return propagation transform starting at src_id toward the opposite endpoint."""
        if src_id == self.a_id:
            return DirectedEdgeStep(edge=self, src_id=self.a_id, dst_id=self.b_id, rel_pose=self.pose_a_from_b)
        return DirectedEdgeStep(edge=self, src_id=self.b_id, dst_id=self.a_id, rel_pose=self.pose_b_from_a)


@dataclass
class RelationshipGraph:
    """Undirected candidate graph over fragments with per-node adjacency lists."""

    nodes: dict[str, SolverFragmentNode]
    edges: list[GraphEdge]
    adjacency: dict[str, list[GraphEdge]]
    rejected_edges_ignored: int
    best_score_by_node: dict[str, float]
    all_match_ids_by_node: dict[str, list[str]]


def build_relationship_graph(
    nodes_list: list[SolverFragmentNode],
    edges_list: list[SolverCandidateEdge],
    config: SolverConfig,
    excluded_match_ids: set[str] | None = None,
) -> RelationshipGraph:
    """Filter candidate matches and assemble deterministic adjacency lists."""
    excluded = excluded_match_ids or set()
    nodes = {n.fragment_id: n for n in nodes_list}
    adjacency: dict[str, list[GraphEdge]] = {n.fragment_id: [] for n in nodes_list}
    best_score_by_node: dict[str, float] = {}
    all_match_ids_by_node: dict[str, list[str]] = {n.fragment_id: [] for n in nodes_list}

    valid_edges: list[GraphEdge] = []
    rejected_count = 0

    for raw in edges_list:
        if raw.fragment_a_id == raw.fragment_b_id:
            continue
        if raw.fragment_a_id not in nodes or raw.fragment_b_id not in nodes:
            continue

        all_match_ids_by_node[raw.fragment_a_id].append(raw.match_id)
        all_match_ids_by_node[raw.fragment_b_id].append(raw.match_id)

        if raw.status == "rejected":
            rejected_count += 1
            continue

        if raw.match_id in excluded:
            continue

        if raw.overlap_penalty_ratio > config.max_pair_overlap_ratio and raw.status != "accepted":
            continue

        if raw.score < config.min_edge_score and raw.status != "accepted":
            continue

        for fid in (raw.fragment_a_id, raw.fragment_b_id):
            best_score_by_node[fid] = max(best_score_by_node.get(fid, 0.0), float(raw.score))

        tx = float(raw.translation_xy[0]) if len(raw.translation_xy) >= 2 else 0.0
        ty = float(raw.translation_xy[1]) if len(raw.translation_xy) >= 2 else 0.0
        pose_ab = Pose2D(x=tx, y=ty, rotation_deg=float(raw.relative_rotation_deg), scale=1.0)
        pose_ba = invert_pose(pose_ab)

        anchor_a = (float(raw.anchor_a_xy[0]), float(raw.anchor_a_xy[1])) if len(raw.anchor_a_xy) >= 2 else (0.0, 0.0)
        anchor_b = (float(raw.anchor_b_xy[0]), float(raw.anchor_b_xy[1])) if len(raw.anchor_b_xy) >= 2 else (0.0, 0.0)

        # User-accepted joins get deterministic priority over proposed ties without bypassing conflict guards.
        status_boost = 0.25 if raw.status == "accepted" else (0.08 if raw.status == "reviewed" else 0.0)
        priority = min(1.25, float(raw.score) + status_boost)

        ge = GraphEdge(
            match_id=raw.match_id,
            a_id=raw.fragment_a_id,
            b_id=raw.fragment_b_id,
            score=float(raw.score),
            priority=priority,
            status=raw.status,
            confidence_tier=raw.confidence_tier,
            pose_a_from_b=pose_ab,
            pose_b_from_a=pose_ba,
            anchor_a_xy=anchor_a,
            anchor_b_xy=anchor_b,
            seam_length_px=float(raw.seam_length_px),
            overlap_penalty_ratio=float(raw.overlap_penalty_ratio),
            relative_rotation_deg=float(raw.relative_rotation_deg),
        )
        valid_edges.append(ge)
        adjacency[ge.a_id].append(ge)
        adjacency[ge.b_id].append(ge)

    valid_edges.sort(key=lambda e: (-e.priority, -e.score, e.match_id))
    for fid in adjacency:
        adjacency[fid].sort(key=lambda e: (-e.priority, -e.score, e.match_id))

    return RelationshipGraph(
        nodes=nodes,
        edges=valid_edges,
        adjacency=adjacency,
        rejected_edges_ignored=rejected_count,
        best_score_by_node=best_score_by_node,
        all_match_ids_by_node=all_match_ids_by_node,
    )
