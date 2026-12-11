"""Markdown: stored as source, rendered on read and sanitised (architecture.md 4.5, D13).

- markdown-it-py with raw HTML off, then nh3 with a short allowlist.
- Mentions are stored as `@[Name](user:<uuid>)`; the current display name is shown.
- Files are stored as `attachment:<uuid>` and point at the authenticated download route.
  `<img>` is allowed only for that path.
- Links get rel="noopener noreferrer nofollow".
"""

from __future__ import annotations

import html
import re
import uuid
from functools import lru_cache

import nh3
from markdown_it import MarkdownIt

RENDERER_VERSION = 1

MENTION_RE = re.compile(r"@\[([^\]\n]{1,80})\]\(user:([0-9a-fA-F-]{36})\)")
ATTACHMENT_RE = re.compile(r"attachment:([0-9a-fA-F-]{36})")
_MENTION_LINK_RE = re.compile(r'@<a href="user:([0-9a-fA-F-]{36})">(.*?)</a>')
_MENTION_SPAN_RE = re.compile(r'<span class="mention" data-user-id="([0-9a-f-]{36})">[^<]*</span>')
ATTACHMENT_PATH = "/api/v1/attachments/"
# Requesters fetch ticket files through the portal route instead (docs/ticketing.md).
PORTAL_ATTACHMENT_PATH = "/api/v1/portal/attachments/"
_EMPTY_IMG_RE = re.compile(r"<img(?![^>]*\ssrc=)[^>]*>")

_md = MarkdownIt(
    "commonmark", {"html": False, "linkify": True, "typographer": False, "breaks": True}
).enable(["table", "strikethrough", "linkify"])

_TAGS = {
    "p", "br", "strong", "em", "del", "s", "code", "pre", "blockquote", "ul", "ol", "li",
    "h1", "h2", "h3", "h4", "h5", "h6", "hr", "a", "img", "table", "thead", "tbody", "tr",
    "th", "td", "span",
}  # fmt: skip
_ATTRIBUTES = {
    "a": {"href", "title"},
    "img": {"src", "alt", "title"},
    "span": {"data-user-id"},
    "ol": {"start"},
}


def _attribute_filter(tag: str, attribute: str, value: str) -> str | None:
    if tag == "img" and attribute == "src" and not value.startswith(ATTACHMENT_PATH):
        return None
    if tag == "span" and attribute == "data-user-id" and not re.fullmatch(r"[0-9a-f-]{36}", value):
        return None
    return value


def _rewrite_attachments(rendered: str) -> str:
    return re.sub(
        r'(src|href)="attachment:([0-9a-fA-F-]{36})"',
        lambda m: f'{m.group(1)}="{ATTACHMENT_PATH}{m.group(2).lower()}/content"',
        rendered,
    )


def _mention_spans(rendered: str) -> str:
    return _MENTION_LINK_RE.sub(
        lambda m: f'<span class="mention" data-user-id="{m.group(1).lower()}">@{m.group(2)}</span>',
        rendered,
    )


# Longer texts are rendered every time. Cached, 2,048 of them at the 200,000 characters the
# preview accepts would hold over a gigabyte in each API process.
CACHE_MAX_CHARS = 8_000


def _render(source: str) -> str:
    return _render_cached(source) if len(source) <= CACHE_MAX_CHARS else _render_now(source)


@lru_cache(maxsize=2048)
def _render_cached(source: str, version: int = RENDERER_VERSION) -> str:
    return _render_now(source)


def _render_now(source: str) -> str:
    rendered = _mention_spans(_rewrite_attachments(_md.render(source)))
    cleaned = nh3.clean(
        rendered,
        tags=_TAGS,
        attributes=_ATTRIBUTES,
        attribute_filter=_attribute_filter,
        allowed_classes={"span": {"mention"}},
        url_schemes={"http", "https", "mailto"},
        link_rel="noopener noreferrer nofollow",
    )
    # Images from anywhere else lost their src above; drop the empty tags (no tracking pixels).
    return _EMPTY_IMG_RE.sub("", cleaned)


def render(source: str, names: dict[uuid.UUID, str] | None = None, *, portal: bool = False) -> str:
    """Safe HTML for Markdown `source`, with mentions showing current display names.

    `portal`: file links and images point at the portal download route.
    """
    if not source.strip():
        return ""
    rendered = _render(source)
    if portal:
        rendered = rendered.replace(f'"{ATTACHMENT_PATH}', f'"{PORTAL_ATTACHMENT_PATH}')
    if not names:
        return rendered

    def name_for(match: re.Match[str]) -> str:
        user_id = uuid.UUID(match.group(1))
        label = names.get(user_id)
        if label is None:
            return match.group(0)
        return (
            f'<span class="mention" data-user-id="{user_id}">@{html.escape(label, quote=False)}'
            "</span>"
        )

    return _MENTION_SPAN_RE.sub(name_for, rendered)


def mentioned_user_ids(source: str) -> set[uuid.UUID]:
    found = set()
    for match in MENTION_RE.finditer(source or ""):
        try:
            found.add(uuid.UUID(match.group(2)))
        except ValueError:
            continue
    return found


def attachment_ids(source: str) -> set[uuid.UUID]:
    found = set()
    for match in ATTACHMENT_RE.finditer(source or ""):
        try:
            found.add(uuid.UUID(match.group(1)))
        except ValueError:
            continue
    return found
