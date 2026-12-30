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
COMBINED_PAGE_W = 1072
COMBINED_PAGE_H = 1072
COMBINED_MARGIN = 16
COMBINED_GAP_X = 16
COMBINED_GAP_Y = 16
COMBINED_LABEL_H = 18
COMBINED_FONT_SIZE = 12
HEADER_FRAC = 0.20  # top 20% of page counts as header zone
FOOTER_FRAC = 0.88  # bottom 12% of page counts as footer zone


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


def find_stacked_fraction_rects(page: pymupdf.Page) -> list[pymupdf.Rect]:
    """Return bounding rects of horizontal fraction bars that have text directly above AND below."""
    words = page.get_text("words")
    if not words:
        return []
    page_h = page.rect.height
    rects: list[pymupdf.Rect] = []
    for d in page.get_drawings():
        r = d.get("rect")
        if not r:
            continue
        if r.height <= 2.0 and 6 <= r.width <= 300 and 80 < r.y0 < page_h - 30:
            above = any(
                r.x0 - 4 <= (wx0 + wx1) / 2 <= r.x1 + 4 and r.y0 - 22 <= wy1 <= r.y0 + 3
                for wx0, wy0, wx1, wy1, *_ in words
            )
            below = any(
                r.x0 - 4 <= (wx0 + wx1) / 2 <= r.x1 + 4 and r.y1 - 3 <= wy0 <= r.y1 + 22
                for wx0, wy0, wx1, wy1, *_ in words
            )
            if above and below:
                rects.append(pymupdf.Rect(r.x0 - 2, r.y0 - 12, r.x1 + 2, r.y1 + 12))
    return rects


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

    print(f"PROGRESS: Extracting Markdown and figures ({page_count} pages)", flush=True)
    chunks = pymupdf4llm.to_markdown(
        str(pdf_path),
        write_images=True,
        image_path=str(out_dir),
        image_format="png",
        dpi=args.dpi,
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

    # Fix 1: drop tiny/thin strips first, then for repeated NON-TINY images keep ONE copy
    # and link every slide that used it to that single kept file.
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
        is_tiny = (w < args.min_width) or (h < args.min_height)
        hval = hashes[name]

        # Skip individual image crops from scanned pages (whole page is saved cleanly as page-XX-scanned.png)
        if pg is not None and pg in scanned_set:
            p.unlink(missing_ok=True)
            continue

        if is_tiny:
            dropped_tiny += 1
            is_dup = hash_counts[hval] >= args.dup_threshold
            if not is_dup and pg is not None and not (w > 400 and h < 60):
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

    # Save scanned pages (pages with no text but image/drawing content)
    page_extra_md: dict[int, list[str]] = {}
    zoom = args.dpi / 72.0
    for pg in scanned_pages:
        page = doc[pg - 1]
        pm = page.get_pixmap(matrix=pymupdf.Matrix(zoom, zoom), alpha=False)
        fn = f"page-{pg:02d}-scanned.png"
        pm.save(str(out_dir / fn))
        kept_sizes.append({"file": fn, "width": pm.width, "height": pm.height, "page": pg, "fallback": False, "formula": False, "scanned": True})
        page_extra_md.setdefault(pg, []).append(
            f"![Slide {pg} (scanned page)]({fn})\n*Note: This page appears to be scanned (no selectable text found; OCR is not enabled).*"
        )
        pm = None

    # Fallback: pages where non-duplicate, non-strip crops were all dropped as too small
    fallback_pages = sorted(
        p for p in dropped_tiny_nondup_pages
        if p not in kept_pages and p not in scanned_set and 1 <= p <= page_count
    )
    fallback_set = set(fallback_pages)
    for pg in fallback_pages:
        page = doc[pg - 1]
        pm = page.get_pixmap(matrix=pymupdf.Matrix(zoom, zoom), alpha=False)
        fn = f"page-{pg:02d}-full.png"
        pm.save(str(out_dir / fn))
        kept_sizes.append({"file": fn, "width": pm.width, "height": pm.height, "page": pg, "fallback": True, "formula": False, "scanned": False})
        page_extra_md.setdefault(pg, []).append(f"![Slide {pg} diagram]({fn})")
        pm = None

    # Fix 3: stacked-fraction formula check runs even if the page already has a diagram,
    # unless every detected fraction rect is inside a saved image bbox on that page.
    formula_pages: list[int] = []
    for pg in range(1, page_count + 1):
        if pg in fallback_set or pg in scanned_set:
            continue
        page = doc[pg - 1]
        frac_rects = find_stacked_fraction_rects(page)
        if not frac_rects:
            continue
        saved_boxes = kept_box_rects_by_page.get(pg, [])
        if saved_boxes and all(rect_inside_any(fr, saved_boxes) for fr in frac_rects):
            continue
        pm = page.get_pixmap(matrix=pymupdf.Matrix(zoom, zoom), alpha=False)
        fn = f"page-{pg:02d}-formula.png"
        pm.save(str(out_dir / fn))
        kept_sizes.append({"file": fn, "width": pm.width, "height": pm.height, "page": pg, "fallback": False, "formula": True, "scanned": False})
        page_extra_md.setdefault(pg, []).append(
            f"![Slide {pg} formulas]({fn})\n*Note: check formulas against this image.*"
        )
        formula_pages.append(pg)
        pm = None

    doc.close()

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
    for idx, ch in enumerate(chunks, 1):
        pg = idx
        text = ch.get("text", "")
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
    if total_imgs > 0:
        md = (COMBINED_HEADER_NOTE if args.combine_pdf else HEADER_NOTE) + md
    md = md + "\n"

    md_path = out_dir / f"{stem}.md"
    md_path.write_text(md, encoding="utf-8")

    summary = {
        "pages": page_count,
        "images": total_imgs,
        "dropped_dups": dropped_dups,
        "dropped_tiny": dropped_tiny,
        "removed_nav_lines": removed_hf_count,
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
