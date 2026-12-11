"""Markdown is sanitised on the server (architecture.md 4.5)."""

from __future__ import annotations

import re
import uuid

import pytest

from app.core.markdown import attachment_ids, mentioned_user_ids, render
from app.templates import strip_unchanged


@pytest.mark.parametrize(
    "source",
    [
        "<script>alert(1)</script>",
        "<img src=x onerror=alert(1)>",
        "[click](javascript:alert(1))",
        "[click](JaVaScRiPt:alert(1))",
        '<a href="https://evil.example" onclick="x()">hi</a>',
        "![x](https://tracker.example/pixel.png)",
        "<iframe src='https://evil.example'></iframe>",
        "[data](data:text/html;base64,PHNjcmlwdD4=)",
        "<svg onload=alert(1)>",
    ],
)
def test_dangerous_markup_is_neutralised(source: str) -> None:
    """Dangerous text may remain as escaped text; no element or attribute may carry it."""
    tags = re.findall(r"<[a-zA-Z][^>]*>", render(source))
    allowed = {"p", "a", "br", "img", "span", "code", "pre", "strong", "em"}
    for tag in tags:
        name = re.match(r"<([a-zA-Z0-9]+)", tag).group(1).lower()  # type: ignore[union-attr]
        assert name in allowed, tag
        assert not re.search(r"\son\w+\s*=", tag, re.I), tag
        assert "javascript:" not in tag.lower() and "data:" not in tag.lower(), tag
        if name == "img":
            assert 'src="/api/v1/attachments/' in tag, tag


def test_links_are_safe_and_plain_urls_become_links() -> None:
    html = render("See https://example.com/page and [docs](https://example.org)")
    assert 'href="https://example.com/page"' in html
    assert html.count('rel="noopener noreferrer nofollow"') == 2


def test_attachments_point_at_the_download_route() -> None:
    attachment = uuid.uuid4()
    html = render(
        f"![screenshot](attachment:{attachment}) and [the brief](attachment:{attachment})"
    )
    assert f'src="/api/v1/attachments/{attachment}/content"' in html
    assert f'href="/api/v1/attachments/{attachment}/content"' in html
    assert attachment_ids(f"x attachment:{attachment} y") == {attachment}


def test_portal_rendering_uses_the_portal_download_route() -> None:
    attachment = uuid.uuid4()
    html = render(f"![s](attachment:{attachment})", portal=True)
    assert f'src="/api/v1/portal/attachments/{attachment}/content"' in html


def test_mentions_show_current_names_and_are_escaped() -> None:
    user = uuid.uuid4()
    source = f"Hi @[Old Name](user:{user})!"
    assert mentioned_user_ids(source) == {user}
    html = render(source, {user: "<b>New</b> Name"})
    assert f'data-user-id="{user}"' in html
    assert "@&lt;b&gt;New&lt;/b&gt; Name" in html


def test_line_breaks_tables_and_devanagari() -> None:
    html = render("पहिलो लाइन\nदोस्रो\n\n| a | b |\n|---|---|\n| १ | २ |")
    assert "<br" in html and "<table>" in html and "दोस्रो" in html


def test_unchanged_template_lines_are_not_indexed() -> None:
    body = "**What happened?**\n_Describe what went wrong._\n\nThe printer jams"
    assert strip_unchanged("bug", body).strip() == "The printer jams"
    assert strip_unchanged(None, body) == body


def test_only_short_texts_are_kept_in_the_render_cache() -> None:
    from app.core import markdown

    markdown._render_cached.cache_clear()
    short, long = "**short** text", "long text " * 2_000
    assert len(long) > markdown.CACHE_MAX_CHARS
    assert render(short) == render(short) == "<p><strong>short</strong> text</p>\n"
    assert render(long) == render(long)
    info = markdown._render_cached.cache_info()
    assert (info.currsize, info.hits) == (1, 1)
