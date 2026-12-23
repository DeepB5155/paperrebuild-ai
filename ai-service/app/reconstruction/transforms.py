"""Rigid SE(2) transform composition, inversion, polygon projection, and overlap helpers."""

from __future__ import annotations

import math
from dataclasses import dataclass

import numpy as np
from shapely.geometry import Polygon

from app.reconstruction.models import SolverFragmentNode


@dataclass(frozen=True)
class Pose2D:
    """2D rigid pose mapping fragment-local points into target/world coordinates."""

    x: float
    y: float
    rotation_deg: float
    scale: float = 1.0


def wrap_angle_deg(angle_deg: float) -> float:
    """Normalize any angle in degrees to (-180, 180]."""
    wrapped = (angle_deg + 180.0) % 360.0 - 180.0
    return 180.0 if math.isclose(wrapped, -180.0, abs_tol=1e-9) else wrapped


def angle_diff_deg(a_deg: float, b_deg: float) -> float:
    """Shortest signed angular distance (a - b) in (-180, 180]."""
    return wrap_angle_deg(a_deg - b_deg)


def se2_matrix(x: float, y: float, rotation_deg: float) -> np.ndarray:
    """Build 3x3 homogeneous rigid matrix R(theta) * p + t."""
    rad = math.radians(rotation_deg)
    c, s = math.cos(rad), math.sin(rad)
    return np.array([[c, -s, x], [s, c, y], [0.0, 0.0, 1.0]], dtype=np.float64)


def pose_from_matrix(mat: np.ndarray, scale: float = 1.0) -> Pose2D:
    """Extract Pose2D (x, y, rotation_deg) from a 3x3 homogeneous matrix."""
    rot = math.degrees(math.atan2(float(mat[1, 0]), float(mat[0, 0])))
    return Pose2D(
        x=float(mat[0, 2]),
        y=float(mat[1, 2]),
        rotation_deg=wrap_angle_deg(rot),
        scale=scale,
    )


def compose_pose(world_from_u: Pose2D, u_from_v: Pose2D) -> Pose2D:
    """Compose T_{world <- u} * T_{u <- v} into T_{world <- v} preserving unit scale unless locked."""
    mat = se2_matrix(world_from_u.x, world_from_u.y, world_from_u.rotation_deg) @ se2_matrix(
        u_from_v.x, u_from_v.y, u_from_v.rotation_deg
    )
    return pose_from_matrix(mat, scale=world_from_u.scale)


def invert_pose(pose: Pose2D) -> Pose2D:
    """Compute exact inverse rigid transform T^{-1}."""
    rad = math.radians(-pose.rotation_deg)
    c, s = math.cos(rad), math.sin(rad)
    inv_x = -(c * pose.x - s * pose.y)
    inv_y = -(s * pose.x + c * pose.y)
    return Pose2D(x=inv_x, y=inv_y, rotation_deg=wrap_angle_deg(-pose.rotation_deg), scale=pose.scale)


def transform_point(pose: Pose2D, pt_xy: list[float] | tuple[float, float]) -> tuple[float, float]:
    """Map local fragment coordinates [lx, ly] to canvas coordinates."""
    rad = math.radians(pose.rotation_deg)
    c, s = math.cos(rad), math.sin(rad)
    lx, ly = float(pt_xy[0]) * pose.scale, float(pt_xy[1]) * pose.scale
    return (c * lx - s * ly + pose.x, s * lx + c * ly + pose.y)


def node_local_polygon(node: SolverFragmentNode) -> list[list[float]]:
    """Return local boundary polygon, falling back to axis-aligned fragment dimensions."""
    if len(node.boundary_polygon) >= 3:
        return node.boundary_polygon
    w, h = float(node.width), float(node.height)
    return [[0.0, 0.0], [w, 0.0], [w, h], [0.0, h]]


def world_shapely_polygon(node: SolverFragmentNode, pose: Pose2D) -> Polygon | None:
    """Build valid shapely Polygon of node placed at pose in global coordinates."""
    pts = [transform_point(pose, pt) for pt in node_local_polygon(node)]
    if len(pts) < 3:
        return None
    poly = Polygon(pts)
    if not poly.is_valid:
        poly = poly.buffer(0)
    if poly.is_empty or poly.area <= 1.0:
        return None
    return poly


def polygon_overlap_ratio(poly_a: Polygon | None, poly_b: Polygon | None) -> float:
    """Return intersection_area / min(area_A, area_B) in [0, 1]."""
    if poly_a is None or poly_b is None:
        return 0.0
    if not poly_a.bounds or not poly_b.bounds:
        return 0.0
    # Fast AABB reject before exact polygon intersection
    ax0, ay0, ax1, ay1 = poly_a.bounds
    bx0, by0, bx1, by1 = poly_b.bounds
    if ax1 <= bx0 or bx1 <= ax0 or ay1 <= by0 or by1 <= ay0:
        return 0.0
    try:
        inter = float(poly_a.intersection(poly_b).area)
    except Exception:
        return 0.0
    denom = min(float(poly_a.area), float(poly_b.area))
    if denom <= 1e-6:
        return 0.0
    return min(1.0, inter / denom)
