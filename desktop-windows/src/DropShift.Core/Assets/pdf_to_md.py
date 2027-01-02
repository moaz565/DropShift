#!/usr/bin/env python3
"""Convert a PDF to structured Markdown + filtered diagram images (flat folder) using PyMuPDF4LLM.

Usage:
    python pdf_to_md.py <input.pdf> <output_dir> [--dpi 150]
"""
import argparse
import hashlib
import json
import math
import os
import re
import sys
from collections import Counter
from pathlib import Path

import pymupdf
import pymupdf4llm

IMG_LINK_RE = re.compile(r"!\[([^\]]*)\]\(([^)]+)\)")
HEADER_NOTE = (
    "The diagrams referenced below are attached as separate image files. "
    "Match them by filename. If one is missing, say so instead of guessing.\n\n"
)
COMBINED_PDF_NAME = "diagrams.pdf"
COMBINED_HEADER_NOTE = (
    f"The diagrams referenced below are combined inside {COMBINED_PDF_NAME}. "
    "Match each reference by its filename label. If one is missing, say so instead of guessing.\n\n"
)
LIBREOFFICE_NOTE = (
    "> **Note:** Converted with LibreOffice — equations may be missing, check them against the original slides.\n\n"
)
COMBINED_PAGE_W = 1072
COMBINED_PAGE_H = 1072
COMBINED_MARGIN = 16
COMBINED_GAP_X = 16
COMBINED_GAP_Y = 16
COMBINED_LABEL_H = 18
COMBINED_FONT_SIZE = 12
TARGET_SLIDE_WIDTH = 1400  # raised from 1100 so small summary/equation labels (e.g. Lec 4 Slide 7) stay readable
MAX_IMAGE_SIDE = 1568
HEADER_FRAC = 0.20  # top 20% of page counts as header zone
FOOTER_FRAC = 0.88  # bottom 12% of page counts as footer zone


def target_zoom_for_page(
    page: pymupdf.Page,
    dpi: int = 150,
    target_width: int = TARGET_SLIDE_WIDTH,
    max_side: int = MAX_IMAGE_SIDE,
) -> float:
    """Scale factor = min(dpi/72, target_width/pw, max_side/max(pw, ph)) so nothing upscales past dpi or exceeds max_side."""
    pw, ph = page.rect.width, page.rect.height
    if pw <= 0 or ph <= 0:
        return dpi / 72.0
    return min(dpi / 72.0, target_width / pw, max_side / max(pw, ph))


def is_tiny_relative(
    w: int,
    h: int,
    pg_px_w: float,
    pg_px_h: float,
    is_dup: bool,
    fallback_min_w: int,
    fallback_min_h: int,
) -> bool:
    """Relative tiny-image filter so behavior matches across small (Beamer) and large (PowerPoint 1080p) slides."""
    if pg_px_w <= 0 or pg_px_h <= 0:
        return (w < fallback_min_w) or (h < fallback_min_h)
    wf = w / pg_px_w
    hf = h / pg_px_h
    # 1. Tiny icon / dot / bullet
    if wf < 0.08 or hf < 0.055:
        return True
    # 2. Ultra-thin full-width/full-height decorative strip/bar (e.g. 928x43 header rule)
    if (wf > 0.70 and hf < 0.10) or (hf > 0.70 and wf < 0.10):
        return True
    # 3. Repeated small logo/header badge (e.g. university logo repeated across slides)
    if is_dup and hf < 0.115 and wf < 0.25:
        return True
    return False


def save_page_capped(
    page: pymupdf.Page,
    out_path: Path,
    dpi: int = 150,
    target_width: int = TARGET_SLIDE_WIDTH,
    max_side: int = MAX_IMAGE_SIDE,
) -> tuple[int, int]:
    """Render a full PDF page scaled by min(dpi/72, target_width/page_w, max_side/max_side_pt)."""
    zoom = target_zoom_for_page(page, dpi, target_width, max_side)
    pm = page.get_pixmap(matrix=pymupdf.Matrix(zoom, zoom), alpha=False)
    pm.save(str(out_path))
    w, h = pm.width, pm.height
    pm = None
    return w, h


def cap_image_file(path: Path, max_side: int = MAX_IMAGE_SIDE) -> tuple[int, int]:
    """Downscale an existing PNG so its longest side <= max_side px using PyMuPDF (never upscales)."""
    pm = pymupdf.Pixmap(str(path))
    w, h = pm.width, pm.height
    pm = None
    longest = max(w, h)
    if longest <= max_side:
        return w, h
    scale = max_side / longest
    new_w = max(1, round(w * scale))
    new_h = max(1, round(h * scale))
    tmp_doc = pymupdf.open()
    pg = tmp_doc.new_page(width=new_w, height=new_h)
    pg.insert_image(pg.rect, filename=str(path), keep_proportion=True)
    scaled = pg.get_pixmap(matrix=pymupdf.Matrix(1, 1), alpha=False)
    scaled.save(str(path))
    sw, sh = scaled.width, scaled.height
    scaled = None
    tmp_doc.close()
    return sw, sh


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()


def parse_page_and_box(filename: str) -> tuple[int | None, int | None]:
    # pymupdf4llm writes names like "<stem>.pdf-0008-03.png"
    m = re.search(r"-(\d{4})-(\d+)\.png$", filename, re.IGNORECASE)
    return (int(m.group(1)), int(m.group(2))) if m else (None, None)


def normalize_line(line: str) -> str:
    return re.sub(r"\s+", " ", line).strip()


def alpha_key(text: str) -> str:
    """Strip Markdown/HTML markup, whitespace, and punctuation for robust text-presence comparison."""
    s = re.sub(r"<!--.*?-->", " ", text)
    s = re.sub(r"<br\s*/?>", " ", s, flags=re.IGNORECASE)
    s = re.sub(r"<[^>]+>", " ", s)
    s = re.sub(r"!\[[^\]]*\]\([^)]*\)", " ", s)
    s = re.sub(r"[#*_`~>]", "", s)
    s = s.lower()
    return re.sub(r"[^a-z0-9\u0600-\u06ff]+", "", s)


def is_page_number_line(norm_line: str) -> bool:
    """True for footer/header slide page numbers like '2 / 36', 'Page 3 of 10', or '4'."""
    return bool(
        re.fullmatch(r"\d+\s*(?:/|of)\s*\d+", norm_line, flags=re.IGNORECASE)
        or re.fullmatch(r"page\s+\d+(?:\s+of\s+\d+)?", norm_line, flags=re.IGNORECASE)
        or re.fullmatch(r"\d+", norm_line)
    )


def extract_page_text_lines(page: pymupdf.Page) -> list[dict]:
    """Return text-layer lines in reading order with bbox, max font size, and bold flag."""
    items: list[dict] = []
    info = page.get_text("dict", sort=True)
    for block in info.get("blocks", []):
        if block.get("type") != 0:
            continue
        for line in block.get("lines", []):
            spans = line.get("spans", [])
            txt = normalize_line("".join(s.get("text", "") for s in spans))
            if not txt:
                continue
            x0, y0, x1, y1 = line.get("bbox", (0.0, 0.0, 0.0, 0.0))
            max_sz = max((float(s.get("size", 0.0)) for s in spans), default=0.0)
            is_bold = any(bool(s.get("flags", 0) & 16) for s in spans)
            items.append({
                "text": txt,
                "x0": x0,
                "y0": y0,
                "x1": x1,
                "y1": y1,
                "size": max_sz,
                "bold": is_bold,
            })
    items.sort(key=lambda it: (round(it["y0"] / 4.0) * 4.0, it["x0"]))
    return items


def reconcile_missing_lines(
    body: str,
    text_lines: list[dict],
    page_h: float,
    body_set: set[str],
    repeated_hf_items: list[str],
    doc_median_font_size: float,
) -> tuple[str, list[str]]:
    """Restore text-layer lines dropped by pymupdf4llm (titles first as headings, body lines in reading order).

    Never restores repeated header/footer items or footer/header page numbers, and never duplicates text
    already present in the slide section.
    """
    if not text_lines:
        return body, []

    header_y = page_h * HEADER_FRAC
    footer_y = page_h * FOOTER_FRAC
    existing_alpha = alpha_key(body)

    missing_items: list[dict] = []
    for it in text_lines:
        txt = it["text"]
        in_hf_zone = (it["y1"] <= header_y) or (it["y0"] >= footer_y)
        if in_hf_zone and is_page_number_line(txt):
            continue
        if repeated_hf_items and txt not in body_set and is_only_repeated_hf_items(txt, repeated_hf_items):
            continue
        key = alpha_key(txt)
        if len(key) < 3:
            continue
        if key in existing_alpha:
            continue
        missing_items.append({**it, "key": key})

    if not missing_items:
        return body, []

    # Classify title vs body lines using font size / bold + top-of-slide position.
    body_lines = body.splitlines()
    body_line_alphas = [alpha_key(bl) for bl in body_lines]
    restored_labels: list[str] = []
    top_headings: list[str] = []
    other_missing: list[dict] = []

    for it in missing_items:
        is_top = it["y0"] <= page_h * 0.30
        is_large = doc_median_font_size > 0 and it["size"] >= doc_median_font_size * 1.25
        is_title = is_top and (is_large or (it["bold"] and (doc_median_font_size <= 0 or it["size"] >= doc_median_font_size)))
        if is_title:
            top_headings.append(f"### {it['text']}")
            restored_labels.append(it["text"])
        else:
            other_missing.append(it)

    # Insert non-title missing lines in reading order relative to existing Markdown lines.
    if other_missing:
        # Build quick lookup from PDF y0 to line alpha for lines that ARE present in body
        present_after_anchors: list[tuple[float, str]] = [
            (it["y0"], alpha_key(it["text"]))
            for it in text_lines
            if len(alpha_key(it["text"])) >= 3 and alpha_key(it["text"]) in existing_alpha
        ]
        # Process from bottom to top so inserted indices remain valid.
        for it in reversed(other_missing):
            insert_at = len(body_lines)
            for ay0, akey in present_after_anchors:
                if ay0 <= it["y0"]:
                    continue
                idx = next((i for i, bla in enumerate(body_line_alphas) if akey and akey in bla), None)
                if idx is not None:
                    insert_at = idx
                    break
            body_lines.insert(insert_at, it["text"])
            body_line_alphas.insert(insert_at, it["key"])
            # Also update anchors so consecutive missing lines stay in order.
            restored_labels.append(it["text"])
        # Restore reporting order (top-to-bottom)
        heading_count = len(top_headings)
        restored_labels = restored_labels[:heading_count] + list(reversed(restored_labels[heading_count:]))

    rebuilt_parts: list[str] = []
    if top_headings:
        rebuilt_parts.extend(top_headings)
    rebuilt_body = "\n".join(body_lines).strip()
    if rebuilt_body:
        rebuilt_parts.append(rebuilt_body)
    merged = "\n\n".join(rebuilt_parts)
    merged = re.sub(r"\n{3,}", "\n\n", merged).strip()
    return merged, restored_labels


def find_stacked_fraction_rects(page: pymupdf.Page) -> list[pymupdf.Rect]:
    """Return bounding rects of horizontal fraction bars that have text directly above AND below."""
    words = page.get_text("words")
    if not words:
        return []
    page_h = page.rect.height
    # Scale thresholds for large slides (e.g. PowerPoint 1920x1080 pt) while keeping small PDFs unchanged.
    scale = max(1.0, page_h / 540.0)
    rects: list[pymupdf.Rect] = []
    for d in page.get_drawings():
        r = d.get("rect")
        if not r:
            continue
        if (
            r.height <= 2.0 * scale
            and 6 * scale <= r.width <= 300 * scale
            and 80 * scale < r.y0 < page_h - 30 * scale
        ):
            above = any(
                wx1 >= r.x0 - 4 * scale and wx0 <= r.x1 + 4 * scale
                and r.y0 - 22 * scale <= wy1 <= r.y0 + 3 * scale
                for wx0, wy0, wx1, wy1, *_ in words
            )
            below = any(
                wx1 >= r.x0 - 4 * scale and wx0 <= r.x1 + 4 * scale
                and r.y1 - 3 * scale <= wy0 <= r.y1 + 22 * scale
                for wx0, wy0, wx1, wy1, *_ in words
            )
            if above and below:
                rects.append(pymupdf.Rect(r.x0 - 2 * scale, r.y0 - 12 * scale, r.x1 + 2 * scale, r.y1 + 12 * scale))
    return rects


def has_corrupted_math_glyphs(page: pymupdf.Page) -> bool:
    """True when a page uses a math font and contains corrupted ToUnicode glyphs (e.g. PowerPoint CambriaMath -> U+0D80..U+0DFF)."""
    info = page.get_text("dict")
    has_math_font = any(
        any(k in s.get("font", "").lower() for k in ("math", "symbol", "mte"))
        for b in info.get("blocks", []) if b.get("type") == 0
        for l in b.get("lines", [])
        for s in l.get("spans", [])
    )
    if not has_math_font:
        return False
    txt = page.get_text()
    return any((0x0D80 <= ord(c) <= 0x0DFF) or c == "\ufffd" for c in txt)


def has_lost_body_text(page: pymupdf.Page, raw_page_text: str) -> bool:
    """True when a slide lost its body text from the PDF layer (e.g. LibreOffice OMML leaving only title + lone bullet)."""
    lines = [l.strip() for l in raw_page_text.splitlines() if l.strip()]
    if not lines:
        return False
    has_lone_bullet = any(re.fullmatch(r"[•◦▪▸►·]", l) for l in lines)
    return (
        has_lone_bullet
        and len(raw_page_text.strip()) < 100
        and (bool(page.get_images(full=False)) or bool(page.get_drawings()))
    )


def rect_inside_any(rect: pymupdf.Rect, boxes: list[pymupdf.Rect], tol: float = 4.0) -> bool:
    for b in boxes:
        if (
            rect.x0 >= b.x0 - tol
            and rect.y0 >= b.y0 - tol
            and rect.x1 <= b.x1 + tol
            and rect.y1 <= b.y1 + tol
        ):
            return True
    return False


def collect_zone_lines(page: pymupdf.Page) -> tuple[set[str], set[str]]:
    """Return (header_footer_lines, body_lines) using actual PDF line coordinates."""
    page_h = page.rect.height
    header_y = page_h * HEADER_FRAC
    footer_y = page_h * FOOTER_FRAC
    hf_lines: set[str] = set()
    body_lines: set[str] = set()

    info = page.get_text("dict")
    for block in info.get("blocks", []):
        if block.get("type") != 0:
            continue
        for line in block.get("lines", []):
            spans = line.get("spans", [])
            txt = "".join(s.get("text", "") for s in spans)
            norm = normalize_line(txt)
            if not norm:
                continue
            _, y0, _, y1 = line.get("bbox", (0, 0, 0, 0))
            if y1 <= header_y or y0 >= footer_y:
                hf_lines.add(norm)
            else:
                body_lines.add(norm)
    return hf_lines, body_lines


def is_only_repeated_hf_items(norm_line: str, repeated_hf_items: list[str]) -> bool:
    """True iff norm_line is composed entirely of exact repeated header/footer items (no unique leftover text)."""
    if not norm_line or not repeated_hf_items:
        return False
    if norm_line in repeated_hf_items:
        return True
    remaining = norm_line
    # Consume longest exact header/footer items separated by whitespace only (no arbitrary substring deletion).
    for item in repeated_hf_items:
        pattern = r"(?:^|\s)" + re.escape(item) + r"(?=\s|$)"
        remaining = re.sub(pattern, " ", remaining)
        remaining = normalize_line(remaining)
        if not remaining:
            return True
    return False


def pack_images_to_pdf(
    out_dir: Path,
    image_items: list[dict],
    pdf_name: str = COMBINED_PDF_NAME,
    page_w: int = COMBINED_PAGE_W,
    page_h: int = COMBINED_PAGE_H,
) -> tuple[int, int, dict[str, int]]:
    """Pack images in strict slide order into one PDF (~page_w x page_h pt = px at 72 dpi).

    Never shrinks or splits any image. Oversized images get their own page sized to fit.
    Returns (pdf_page_count, pdf_bytes, image_filename -> 1-based pdf page number).
    """
    ordered = sorted(
        image_items,
        key=lambda it: (
            it["page"],
            1 if (it.get("fallback") or it.get("formula") or it.get("scanned")) else 0,
            it["file"],
        ),
    )

    pdf = pymupdf.open()
    page_map: dict[str, int] = {}
    margin = COMBINED_MARGIN
    gap_x = COMBINED_GAP_X
    gap_y = COMBINED_GAP_Y
    label_h = COMBINED_LABEL_H
    font_size = COMBINED_FONT_SIZE
    usable_w = page_w - 2 * margin
    usable_h = page_h - 2 * margin

    def make_entry(item: dict) -> tuple[str, Path, int, int, int, int]:
        fn = item["file"]
        p = out_dir / fn
        w = int(item["width"])
        h = int(item["height"])
        label_w = math.ceil(pymupdf.get_text_length(fn, fontname="helv", fontsize=font_size))
        slot_w = max(w, label_w)
        slot_h = h + label_h
        return fn, p, w, h, slot_w, slot_h

    def draw_item(page: pymupdf.Page, fn: str, p: Path, x: float, y: float, w: int, h: int) -> None:
        # Label directly above the image
        page.insert_text(
            pymupdf.Point(x, y + font_size + 1),
            fn,
            fontname="helv",
            fontsize=font_size,
            color=(0.1, 0.1, 0.1),
        )
        img_rect = pymupdf.Rect(x, y + label_h, x + w, y + label_h + h)
        # Subtle 0.5pt border so adjacent diagrams remain visually distinct
        page.draw_rect(img_rect, color=(0.82, 0.82, 0.82), width=0.5)
        page.insert_image(img_rect, filename=str(p), keep_proportion=True, overlay=True)

    cur_page: pymupdf.Page | None = None
    cur_x = float(margin)
    cur_y = float(margin)
    row_h = 0.0

    for item in ordered:
        fn, p, w, h, slot_w, slot_h = make_entry(item)
        oversized = slot_w > usable_w or slot_h > usable_h

        if oversized:
            # Give oversized image its own page sized so it is NEVER shrunk or split.
            ow = max(page_w, slot_w + 2 * margin)
            oh = max(page_h, slot_h + 2 * margin)
            solo = pdf.new_page(width=ow, height=oh)
            draw_item(solo, fn, p, float(margin), float(margin), w, h)
            page_map[fn] = len(pdf)
            cur_page = None
            cur_x = float(margin)
            cur_y = float(margin)
            row_h = 0.0
            continue

        if cur_page is None:
            cur_page = pdf.new_page(width=page_w, height=page_h)
            cur_x = float(margin)
            cur_y = float(margin)
            row_h = 0.0

        # If it doesn't fit horizontally on the current row, wrap to the next row.
        if cur_x > margin and cur_x + slot_w > page_w - margin:
            cur_y += row_h + gap_y
            cur_x = float(margin)
            row_h = 0.0

        # If it doesn't fit vertically on the current page, start a new page.
        if cur_y + slot_h > page_h - margin:
            cur_page = pdf.new_page(width=page_w, height=page_h)
            cur_x = float(margin)
            cur_y = float(margin)
            row_h = 0.0

        draw_item(cur_page, fn, p, cur_x, cur_y, w, h)
        page_map[fn] = len(pdf)
        cur_x += slot_w + gap_x
        row_h = max(row_h, float(slot_h))

    out_pdf = out_dir / pdf_name
    pdf.save(str(out_pdf), deflate=True, garbage=3)
    pdf_pages = len(pdf)
    pdf.close()

    # Remove individual PNGs so the output folder contains only name.md and diagrams.pdf.
    for item in ordered:
        (out_dir / item["file"]).unlink(missing_ok=True)

    return pdf_pages, out_pdf.stat().st_size, page_map


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("input_pdf")
    parser.add_argument("output_dir")
    parser.add_argument("--dpi", type=int, default=150)
    parser.add_argument("--min-width", type=int, default=80)
    parser.add_argument("--min-height", type=int, default=60)
    parser.add_argument("--dup-threshold", type=int, default=3)
    parser.add_argument("--combine-pdf", action="store_true")
    parser.add_argument("--libreoffice-note", action="store_true")
    args = parser.parse_args()

    pdf_path = Path(args.input_pdf).resolve()
    out_dir = Path(args.output_dir).resolve()
    if not pdf_path.is_file():
        print(f"ERROR: Input PDF not found: {pdf_path}", file=sys.stderr, flush=True)
        return 2

    out_dir.mkdir(parents=True, exist_ok=True)
    stem = pdf_path.stem

    print("PROGRESS: Opening PDF", flush=True)
    doc = pymupdf.open(str(pdf_path))
    page_count = len(doc)
    raw_text_len = sum(len(p.get_text().strip()) for p in doc)
    if raw_text_len < 20:
        doc.close()
        print(
            "ERROR: No text found. This PDF looks scanned; OCR is not enabled.",
            file=sys.stderr,
            flush=True,
        )
        return 3

    # Fix 4: check each page individually for scanned (textless but non-empty) pages.
    scanned_pages: list[int] = []
    for pg in range(1, page_count + 1):
        page = doc[pg - 1]
        if len(page.get_text().strip()) < 20:
            has_content = bool(page.get_images(full=False)) or bool(page.get_drawings())
            if has_content:
                scanned_pages.append(pg)
    scanned_set = set(scanned_pages)

    # Collect text-layer lines per page (for restoring lines dropped by pymupdf4llm)
    # and document-wide median body font size so title-only slides are classified accurately.
    page_text_lines: dict[int, list[dict]] = {}
    page_heights: dict[int, float] = {}
    all_body_font_sizes: list[float] = []
    for pg in range(1, page_count + 1):
        p = doc[pg - 1]
        ph = float(p.rect.height)
        page_heights[pg] = ph
        tlines = extract_page_text_lines(p)
        page_text_lines[pg] = tlines
        hy = ph * HEADER_FRAC
        fy = ph * FOOTER_FRAC
        for it in tlines:
            if it["y1"] > hy and it["y0"] < fy and it["size"] > 0:
                all_body_font_sizes.append(it["size"])
    if all_body_font_sizes:
        all_body_font_sizes.sort()
        doc_median_font_size = all_body_font_sizes[len(all_body_font_sizes) // 2]
    else:
        doc_median_font_size = 0.0

    # Fix 2: collect header/footer vs body text lines strictly from PDF coordinates.
    page_hf_lines: dict[int, set[str]] = {}
    page_body_lines: dict[int, set[str]] = {}
    hf_freq: Counter[str] = Counter()
    for pg in range(1, page_count + 1):
        hf, body = collect_zone_lines(doc[pg - 1])
        page_hf_lines[pg] = hf
        page_body_lines[pg] = body
        for item in hf:
            hf_freq[item] += 1

    repeat_threshold = max(3, page_count // 4) if page_count >= 5 else page_count + 1
    repeated_hf_items = sorted(
        (item for item, cnt in hf_freq.items() if cnt >= repeat_threshold),
        key=len,
        reverse=True,
    )

    # Scale diagram extraction by page size (~TARGET_SLIDE_WIDTH px wide, hard-capped at MAX_IMAGE_SIDE px),
    # never upscaling crops or full pages above args.dpi.
    page_target_zooms = [target_zoom_for_page(doc[pg - 1], args.dpi) for pg in range(1, page_count + 1)]
    median_zoom = sorted(page_target_zooms)[len(page_target_zooms) // 2] if page_target_zooms else (args.dpi / 72.0)
    extract_dpi = min(args.dpi, max(1, round(median_zoom * 72.0)))

    print(f"PROGRESS: Extracting Markdown and figures ({page_count} pages)", flush=True)
    chunks = pymupdf4llm.to_markdown(
        str(pdf_path),
        write_images=True,
        image_path=str(out_dir),
        image_format="png",
        dpi=extract_dpi,
        header=False,
        footer=False,
        use_ocr=False,
        page_chunks=True,
        show_progress=False,
    )

    # Scan all generated PNGs
    raw_imgs = sorted(p for p in out_dir.iterdir() if p.is_file() and p.suffix.lower() == ".png")
    hashes = {p.name: sha256_file(p) for p in raw_imgs}
    hash_counts = Counter(hashes.values())

    dims: dict[str, tuple[int, int]] = {}
    for p in raw_imgs:
        pm = pymupdf.Pixmap(str(p))
        dims[p.name] = (pm.width, pm.height)
        pm = None

    # Precompute expected page pixel sizes at extract_dpi for relative tiny-image filtering.
    zoom = extract_dpi / 72.0
    page_px_sizes: dict[int, tuple[float, float]] = {
        pg: (doc[pg - 1].rect.width * zoom, doc[pg - 1].rect.height * zoom)
        for pg in range(1, page_count + 1)
    }

    # Fix 1: drop tiny/thin strips first (relative to page size), then for repeated NON-TINY images
    # keep ONE copy and link every slide that used it to that single kept file.
    canonical_by_hash: dict[str, str] = {}
    rename_map: dict[str, str] = {}
    kept_sizes: list[dict] = []
    kept_pages: set[int] = set()
    kept_box_rects_by_page: dict[int, list[pymupdf.Rect]] = {}
    dropped_tiny_nondup_pages: set[int] = set()
    dropped_dups = 0
    dropped_tiny = 0
    per_page_idx: Counter[int] = Counter()

    def record_kept_box(pg: int, box_idx: int | None) -> None:
        if box_idx is None or not (1 <= pg <= len(chunks)):
            return
        for box in chunks[pg - 1].get("page_boxes", []):
            if box.get("index") == box_idx and "bbox" in box:
                x0, y0, x1, y1 = box["bbox"]
                kept_box_rects_by_page.setdefault(pg, []).append(pymupdf.Rect(x0, y0, x1, y1))
                return

    for p in raw_imgs:
        name = p.name
        w, h = dims[name]
        pg, box_idx = parse_page_and_box(name)
        hval = hashes[name]
        is_dup = hash_counts[hval] >= args.dup_threshold
        pg_px_w, pg_px_h = page_px_sizes.get(pg, (0.0, 0.0)) if pg is not None else (0.0, 0.0)
        is_tiny = is_tiny_relative(w, h, pg_px_w, pg_px_h, is_dup, args.min_width, args.min_height)

        # Skip individual image crops from scanned pages (whole page is saved cleanly as page-XX-scanned.png)
        if pg is not None and pg in scanned_set:
            p.unlink(missing_ok=True)
            continue

        if is_tiny:
            dropped_tiny += 1
            is_strip = pg_px_w > 0 and pg_px_h > 0 and (w / pg_px_w > 0.70 and h / pg_px_h < 0.10)
            if not is_dup and pg is not None and not is_strip:
                dropped_tiny_nondup_pages.add(pg)
            p.unlink(missing_ok=True)
            continue

        if hval in canonical_by_hash:
            # Repeated non-tiny image: delete extra file on disk, link this slide to the kept copy.
            dropped_dups += 1
            rename_map[name] = canonical_by_hash[hval]
            p.unlink(missing_ok=True)
            if pg is not None:
                kept_pages.add(pg)
                record_kept_box(pg, box_idx)
            continue

        pg_num = pg or 0
        per_page_idx[pg_num] += 1
        new_name = f"page-{pg_num:02d}-fig-{per_page_idx[pg_num]}.png"
        p.rename(out_dir / new_name)
        canonical_by_hash[hval] = new_name
        rename_map[name] = new_name
        kept_sizes.append({"file": new_name, "width": w, "height": h, "page": pg_num, "fallback": False, "formula": False, "scanned": False})
        if pg is not None:
            kept_pages.add(pg)
            record_kept_box(pg, box_idx)

    # Save scanned pages (pages with no text but image/drawing content), capped at args.dpi and page size.
    page_extra_md: dict[int, list[str]] = {}
    for pg in scanned_pages:
        page = doc[pg - 1]
        fn = f"page-{pg:02d}-scanned.png"
        pw, ph = save_page_capped(page, out_dir / fn, args.dpi)
        kept_sizes.append({"file": fn, "width": pw, "height": ph, "page": pg, "fallback": False, "formula": False, "scanned": True})
        page_extra_md.setdefault(pg, []).append(
            f"![Slide {pg} (scanned page)]({fn})\n*Note: This page appears to be scanned (no selectable text found; OCR is not enabled).*"
        )

    # Fallback: pages where non-duplicate, non-strip crops were all dropped as too small
    fallback_pages = sorted(
        p for p in dropped_tiny_nondup_pages
        if p not in kept_pages and p not in scanned_set and 1 <= p <= page_count
    )
    fallback_set = set(fallback_pages)
    for pg in fallback_pages:
        page = doc[pg - 1]
        fn = f"page-{pg:02d}-full.png"
        pw, ph = save_page_capped(page, out_dir / fn, args.dpi)
        kept_sizes.append({"file": fn, "width": pw, "height": ph, "page": pg, "fallback": True, "formula": False, "scanned": False})
        page_extra_md.setdefault(pg, []).append(f"![Slide {pg} diagram]({fn})")

    # Fix 3: stacked-fraction formula check runs even if the page already has a diagram,
    # unless every detected fraction rect is inside a saved image bbox on that page.
    # Also flag pages with corrupted math font glyphs or lost slide body text (e.g. LibreOffice OMML).
    formula_pages: list[int] = []
    for pg in range(1, page_count + 1):
        if pg in fallback_set or pg in scanned_set:
            continue
        page = doc[pg - 1]
        raw_pg_text = page.get_text()
        bad_math = has_corrupted_math_glyphs(page)
        lost_body = has_lost_body_text(page, raw_pg_text)
        need_formula_img = bad_math or lost_body
        if not need_formula_img:
            frac_rects = find_stacked_fraction_rects(page)
            if frac_rects:
                saved_boxes = kept_box_rects_by_page.get(pg, [])
                if not (saved_boxes and all(rect_inside_any(fr, saved_boxes) for fr in frac_rects)):
                    need_formula_img = True
        if not need_formula_img:
            continue
        fn = f"page-{pg:02d}-formula.png"
        pw, ph = save_page_capped(page, out_dir / fn, args.dpi)
        kept_sizes.append({"file": fn, "width": pw, "height": ph, "page": pg, "fallback": False, "formula": True, "scanned": False})
        note = (
            "*Note: slide text appears missing from the PDF layer; check formulas and text against this image.*"
            if lost_body
            else "*Note: check formulas against this image.*"
        )
        page_extra_md.setdefault(pg, []).append(f"![Slide {pg} formulas]({fn})\n{note}")
        formula_pages.append(pg)

    doc.close()

    # Do not keep/emit individual diagram crops from slides that already have a full-page image
    # (scanned, fallback, or formula), unless a non-full-page slide shares that canonical duplicate.
    full_page_set = scanned_set | fallback_set | set(formula_pages)
    needed_by_non_full: set[str] = set()
    for raw_name, canon_name in rename_map.items():
        rpg, _ = parse_page_and_box(raw_name)
        if rpg is not None and rpg not in full_page_set:
            needed_by_non_full.add(canon_name)

    filtered_sizes: list[dict] = []
    for entry in kept_sizes:
        is_crop = not (entry["fallback"] or entry["formula"] or entry["scanned"])
        if is_crop and entry["page"] in full_page_set and entry["file"] not in needed_by_non_full:
            (out_dir / entry["file"]).unlink(missing_ok=True)
            continue
        if is_crop:
            cw, ch = cap_image_file(out_dir / entry["file"])
            entry = {**entry, "width": cw, "height": ch}
        filtered_sizes.append(entry)
    kept_sizes = filtered_sizes

    def is_protected_line(stripped: str) -> bool:
        # Never drop Markdown headings (slide titles), list items (Contents), or image links.
        return (
            stripped.startswith("#")
            or stripped.startswith("![")
            or bool(re.match(r"^([-*+]|\d+[.)])\s+", stripped))
        )

    def strip_header_footer_from_picture_line(line: str, pg: int) -> str:
        # Only strip when a full repeated header/footer line appears intact inside picture-text tags.
        if not repeated_hf_items:
            return line
        prefix = ""
        suffix = ""
        inner = line
        if "<!-- Start of picture text -->" in inner:
            idx = inner.index("<!-- Start of picture text -->") + len("<!-- Start of picture text -->")
            prefix, inner = inner[:idx], inner[idx:]
        if "<!-- End of picture text -->" in inner:
            idx = inner.index("<!-- End of picture text -->")
            inner, suffix = inner[:idx], inner[idx:]
        parts = re.split(r"(<br\s*/?>)", inner, flags=re.IGNORECASE)
        kept_parts: list[str] = []
        for part in parts:
            if re.fullmatch(r"<br\s*/?>", part, flags=re.IGNORECASE):
                kept_parts.append(part)
                continue
            norm = normalize_line(part)
            if norm and norm not in page_body_lines.get(pg, set()) and is_only_repeated_hf_items(norm, repeated_hf_items):
                continue
            kept_parts.append(part)
        cleaned = "".join(kept_parts)
        cleaned = re.sub(r"^(<br\s*/?>\s*)+", "", cleaned, flags=re.IGNORECASE)
        cleaned = re.sub(r"(<br\s*/?>\s*)+$", "", cleaned, flags=re.IGNORECASE)
        return prefix + cleaned + suffix

    total_imgs = len(kept_sizes)
    combined_pdf_pages = 0
    combined_pdf_bytes = 0
    combined_page_map: dict[str, int] = {}
    if args.combine_pdf and total_imgs > 0:
        print(f"PROGRESS: Packing {total_imgs} diagrams into {COMBINED_PDF_NAME}", flush=True)
        combined_pdf_pages, combined_pdf_bytes, combined_page_map = pack_images_to_pdf(out_dir, kept_sizes)

    def format_img_ref(alt: str, filename: str) -> str:
        if args.combine_pdf and filename in combined_page_map:
            pdf_pg = combined_page_map[filename]
            return f"**[{filename}]** *({COMBINED_PDF_NAME}, p. {pdf_pg})*"
        return f"![{alt}]({filename})"

    def replace_link(match: re.Match) -> str:
        alt = match.group(1)
        raw_target = match.group(2).strip().strip("<>")
        base = os.path.basename(raw_target.replace("\\", "/"))
        if base in rename_map:
            return format_img_ref(alt, rename_map[base])
        return ""

    # Assemble per-page Markdown with ## Slide N headings and inline fallback/formula/scanned images
    sections: list[str] = []
    removed_hf_count = 0
    restored_by_page: dict[str, list[str]] = {}
    for idx, ch in enumerate(chunks, 1):
        pg = idx
        text = ch.get("text", "")
        if pg in full_page_set:
            text = IMG_LINK_RE.sub("", text)
        else:
            text = IMG_LINK_RE.sub(replace_link, text)
        body_set = page_body_lines.get(pg, set())

        in_picture_text = False
        cleaned_lines: list[str] = []
        for raw_line in text.splitlines():
            stripped = raw_line.strip()
            if "<!-- Start of picture text -->" in stripped:
                in_picture_text = True
                cleaned_lines.append(strip_header_footer_from_picture_line(raw_line, pg))
                if "<!-- End of picture text -->" in stripped:
                    in_picture_text = False
                continue
            if "<!-- End of picture text -->" in stripped:
                in_picture_text = False
                cleaned_lines.append(strip_header_footer_from_picture_line(raw_line, pg))
                continue
            if in_picture_text:
                cleaned_lines.append(strip_header_footer_from_picture_line(raw_line, pg))
                continue
            if not is_protected_line(stripped) and repeated_hf_items:
                norm = normalize_line(raw_line)
                if norm and norm not in body_set and is_only_repeated_hf_items(norm, repeated_hf_items):
                    removed_hf_count += 1
                    continue
            cleaned_lines.append(raw_line)

        body = "\n".join(cleaned_lines)
        body = re.sub(r"\n{3,}", "\n\n", body).strip()

        # Reconcile any PDF text-layer lines dropped by pymupdf4llm (e.g. slide titles above big images).
        body, restored = reconcile_missing_lines(
            body,
            page_text_lines.get(pg, []),
            page_heights.get(pg, 0.0),
            body_set,
            repeated_hf_items,
            doc_median_font_size,
        )
        if restored:
            restored_by_page[str(pg)] = restored

        extras = [
            IMG_LINK_RE.sub(lambda m: format_img_ref(m.group(1), os.path.basename(m.group(2).strip().strip("<>"))), e)
            for e in page_extra_md.get(pg, [])
        ]
        parts = [f"## Slide {pg}"]
        if body:
            parts.append(body)
        parts.extend(extras)
        sections.append("\n\n".join(parts))

    md = "\n\n".join(sections).strip()
    prefix = ""
    if args.libreoffice_note:
        prefix += LIBREOFFICE_NOTE
    if total_imgs > 0:
        prefix += (COMBINED_HEADER_NOTE if args.combine_pdf else HEADER_NOTE)
    md = prefix + md + "\n"

    md_path = out_dir / f"{stem}.md"
    md_path.write_text(md, encoding="utf-8")

    summary = {
        "pages": page_count,
        "images": total_imgs,
        "dropped_dups": dropped_dups,
        "dropped_tiny": dropped_tiny,
        "removed_nav_lines": removed_hf_count,
        "restored_lines": restored_by_page,
        "fallback_pages": fallback_pages,
        "formula_pages": formula_pages,
        "scanned_pages": scanned_pages,
        "md_chars": len(md),
        "raw_chars": raw_text_len,
        "md_file": md_path.name,
        "image_details": kept_sizes,
        "combined_pdf": COMBINED_PDF_NAME if (args.combine_pdf and total_imgs > 0) else None,
        "combined_pdf_pages": combined_pdf_pages,
        "combined_pdf_bytes": combined_pdf_bytes,
    }
    print("RESULT:" + json.dumps(summary), flush=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
