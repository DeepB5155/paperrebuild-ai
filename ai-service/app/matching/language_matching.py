"""Offline split-word joining and structural/phrase seam matching (zero API key, zero LLM)."""

from __future__ import annotations

import math
import re
from pathlib import Path

import numpy as np

from app.matching.candidate_filter import wrap_angle_deg
from app.matching.edge_matching import transform_points
from app.matching.models import FragmentMatchInput

_CUSTOM_WORDS_PATH = Path(__file__).parent / "data" / "custom_words.txt"

# Compact built-in offline English vocabulary covering everyday notes, UI specs, forms, and legal/business docs.
_BUILTIN_WORDS: frozenset[str] = frozenset(
    {
        # Common function & core English words
        "about", "above", "across", "after", "again", "against", "agree", "allow", "almost", "along",
        "already", "always", "among", "another", "answer", "anyone", "anything", "appear", "apply", "around",
        "available", "avoid", "back", "because", "become", "before", "behind", "below", "between", "board",
        "both", "bring", "build", "business", "button", "called", "cannot", "center", "change", "check",
        "choose", "clear", "click", "close", "color", "come", "common", "company", "complete", "confirm",
        "connect", "contain", "continue", "control", "copy", "correct", "could", "count", "create", "current",
        "custom", "data", "default", "delete", "design", "detail", "device", "different", "direct", "directly",
        "display", "does", "done", "double", "down", "draft", "during", "each", "early", "edit", "email",
        "enable", "enter", "entire", "entry", "equal", "error", "even", "every", "exact", "example", "exist",
        "export", "extra", "failed", "false", "feature", "field", "file", "filter", "final", "find", "first",
        "follow", "form", "format", "found", "frame", "from", "front", "full", "function", "general", "given",
        "going", "good", "great", "group", "handle", "have", "header", "height", "help", "here", "hidden",
        "high", "history", "home", "horizontal", "however", "image", "import", "important", "include", "index",
        "info", "information", "input", "inside", "install", "instead", "into", "issue", "item", "join",
        "just", "keep", "keyboard", "kind", "know", "label", "large", "last", "later", "layout", "left",
        "length", "letter", "level", "limit", "line", "link", "list", "load", "local", "location", "login",
        "long", "look", "lower", "main", "make", "manage", "manual", "many", "margin", "mark", "match",
        "mean", "menu", "merge", "message", "method", "middle", "might", "missing", "mode", "model", "money",
        "month", "more", "most", "move", "much", "multiple", "must", "name", "near", "need", "never", "next",
        "night", "none", "normal", "note", "notes", "nothing", "notice", "number", "object", "offer", "office",
        "often", "only", "open", "option", "order", "original", "other", "output", "outside", "over", "page",
        "panel", "paper", "part", "pass", "password", "path", "pattern", "people", "percent", "perfect",
        "period", "permission", "person", "phone", "photo", "piece", "pieces", "place", "plan", "planner",
        "please", "point", "policy", "position", "possible", "power", "present", "press", "preview", "previous",
        "price", "print", "private", "problem", "process", "product", "profile", "program", "project", "prompt",
        "proper", "provide", "public", "purpose", "quality", "query", "question", "quick", "range", "rate",
        "read", "ready", "real", "reason", "record", "region", "reject", "remove", "render", "replace", "reply",
        "report", "request", "required", "reset", "result", "return", "review", "right", "route", "routes",
        "rule", "rules", "running", "same", "sample", "save", "scale", "scan", "score", "screen", "script",
        "search", "second", "section", "secure", "select", "send", "separate", "series", "server", "service",
        "session", "setting", "settings", "shape", "share", "sheet", "shift", "short", "should", "show",
        "shown", "shows", "side", "sign", "signal", "simple", "single", "size", "small", "smooth", "some",
        "something", "sort", "source", "space", "special", "split", "stage", "standard", "start", "state",
        "status", "step", "steps", "still", "stop", "storage", "store", "straight", "street", "string", "strong",
        "style", "subject", "submit", "success", "such", "summary", "support", "sure", "switch", "system",
        "table", "take", "target", "task", "team", "template", "term", "terms", "test", "text", "than", "that",
        "their", "them", "then", "there", "these", "they", "thing", "think", "this", "those", "though", "three",
        "through", "time", "title", "today", "together", "token", "tool", "tools", "total", "touch", "track",
        "training", "transfer", "true", "turn", "type", "unable", "under", "understand", "unit", "until",
        "update", "upload", "upper", "usage", "user", "using", "valid", "value", "verify", "version", "vertical",
        "very", "video", "view", "visible", "visit", "wait", "want", "warning", "water", "week", "weight",
        "well", "were", "what", "when", "where", "which", "while", "white", "whole", "width", "will", "window",
        "with", "within", "without", "word", "words", "work", "working", "workspace", "world", "would", "write",
        "wrong", "year", "your", "zero",
        # Extra forms / legal / invoice / transport / UI terms
        "account", "address", "agreement", "amount", "appendix", "approval", "approved", "article", "attached",
        "authorized", "automatic", "automatically", "available", "balance", "bank", "billing", "branch", "bus",
        "cancellation", "card", "cash", "certificate", "charge", "clause", "client", "code", "condition",
        "conditions", "confidential", "contact", "contract", "country", "credit", "currency", "customer",
        "date", "debit", "declaration", "delivery", "department", "description", "discount", "district",
        "document", "documents", "due", "effective", "employee", "employer", "enclosed", "estimate", "evidence",
        "expiry", "extension", "fee", "fees", "finance", "fixed", "flight", "folio", "footer", "forgot",
        "gross", "guarantee", "gst", "holder", "hours", "id", "identification", "important", "include", "income",
        "initial", "inspection", "instructions", "insurance", "interest", "invalid", "invoice", "issued",
        "joining", "letter", "liability", "license", "limited", "manager", "mandatory", "map", "maps", "mobile",
        "monthly", "name", "national", "net", "notice", "notification", "offer", "official", "online", "opening",
        "optional", "original", "owner", "package", "paid", "paragraph", "partner", "passenger", "payable",
        "payment", "penalty", "pending", "permanent", "permit", "pickup", "pincode", "postal", "prefix",
        "previous", "principal", "product", "proof", "property", "purchase", "purpose", "quantity", "quarter",
        "receipt", "received", "reference", "refund", "registered", "registration", "renewal", "rental",
        "resident", "responsibility", "revenue", "revision", "role", "salary", "sales", "schedule", "seal",
        "security", "seller", "sender", "serial", "settlement", "shipping", "signature", "signed", "software",
        "specification", "stamp", "statement", "station", "street", "subject", "subtotal", "supplier",
        "surcharge", "table", "tax", "taxable", "taxes", "telephone", "temporary", "tenant", "terminated",
        "ticket", "timestamp", "title", "tracking", "train", "transaction", "transport", "travel", "unavailable",
        "unit", "unpaid", "updated", "user", "validity", "vehicle", "vendor", "verification", "verified",
        "voucher", "warranty", "website", "witness", "yearly",
    }
)

_TOKEN_RE = re.compile(r"[A-Za-z]+")
_LIST_PREFIX_RE = re.compile(r"^\s*(?:(\d+)[\.\)]|([•\-\*>↳→]))")

_cached_custom_mtime: float = -1.0
_cached_words: frozenset[str] = _BUILTIN_WORDS
_cached_by_len: dict[int, list[str]] = {}


def _load_dictionary() -> tuple[frozenset[str], dict[int, list[str]]]:
    """Load built-in offline dictionary merged with editable custom_words.txt (cached by mtime)."""
    global _cached_custom_mtime, _cached_words, _cached_by_len
    try:
        mtime = _CUSTOM_WORDS_PATH.stat().st_mtime if _CUSTOM_WORDS_PATH.exists() else 0.0
    except OSError:
        mtime = 0.0

    if mtime == _cached_custom_mtime and _cached_by_len:
        return _cached_words, _cached_by_len

    merged = set(_BUILTIN_WORDS)
    if _CUSTOM_WORDS_PATH.exists():
        try:
            for line in _CUSTOM_WORDS_PATH.read_text(encoding="utf-8").splitlines():
                clean = line.strip().lower()
                if not clean or clean.startswith("#"):
                    continue
                for tok in _TOKEN_RE.findall(clean):
                    if len(tok) >= 2:
                        merged.add(tok)
        except OSError:
            pass

    by_len: dict[int, list[str]] = {}
    for w in merged:
        if len(w) >= 4:
            by_len.setdefault(len(w), []).append(w)

    _cached_words = frozenset(merged)
    _cached_by_len = by_len
    _cached_custom_mtime = mtime
    return _cached_words, _cached_by_len


def _bounded_edit_dist_le1(a: str, b: str) -> bool:
    """Fast check returning True iff Levenshtein edit distance between a and b is <= 1."""
    la, lb = len(a), len(b)
    if abs(la - lb) > 1:
        return False
    if a == b:
        return True
    if la == lb:
        diffs = 0
        for ca, cb in zip(a, b):
            if ca != cb:
                diffs += 1
                if diffs > 1:
                    return False
        return True
    # Ensure a is shorter by 1
    if la > lb:
        a, b = b, a
        la, lb = lb, la
    i = j = 0
    skipped = False
    while i < la and j < lb:
        if a[i] == b[j]:
            i += 1
            j += 1
        elif not skipped:
            skipped = True
            j += 1
        else:
            return False
    return True


def _match_split_word(left_tok: str, right_tok: str) -> tuple[str | None, str | None, str | None]:
    """Return (match_type, joined, dict_word) if left_tok + right_tok forms an exact or fuzzy word."""
    l_low = left_tok.lower()
    r_low = right_tok.lower()
    if not l_low or not r_low or len(l_low) + len(r_low) < 4:
        return None, None, None
    joined = l_low + r_low
    words, by_len = _load_dictionary()

    # Exact hit: strongly prefer when at least one side isn't already a full long word
    if joined in words and not (len(l_low) >= 4 and l_low in words and len(r_low) >= 4 and r_low in words):
        return "exact", joined, joined

    # Fuzzy hit (distance <= 1) for handwriting OCR typos such as pe + rmition -> permission
    if len(joined) >= 6:
        # Also allow classic OCR 'ti' <-> 'ss' slip normalized softly when checking length 8-12
        norm_joined = joined.replace("ti", "ss") if "ti" in joined else ""
        for cand_len in (len(joined) - 1, len(joined), len(joined) + 1):
            for dw in by_len.get(cand_len, ()):
                if _bounded_edit_dist_le1(joined, dw) or (norm_joined and _bounded_edit_dist_le1(norm_joined, dw)):
                    # Require at least one half to look cut/partial so random words don't trigger
                    if (l_low not in words or len(l_low) <= 3) or (r_low not in words or len(r_low) <= 3):
                        return "fuzzy", joined, dw
    return None, None, None


def _has_unclosed_bracket(text: str) -> bool:
    return (text.count("(") > text.count(")")) or (text.count("[") > text.count("]"))


def _has_unopened_closing_bracket(text: str) -> bool:
    return (text.count(")") > text.count("(")) or (text.count("]") > text.count("["))


def evaluate_split_word_and_meaning(
    frag_a: FragmentMatchInput,
    frag_b: FragmentMatchInput,
    rotation_deg: float,
    anchor_b: tuple[float, float],
    anchor_a: tuple[float, float],
) -> tuple[float, list[str]]:
    """Compute offline split-word and phrase-continuity bonus [0..0.34] plus evidence notes."""
    ocr_a, ocr_b = frag_a.ocr, frag_b.ocr
    if (
        ocr_a is None
        or ocr_b is None
        or ocr_a.status != "completed"
        or ocr_b.status != "completed"
        or not ocr_a.boxes
        or not ocr_b.boxes
    ):
        return 0.0, []

    transformed_b_orient = wrap_angle_deg(ocr_b.dominant_orientation_deg + rotation_deg)
    orient_diff = abs(wrap_angle_deg(ocr_a.dominant_orientation_deg - transformed_b_orient))
    if orient_diff > 20.0:
        return 0.0, []

    rad = math.radians(ocr_a.dominant_orientation_deg)
    u_read = np.array([math.cos(rad), math.sin(rad)], dtype=np.float64)
    n_perp = np.array([-math.sin(rad), math.cos(rad)], dtype=np.float64)

    centers_b = [b.center for b in ocr_b.boxes]
    tf_centers_b = transform_points(centers_b, rotation_deg, anchor_b, anchor_a)

    bonus = 0.0
    notes: list[str] = []
    seen_notes: set[str] = set()

    def _add(val: float, note: str) -> None:
        nonlocal bonus
        if note not in seen_notes:
            seen_notes.add(note)
            notes.append(note)
            bonus += val

    for box_a in ocr_a.boxes:
        pa = np.asarray(box_a.center, dtype=np.float64)
        txt_a = (box_a.text or "").strip()
        if not txt_a:
            continue
        for idx_b, box_b in enumerate(ocr_b.boxes):
            txt_b = (box_b.text or "").strip()
            if not txt_b:
                continue
            pb = tf_centers_b[idx_b]
            delta = pb - pa
            perp = abs(float(np.dot(delta, n_perp)))
            along = float(np.dot(delta, u_read))

            # Same-baseline neighboring line checks
            if perp <= 24.0 and abs(along) <= 320.0:
                if along >= 0.0:
                    left_txt, right_txt = txt_a, txt_b
                else:
                    left_txt, right_txt = txt_b, txt_a

                l_toks = _TOKEN_RE.findall(left_txt)
                r_toks = _TOKEN_RE.findall(right_txt)
                if l_toks and r_toks:
                    m_type, joined, dict_w = _match_split_word(l_toks[-1], r_toks[0])
                    if m_type == "exact" and joined:
                        _add(0.24, f"split_word_exact:{joined}")
                    elif m_type == "fuzzy" and joined and dict_w:
                        _add(0.16, f"split_word_fuzzy:{joined}->{dict_w}")

                # Paired phrase / form cue: from: ... to: ...
                l_low = left_txt.lower()
                r_low = right_txt.lower()
                if ("from" in l_low or "from:" in l_low) and ("to:" in r_low or r_low.startswith("to ")):
                    _add(0.14, "semantic_pair_cue:from_to")

                # Unmatched open/close brackets across the seam
                if _has_unclosed_bracket(left_txt) and _has_unopened_closing_bracket(right_txt):
                    _add(0.10, "semantic_pair_cue:bracket_close")

            # Adjacent-row list / bullet continuation
            elif 22.0 < perp <= 68.0 and abs(along) <= 180.0:
                ma = _LIST_PREFIX_RE.match(txt_a)
                mb = _LIST_PREFIX_RE.match(txt_b)
                if ma and mb:
                    if ma.group(1) and mb.group(1):
                        if abs(int(ma.group(1)) - int(mb.group(1))) == 1:
                            _add(0.08, "semantic_pair_cue:numbered_list")
                    elif ma.group(2) and mb.group(2):
                        _add(0.06, "semantic_pair_cue:bullet_continuation")

    return round(min(0.34, bonus), 4), notes
