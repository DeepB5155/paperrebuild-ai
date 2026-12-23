"""Phase 7 fragment detection and segmentation package."""

from app.segmentation.models import (
    SEGMENTATION_VERSION,
    BoundingBox,
    SegmentationConfig,
    SegmentationOutput,
    SegmentedFragmentData,
)
from app.segmentation.pipeline import (
    extract_single_polygon_fragment,
    merge_fragment_polygons,
    segment_working_image,
    split_fragment_by_cut_line,
)

__all__ = [
    "SEGMENTATION_VERSION",
    "BoundingBox",
    "SegmentationConfig",
    "SegmentationOutput",
    "SegmentedFragmentData",
    "extract_single_polygon_fragment",
    "merge_fragment_polygons",
    "segment_working_image",
    "split_fragment_by_cut_line",
]
