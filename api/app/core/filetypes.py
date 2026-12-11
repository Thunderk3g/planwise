"""Upload type detection from file contents (architecture.md 4.4, D12).

Only these types are accepted: PNG, JPEG, GIF, WebP, PDF, plain text, CSV, DOCX, XLSX,
PPTX, ODT and ODS. The decision is made from the bytes, never from the name or the
browser's Content-Type. ZIP-based formats are opened: `[Content_Types].xml` marks Office
Open XML and the `mimetype` entry marks OpenDocument.

This replaces libmagic from the design: the allowlist is short, and plain signature
checks avoid a native library while rejecting the same things (HTML, SVG, scripts,
executables, archives).
"""

from __future__ import annotations

import zipfile
from dataclasses import dataclass
from pathlib import Path

SNIFF_BYTES = 8192


@dataclass(frozen=True)
class FileType:
    mime: str
    extension: str
    is_image: bool = False


PNG = FileType("image/png", "png", True)
JPEG = FileType("image/jpeg", "jpg", True)
GIF = FileType("image/gif", "gif", True)
WEBP = FileType("image/webp", "webp", True)
PDF = FileType("application/pdf", "pdf")
TEXT = FileType("text/plain; charset=utf-8", "txt")
CSV = FileType("text/csv; charset=utf-8", "csv")
DOCX = FileType("application/vnd.openxmlformats-officedocument.wordprocessingml.document", "docx")
XLSX = FileType("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "xlsx")
PPTX = FileType("application/vnd.openxmlformats-officedocument.presentationml.presentation", "pptx")
ODT = FileType("application/vnd.oasis.opendocument.text", "odt")
ODS = FileType("application/vnd.oasis.opendocument.spreadsheet", "ods")

_OOXML = {"word/": DOCX, "xl/": XLSX, "ppt/": PPTX}
_ODF = {ODT.mime: ODT, ODS.mime: ODS}
# Text that a browser could treat as markup is refused even with a .txt name.
_MARKUP_STARTS = (b"<!doctype", b"<html", b"<svg", b"<?xml", b"<script", b"<head", b"<body")


class UnsupportedFileError(Exception):
    def __init__(self, detected: str) -> None:
        super().__init__(detected)
        self.detected = detected


def _zip_type(path: Path) -> FileType:
    try:
        with zipfile.ZipFile(path) as archive:
            names = archive.namelist()
            if "[Content_Types].xml" in names:
                for prefix, kind in _OOXML.items():
                    if any(name.startswith(prefix) for name in names):
                        return kind
                raise UnsupportedFileError("zip/ooxml-other")
            if "mimetype" in names:
                # Only the first bytes: read() would unpack the whole entry into memory, and
                # a small upload can hold an entry that unpacks to gigabytes.
                with archive.open("mimetype") as member:
                    declared = member.read(100).decode("ascii", "replace").strip()
                if declared in _ODF:
                    return _ODF[declared]
                raise UnsupportedFileError(f"zip/odf:{declared}")
    except zipfile.BadZipFile as exc:
        raise UnsupportedFileError("zip/broken") from exc
    raise UnsupportedFileError("zip")


def _text_type(head: bytes, filename: str) -> FileType:
    sample = head.removeprefix(b"\xef\xbb\xbf")
    if b"\x00" in sample:
        raise UnsupportedFileError("binary")
    try:
        # A multi-byte character may be cut at the end of the sample.
        sample.decode("utf-8")
    except UnicodeDecodeError as exc:
        if exc.start < len(sample) - 4:
            raise UnsupportedFileError("text/not-utf8") from exc
    if sample.lstrip().lower().startswith(_MARKUP_STARTS):
        raise UnsupportedFileError("text/markup")
    return CSV if filename.lower().endswith(".csv") else TEXT


def detect(path: Path, filename: str) -> FileType:
    with path.open("rb") as handle:
        head = handle.read(SNIFF_BYTES)
    if not head:
        raise UnsupportedFileError("empty")
    if head.startswith(b"\x89PNG\r\n\x1a\n"):
        return PNG
    if head.startswith(b"\xff\xd8\xff"):
        return JPEG
    if head.startswith((b"GIF87a", b"GIF89a")):
        return GIF
    if head[:4] == b"RIFF" and head[8:12] == b"WEBP":
        return WEBP
    if head.startswith(b"%PDF-"):
        return PDF
    if head.startswith(b"PK\x03\x04"):
        return _zip_type(path)
    return _text_type(head, filename)


def safe_filename(name: str, kind: FileType) -> str:
    """Keep the person's name for the download, but make the extension match the content."""
    base = "".join(ch for ch in name if ch.isprintable() and ch not in '/\\"\r\n').strip(" .")
    base = base[:150] or "file"
    stem, dot, ext = base.rpartition(".")
    matches = ext.lower() == kind.extension or (kind is JPEG and ext.lower() == "jpeg")
    if dot and matches:
        return base
    return f"{stem if dot else base}.{kind.extension}"
