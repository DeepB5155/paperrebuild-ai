"""Rigid SE(2) Disjoint Set Union (Union-Find) for arbitrary-N fragment cluster merging."""

from __future__ import annotations

import math
from dataclasses import dataclass, field

from shapely.geometry import Polygon

from app.reconstruction.graph import GraphEdge
from app.reconstruction.models import ContradictionRecord, LockedPlacementAnchor, SolverConfig, SolverFragmentNode
from app.reconstruction.transforms import (
    Pose2D,
    angle_diff_deg,
    compose_pose,
    invert_pose,
    polygon_overlap_ratio,
    transform_point,
    world_shapely_polygon,
    wrap_angle_deg,
)


def _check_anchor_occupied(
    used_anchors: dict[str, list[tuple[float, float]]],
    nid: str,
    anchor: tuple[float, float],
    seam_len: float,
) -> bool:
    min_sep = min(40.0, max(8.0, 0.25 * seam_len))
    for ux, uy in used_anchors.get(nid, []):
        if math.hypot(ux - anchor[0], uy - anchor[1]) <= min_sep:
            return True
    return False


def _seam_residual(pose_a: Pose2D, pose_b: Pose2D, edge: GraphEdge) -> tuple[float, float]:
    ga = transform_point(pose_a, edge.anchor_a_xy)
    gb = transform_point(pose_b, edge.anchor_b_xy)
    gap_px = math.hypot(ga[0] - gb[0], ga[1] - gb[1])
    rot_err = abs(angle_diff_deg(pose_b.rotation_deg - pose_a.rotation_deg, edge.relative_rotation_deg))
    return gap_px, rot_err


@dataclass
class RigidDSU:
    """Union-Find tracking rigid relative poses of fragment components with cloneable beam state.

    Invariant:
      - Every node added to `active_nodes` has a `parent[u]`, and `pose_from_root[u]` stores the
        rigid transform mapping node u's local coordinates into its component root's frame.
      - If a component contains a locked manual anchor, that root is marked in `locked_roots` and
        always stays fixed in world coordinates (`root_world_pose[r]`).
    """

    nodes_map: dict[str, SolverFragmentNode]
    parent: dict[str, str] = field(default_factory=dict)
    members: dict[str, list[str]] = field(default_factory=dict)
    pose_from_root: dict[str, Pose2D] = field(default_factory=dict)
    locked_ids: set[str] = field(default_factory=set)
    locked_roots: set[str] = field(default_factory=set)
    locked_world_pose: dict[str, Pose2D] = field(default_factory=dict)
    active_edges: list[GraphEdge] = field(default_factory=list)
    active_match_ids: set[str] = field(default_factory=set)
    used_anchors: dict[str, list[tuple[float, float]]] = field(default_factory=dict)
    node_confidence: dict[str, float] = field(default_factory=dict)
    contradictions: list[ContradictionRecord] = field(default_factory=list)
    unplaced_reasons: dict[str, str] = field(default_factory=dict)
    _poly_cache: dict[tuple[str, float, float, float], Polygon | None] = field(default_factory=dict)

    def clone(self) -> RigidDSU:
        """Create a fast independent copy suitable for beam search branching."""
        return RigidDSU(
            nodes_map=self.nodes_map,
            parent=dict(self.parent),
            members={k: list(v) for k, v in self.members.items()},
            pose_from_root=dict(self.pose_from_root),
            locked_ids=set(self.locked_ids),
            locked_roots=set(self.locked_roots),
            locked_world_pose=dict(self.locked_world_pose),
            active_edges=list(self.active_edges),
            active_match_ids=set(self.active_match_ids),
            used_anchors={k: list(v) for k, v in self.used_anchors.items()},
            node_confidence=dict(self.node_confidence),
            contradictions=list(self.contradictions),
            unplaced_reasons=dict(self.unplaced_reasons),
            _poly_cache=self._poly_cache,
        )

    def _get_poly(self, nid: str, pose: Pose2D) -> Polygon | None:
        key = (nid, round(pose.x, 1), round(pose.y, 1), round(pose.rotation_deg, 1))
        if key not in self._poly_cache:
            self._poly_cache[key] = world_shapely_polygon(self.nodes_map[nid], pose)
        return self._poly_cache[key]

    def ensure_node(self, nid: str) -> str:
        """Ensure node exists as at least a singleton component and return its current root."""
        if nid not in self.parent:
            self.parent[nid] = nid
            self.members[nid] = [nid]
            self.pose_from_root[nid] = Pose2D(0.0, 0.0, 0.0, 1.0)
        return self.find(nid)

    def find(self, nid: str) -> str:
        root = nid
        while self.parent[root] != root:
            root = self.parent[root]
        curr = nid
        while self.parent[curr] != root:
            nxt = self.parent[curr]
            self.parent[curr] = root
            curr = nxt
        return root

    def seed_locked_anchors(self, anchors: list[LockedPlacementAnchor], config: SolverConfig) -> None:
        """Insert locked manual anchors first in fixed world coordinates."""
        placed_polys: list[tuple[str, Polygon | None]] = []
        for anchor in anchors:
            fid = anchor.fragment_id
            if fid not in self.nodes_map or fid in self.locked_ids:
                continue
            pose = Pose2D(
                x=float(anchor.x),
                y=float(anchor.y),
                rotation_deg=wrap_angle_deg(float(anchor.rotation)),
                scale=float(anchor.scale),
            )
            poly = self._get_poly(fid, pose)
            for other_id, other_poly in placed_polys:
                ov = polygon_overlap_ratio(poly, other_poly)
                if ov > config.max_placement_overlap_ratio:
                    self.contradictions.append(
                        ContradictionRecord(
                            kind="locked_anchor_conflict",
                            severity="error",
                            fragment_ids=[fid, other_id],
                            match_ids=[],
                            overlap_ratio=round(ov, 4),
                            resolution_action="respected_locked_anchors_with_warning",
                            details=(
                                f"Locked anchor {self.nodes_map[fid].fragment_code} overlaps "
                                f"{self.nodes_map[other_id].fragment_code} ({ov:.2%})."
                            ),
                        )
                    )
                    break

            self.parent[fid] = fid
            self.members[fid] = [fid]
            self.pose_from_root[fid] = Pose2D(0.0, 0.0, 0.0, 1.0)
            self.locked_ids.add(fid)
            self.locked_roots.add(fid)
            self.locked_world_pose[fid] = pose
            self.node_confidence[fid] = 1.0
            placed_polys.append((fid, poly))

    def signature(self) -> tuple[str, ...]:
        """Canonical deduplication key independent of edge insertion order."""
        return tuple(sorted(self.active_match_ids))

    def is_joined(self, nid: str) -> bool:
        """Return True if node belongs to a multi-node cluster or is a locked manual anchor."""
        if nid in self.locked_ids:
            return True
        if nid not in self.parent:
            return False
        root = self.find(nid)
        return len(self.members.get(root, ())) >= 2

    def try_merge(self, edge: GraphEdge, config: SolverConfig, record_contradiction: bool = True) -> tuple[bool, str]:
        """Attempt to merge endpoints of `edge`. Returns `(accepted, status_reason)`."""
        if edge.match_id in self.active_match_ids:
            return False, "duplicate_edge"

        ra = self.ensure_node(edge.a_id)
        rb = self.ensure_node(edge.b_id)

        # Case 1: Cycle edge within an already merged component — validate consistency.
        if ra == rb:
            pa = self.pose_from_root[edge.a_id]
            pb = self.pose_from_root[edge.b_id]
            gap_px, rot_err = _seam_residual(pa, pb, edge)
            if gap_px <= config.max_cycle_translation_error_px and rot_err <= config.max_cycle_rotation_error_deg:
                self.active_edges.append(edge)
                self.active_match_ids.add(edge.match_id)
                return True, "cycle_closed"
            if record_contradiction:
                both_locked = edge.a_id in self.locked_ids and edge.b_id in self.locked_ids
                kind = "locked_anchor_conflict" if both_locked else "cycle_closure_mismatch"
                self.contradictions.append(
                    ContradictionRecord(
                        kind=kind,
                        severity="error" if edge.status == "accepted" else "warning",
                        fragment_ids=[edge.a_id, edge.b_id],
                        match_ids=[edge.match_id],
                        translation_error_px=round(gap_px, 2),
                        rotation_error_deg=round(rot_err, 2),
                        resolution_action="ignored_conflicting_cycle_edge",
                        details=(
                            f"Cycle closure exceeded tolerance ({gap_px:.1f}px gap, {rot_err:.1f} deg rot) "
                            f"on edge {edge.match_id}."
                        ),
                    )
                )
            return False, "cycle_mismatch"

        # Case 2: Both components contain locked anchors — edge must agree with fixed world poses.
        a_locked = ra in self.locked_roots
        b_locked = rb in self.locked_roots
        if a_locked and b_locked:
            wa = compose_pose(self.locked_world_pose[ra], self.pose_from_root[edge.a_id])
            wb = compose_pose(self.locked_world_pose[rb], self.pose_from_root[edge.b_id])
            gap_px, rot_err = _seam_residual(wa, wb, edge)
            if gap_px <= config.max_cycle_translation_error_px and rot_err <= config.max_cycle_rotation_error_deg:
                self.active_edges.append(edge)
                self.active_match_ids.add(edge.match_id)
                return True, "locked_cycle_verified"
            if record_contradiction:
                self.contradictions.append(
                    ContradictionRecord(
                        kind="locked_anchor_conflict",
                        severity="error",
                        fragment_ids=[edge.a_id, edge.b_id],
                        match_ids=[edge.match_id],
                        translation_error_px=round(gap_px, 2),
                        rotation_error_deg=round(rot_err, 2),
                        resolution_action="preserved_locked_anchors",
                        details=f"Edge {edge.match_id} conflicts with locked anchor poses.",
                    )
                )
            return False, "locked_conflict"

        # Enforce anchor uniqueness so one physical edge side cannot accept two different neighbors.
        if _check_anchor_occupied(self.used_anchors, edge.a_id, edge.anchor_a_xy, edge.seam_length_px):
            return False, "anchor_a_occupied"
        if _check_anchor_occupied(self.used_anchors, edge.b_id, edge.anchor_b_xy, edge.seam_length_px):
            return False, "anchor_b_occupied"

        # Choose canonical surviving root: locked root always wins; else larger component; else lex smaller id.
        if b_locked and not a_locked:
            keep_root, move_root = rb, ra
            keep_node, move_node = edge.b_id, edge.a_id
            keep_from_move = edge.pose_b_from_a
        elif a_locked and not b_locked:
            keep_root, move_root = ra, rb
            keep_node, move_node = edge.a_id, edge.b_id
            keep_from_move = edge.pose_a_from_b
        else:
            sz_a = len(self.members[ra])
            sz_b = len(self.members[rb])
            if (sz_b > sz_a) or (sz_b == sz_a and rb < ra):
                keep_root, move_root = rb, ra
                keep_node, move_node = edge.b_id, edge.a_id
                keep_from_move = edge.pose_b_from_a
            else:
                keep_root, move_root = ra, rb
                keep_node, move_node = edge.a_id, edge.b_id
                keep_from_move = edge.pose_a_from_b

        # Compute transform mapping move_root's frame into keep_root's frame:
        # T_{keep_root <- move_root} = T_{keep_root <- keep_node} * T_{keep_node <- move_node} * T_{move_root <- move_node}^-1
        keep_root_from_move_root = compose_pose(
            compose_pose(self.pose_from_root[keep_node], keep_from_move),
            invert_pose(self.pose_from_root[move_node]),
        )

        # Verify zero invalid polygon overlap across the two components before committing.
        keep_members = self.members[keep_root]
        move_members = self.members[move_root]
        keep_polys = [(nid, self._get_poly(nid, self.pose_from_root[nid])) for nid in keep_members]
        moved_poses: dict[str, Pose2D] = {}
        worst_ov = 0.0
        worst_pair: tuple[str, str] | None = None

        for mid in move_members:
            new_pose = compose_pose(keep_root_from_move_root, self.pose_from_root[mid])
            moved_poses[mid] = new_pose
            mpoly = self._get_poly(mid, new_pose)
            if mpoly is None:
                continue
            mb = mpoly.bounds
            for kid, kpoly in keep_polys:
                if kpoly is None or not kpoly.bounds:
                    continue
                kb = kpoly.bounds
                if mb[2] <= kb[0] or kb[2] <= mb[0] or mb[3] <= kb[1] or kb[3] <= mb[1]:
                    continue
                ov = polygon_overlap_ratio(mpoly, kpoly)
                if ov > worst_ov:
                    worst_ov = ov
                    worst_pair = (kid, mid)
                if ov > config.max_placement_overlap_ratio:
                    if record_contradiction:
                        self.contradictions.append(
                            ContradictionRecord(
                                kind="overlap_conflict",
                                severity="warning",
                                fragment_ids=[kid, mid],
                                match_ids=[edge.match_id],
                                overlap_ratio=round(ov, 4),
                                resolution_action="skipped_overlapping_merge",
                                details=(
                                    f"Merging {self.nodes_map[mid].fragment_code} with "
                                    f"{self.nodes_map[kid].fragment_code} via {edge.match_id} "
                                    f"caused {ov:.2%} polygon overlap."
                                ),
                            )
                        )
                        if len(move_members) == 1:
                            self.unplaced_reasons.setdefault(mid, "overlap_contradiction")
                    return False, "overlap_conflict"

        # Commit union and transformed relative poses.
        self.parent[move_root] = keep_root
        for mid in move_members:
            self.pose_from_root[mid] = moved_poses[mid]
        self.members[keep_root].extend(move_members)
        del self.members[move_root]

        self.active_edges.append(edge)
        self.active_match_ids.add(edge.match_id)
        self.used_anchors.setdefault(edge.a_id, []).append(edge.anchor_a_xy)
        self.used_anchors.setdefault(edge.b_id, []).append(edge.anchor_b_xy)
        self.node_confidence[edge.a_id] = max(self.node_confidence.get(edge.a_id, 0.0), edge.score)
        self.node_confidence[edge.b_id] = max(self.node_confidence.get(edge.b_id, 0.0), edge.score)
        self.unplaced_reasons.pop(edge.a_id, None)
        self.unplaced_reasons.pop(edge.b_id, None)
        return True, "merged"

    def materialize_world_state(
        self,
        promote_isolated: bool = False,
    ) -> tuple[dict[str, Pose2D], dict[str, Polygon | None], dict[str, str]]:
        """Return `(poses, polys, component_id_by_node)` for all joined (and optional isolated) fragments."""
        poses: dict[str, Pose2D] = {}
        polys: dict[str, Polygon | None] = {}
        comp_of: dict[str, str] = {}

        # Sort roots deterministically: locked roots first, then larger clusters, then root id.
        active_roots = sorted(
            self.members.keys(),
            key=lambda r: (0 if r in self.locked_roots else 1, -len(self.members[r]), r),
        )

        comp_idx = 0
        for root in active_roots:
            nids = sorted(self.members[root])
            is_locked = root in self.locked_roots
            if not is_locked and len(nids) < 2 and not promote_isolated:
                continue

            comp_idx += 1
            cid = f"C{comp_idx:02d}"
            base_pose = self.locked_world_pose[root] if is_locked else Pose2D(0.0, comp_idx * 10000.0, 0.0, 1.0)
            for nid in nids:
                world_pose = compose_pose(base_pose, self.pose_from_root[nid])
                poses[nid] = world_pose
                polys[nid] = world_shapely_polygon(self.nodes_map[nid], world_pose)
                comp_of[nid] = cid

        return poses, polys, comp_of
