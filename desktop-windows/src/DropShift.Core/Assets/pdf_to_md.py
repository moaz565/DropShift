#!/usr/bin/env python3
"""Convert a PDF to structured Markdown + filtered diagram images (flat folder) using PyMuPDF4LLM.

Usage:
    python pdf_to_md.py <input.pdf> <output_dir> [--dpi 150]
"""
import argparse
import hashlib
import json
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


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()


def parse_page_num(filename: str) -> int | None:
    # pymupdf4llm writes names like "<stem>.pdf-0008-03.png"
    m = re.search(r"-(\d{4})-\d+\.png$", filename, re.IGNORECASE)
    return int(m.group(1)) if m else None


def normalize_line(line: str) -> str:
    return re.sub(r"\s+", " ", line).strip()


def has_stacked_fraction(page: pymupdf.Page) -> bool:
    """Detect horizontal fraction bar segments that have text directly above AND below."""
    words = page.get_text("words")
    if not words:
        return False
    page_h = page.rect.height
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
                return True
    return False


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("input_pdf")
    parser.add_argument("output_dir")
    parser.add_argument("--dpi", type=int, default=150)
    parser.add_argument("--min-width", type=int, default=80)
    parser.add_argument("--min-height", type=int, default=60)
    parser.add_argument("--dup-threshold", type=int, default=3)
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

    keep_names: set[str] = set()
    kept_pages: set[int] = set()
    dropped_tiny_nondup_pages: set[int] = set()
    dropped_dups = 0
    dropped_tiny = 0

    for p in raw_imgs:
        name = p.name
        w, h = dims[name]
        is_dup = hash_counts[hashes[name]] >= args.dup_threshold
        is_tiny = (w < args.min_width) or (h < args.min_height)
        pg = parse_page_num(name)

        if is_dup:
            dropped_dups += 1
            p.unlink(missing_ok=True)
            continue
        if is_tiny:
            dropped_tiny += 1
            # Remember non-duplicate pages whose diagram crop was too small (possible missed diagram, like page 18)
            if pg is not None and not (w > 400 and h < 60):
                dropped_tiny_nondup_pages.add(pg)
            p.unlink(missing_ok=True)
            continue

        keep_names.add(name)
        if pg is not None:
            kept_pages.add(pg)

    # Rename kept images to clean page-XX-fig-Y.png (flat folder, no subfolders)
    per_page_idx: Counter[int] = Counter()
    rename_map: dict[str, str] = {}
    kept_sizes: list[dict] = []

    for old_name in sorted(keep_names):
        old_path = out_dir / old_name
        pg = parse_page_num(old_name) or 0
        per_page_idx[pg] += 1
        new_name = f"page-{pg:02d}-fig-{per_page_idx[pg]}.png"
        new_path = out_dir / new_name
        old_path.rename(new_path)
        rename_map[old_name] = new_name
        w, h = dims[old_name]
        kept_sizes.append({"file": new_name, "width": w, "height": h, "page": pg, "fallback": False, "formula": False})

    # Fallback: pages where non-duplicate, non-strip crops were all dropped as too small
    fallback_pages = sorted(p for p in dropped_tiny_nondup_pages if p not in kept_pages and 1 <= p <= page_count)
    fallback_set = set(fallback_pages)
    page_extra_md: dict[int, list[str]] = {}
    zoom = args.dpi / 72.0

    for pg in fallback_pages:
        page = doc[pg - 1]
        pm = page.get_pixmap(matrix=pymupdf.Matrix(zoom, zoom), alpha=False)
        fn = f"page-{pg:02d}-full.png"
        pm.save(str(out_dir / fn))
        kept_sizes.append({"file": fn, "width": pm.width, "height": pm.height, "page": pg, "fallback": True, "formula": False})
        page_extra_md.setdefault(pg, []).append(f"![Slide {pg} diagram]({fn})")
        pm = None

    # Stacked-fraction formula check: flag pages with fraction bars that don't already have a saved image
    formula_pages: list[int] = []
    for pg in range(1, page_count + 1):
        if pg in kept_pages or pg in fallback_set:
            continue
        page = doc[pg - 1]
        if has_stacked_fraction(page):
            pm = page.get_pixmap(matrix=pymupdf.Matrix(zoom, zoom), alpha=False)
            fn = f"page-{pg:02d}-formula.png"
            pm.save(str(out_dir / fn))
            kept_sizes.append({"file": fn, "width": pm.width, "height": pm.height, "page": pg, "fallback": False, "formula": True})
            page_extra_md.setdefault(pg, []).append(
                f"![Slide {pg} formulas]({fn})\n*Note: check formulas against this image.*"
            )
            formula_pages.append(pg)
            pm = None

    doc.close()

    # Count repeated header/navigation lines across pages (only for multi-page docs)
    line_page_freq: Counter[str] = Counter()
    if page_count >= 5:
        for ch in chunks:
            seen_on_page: set[str] = set()
            for raw_line in ch.get("text", "").splitlines():
                norm = normalize_line(raw_line)
                if not norm or norm.startswith("![") or norm.startswith("<!--") or norm.startswith("#"):
                    continue
                seen_on_page.add(norm)
            for norm in seen_on_page:
                line_page_freq[norm] += 1

    repeat_threshold = max(3, page_count // 4) if page_count >= 5 else page_count + 1
    repeated_lines = {line for line, cnt in line_page_freq.items() if cnt >= repeat_threshold}
    # Long repeating lines (e.g. slide navigation bars) may be wrapped or partially split on some slides.
    canonical_nav_bars = sorted(
        (line for line in repeated_lines if len(line) >= 40 and len(line.split()) >= 4),
        key=len,
        reverse=True,
    )

    def is_nav_fragment(norm: str) -> bool:
        if not norm:
            return False
        if norm in repeated_lines:
            return True
        if len(norm) >= 8 and any(norm in bar for bar in canonical_nav_bars):
            return True
        return False

    def is_protected_line(stripped: str) -> bool:
        # Never drop Markdown headings (slide titles), list items (Contents), or image links.
        return (
            stripped.startswith("#")
            or stripped.startswith("![")
            or bool(re.match(r"^([-*+]|\d+[.)])\s+", stripped))
        )

    def strip_nav_from_picture_line(line: str) -> str:
        updated = line
        for bar in canonical_nav_bars:
            if bar in normalize_line(updated):
                updated = re.sub(re.escape(bar).replace(r"\ ", r"\s+"), "", updated)
        updated = re.sub(r"^(<br>\s*)+", "", updated)
        updated = re.sub(r"(<br>\s*)+(?=<br>|<!-- End of picture text -->|$)", "", updated)
        return updated

    def replace_link(match: re.Match) -> str:
        alt = match.group(1)
        raw_target = match.group(2).strip().strip("<>")
        base = os.path.basename(raw_target.replace("\\", "/"))
        if base in rename_map:
            return f"![{alt}]({rename_map[base]})"
        return ""

    # Assemble per-page Markdown with ## Slide N headings and inline fallback/formula images
    sections: list[str] = []
    for idx, ch in enumerate(chunks, 1):
        pg = idx
        text = ch.get("text", "")
        text = IMG_LINK_RE.sub(replace_link, text)

        in_picture_text = False
        cleaned_lines: list[str] = []
        for raw_line in text.splitlines():
            stripped = raw_line.strip()
            if "<!-- Start of picture text -->" in stripped:
                in_picture_text = True
                cleaned_lines.append(strip_nav_from_picture_line(raw_line))
                continue
            if "<!-- End of picture text -->" in stripped:
                in_picture_text = False
                cleaned_lines.append(strip_nav_from_picture_line(raw_line))
                continue
            if in_picture_text:
                cleaned_lines.append(strip_nav_from_picture_line(raw_line))
                continue
            if not is_protected_line(stripped):
                norm = normalize_line(raw_line)
                if norm and is_nav_fragment(norm):
                    continue
            cleaned_lines.append(raw_line)

        body = "\n".join(cleaned_lines)
        body = re.sub(r"\n{3,}", "\n\n", body).strip()

        extras = page_extra_md.get(pg, [])
        parts = [f"## Slide {pg}"]
        if body:
            parts.append(body)
        parts.extend(extras)
        sections.append("\n\n".join(parts))

    md = "\n\n".join(sections).strip()
    total_imgs = len(kept_sizes)
    if total_imgs > 0:
        md = HEADER_NOTE + md
    md = md + "\n"

    md_path = out_dir / f"{stem}.md"
    md_path.write_text(md, encoding="utf-8")

    summary = {
        "pages": page_count,
        "images": total_imgs,
        "dropped_dups": dropped_dups,
        "dropped_tiny": dropped_tiny,
        "removed_nav_lines": len(repeated_lines),
        "fallback_pages": fallback_pages,
        "formula_pages": formula_pages,
        "md_chars": len(md),
        "raw_chars": raw_text_len,
        "md_file": md_path.name,
        "image_details": kept_sizes,
    }
    print("RESULT:" + json.dumps(summary), flush=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
