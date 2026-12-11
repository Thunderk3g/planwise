"""Uploads and downloads (architecture.md 4.4)."""

from __future__ import annotations

import io
import uuid
import zipfile
from datetime import UTC, datetime, timedelta
from pathlib import Path
from urllib.parse import quote

import pytest
from fastapi import FastAPI
from sqlalchemy import select, update
from sqlalchemy.orm import Session

from app.models import Attachment
from app.services.attachments import sweep_staged
from tests.conftest import make_settings
from tests.helpers import Api, make_project, make_user, signed_in

PNG = b"\x89PNG\r\n\x1a\n" + b"\x00" * 64


def _zip(entries: dict[str, bytes]) -> bytes:
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w") as archive:
        for name, data in entries.items():
            archive.writestr(name, data)
    return buffer.getvalue()


def upload(api: Api, content: bytes, name: str, project: str = "MKT"):
    return api.post(
        f"/projects/{project}/uploads",
        content=content,
        headers={"X-Filename": quote(name), "Content-Type": "application/octet-stream"},
    )


@pytest.fixture
def people(app: FastAPI, db: Session):
    asha = make_user(db, "asha@example.com")
    bikash = make_user(db, "bikash@example.com")
    viewer = make_user(db, "viewer@example.com")
    make_project(db, "MKT", {asha: "member", bikash: "member", viewer: "viewer"})
    return signed_in(app, asha), signed_in(app, bikash), signed_in(app, viewer)


@pytest.mark.parametrize(
    ("content", "name", "mime"),
    [
        (PNG, "shot.png", "image/png"),
        (b"\xff\xd8\xff\xe0" + b"\x00" * 20, "photo.jpeg", "image/jpeg"),
        (b"GIF89a" + b"\x00" * 20, "a.gif", "image/gif"),
        (b"RIFF\x00\x00\x00\x00WEBPVP8 ", "a.webp", "image/webp"),
        (b"%PDF-1.7\n", "brief.pdf", "application/pdf"),
        ("नमस्ते, plain text".encode(), "notes.txt", "text/plain"),
        (b"a,b\n1,2\n", "sheet.csv", "text/csv"),
        (
            _zip({"[Content_Types].xml": b"<x/>", "word/document.xml": b"<x/>"}),
            "doc.docx",
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ),
        (
            _zip({"[Content_Types].xml": b"<x/>", "xl/workbook.xml": b"<x/>"}),
            "book.xlsx",
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ),
        (
            _zip({"mimetype": b"application/vnd.oasis.opendocument.text"}),
            "doc.odt",
            "application/vnd.oasis.opendocument.text",
        ),
    ],
)
def test_allowed_types_are_detected_from_content(
    people, content: bytes, name: str, mime: str
) -> None:
    asha, *_ = people
    response = upload(asha, content, name)
    assert response.status_code == 201, response.text
    assert response.json()["mime_type"] == mime
    assert response.json()["state"] == "staged"


@pytest.mark.parametrize(
    ("content", "name"),
    [
        (b"<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>", "pic.png"),
        (b"<!DOCTYPE html><html><script>x</script>", "notes.txt"),
        (b"MZ\x90\x00\x03" + b"\x00" * 50, "setup.exe"),
        (_zip({"payload.js": b"x"}), "archive.zip"),
        (b"\x00\x00\x00\x18ftypmp42", "video.mp4"),
        (b"", "empty.txt"),
    ],
)
def test_other_types_are_refused(people, content: bytes, name: str) -> None:
    asha, *_ = people
    response = upload(asha, content, name)
    assert response.status_code == 415, response.text


def test_names_are_kept_but_the_extension_follows_the_content(people) -> None:
    asha, *_ = people
    assert upload(asha, PNG, "report.pdf").json()["filename"] == "report.png"
    assert upload(asha, PNG, "स्क्रिनसट.png").json()["filename"] == "स्क्रिनसट.png"


def test_staged_files_are_private_until_claimed_by_a_description(people) -> None:
    asha, bikash, viewer = people
    staged = upload(asha, PNG, "shot.png").json()
    assert asha.get(f"/attachments/{staged['id']}/content").status_code == 200
    assert bikash.get(f"/attachments/{staged['id']}/content").status_code == 404
    issue = asha.post(
        "/projects/MKT/issues", json={"title": "Bug", "description_md": staged["markdown"]}
    ).json()
    assert f'src="/api/v1/attachments/{staged["id"]}/content"' in issue["description_html"]
    response = viewer.get(f"/attachments/{staged['id']}/content")
    assert response.status_code == 200
    assert response.headers["content-disposition"].startswith("attachment;")
    assert response.headers["content-security-policy"] == "sandbox"
    assert response.headers["x-content-type-options"] == "nosniff"
    assert response.headers["content-type"] == "image/png"
    assert response.content == PNG
    listed = viewer.get(f"/issues/{issue['key']}/attachments").json()
    assert [a["filename"] for a in listed] == ["shot.png"]
    history = asha.get(f"/issues/{issue['key']}/history").json()
    assert any(e["kind"] == "attachment_added" for e in history)


def test_someone_else_cannot_claim_my_upload(people) -> None:
    asha, bikash, _ = people
    staged = upload(asha, PNG, "shot.png").json()
    issue = bikash.post("/projects/MKT/issues", json={"title": "x"}).json()
    response = bikash.post(
        f"/issues/{issue['key']}/attachments", json={"attachment_ids": [staged["id"]]}
    )
    assert response.status_code == 422


def test_attach_button_comments_and_deletion(people, settings) -> None:
    asha, bikash, _ = people
    issue = asha.post("/projects/MKT/issues", json={"title": "x"}).json()
    staged = upload(asha, b"%PDF-1.4\n", "brief.pdf").json()
    attached = asha.post(
        f"/issues/{issue['key']}/attachments", json={"attachment_ids": [staged["id"]]}
    )
    assert attached.status_code == 200 and attached.json()[0]["state"] == "attached"
    assert bikash.delete(f"/attachments/{staged['id']}").status_code == 403
    assert asha.delete(f"/attachments/{staged['id']}").status_code == 204
    gone = asha.get(f"/attachments/{staged['id']}/content")
    assert gone.status_code == 410
    on_comment = upload(bikash, PNG, "c.png").json()
    comment = bikash.post(
        f"/issues/{issue['key']}/comments", json={"body_md": on_comment["markdown"]}
    ).json()
    assert comment["attachments"][0]["id"] == on_comment["id"]
    bikash.delete(f"/comments/{comment['id']}")
    assert asha.get(f"/attachments/{on_comment['id']}/content").status_code == 410


def test_missing_files_answer_410(people, db: Session, settings) -> None:
    asha, *_ = people
    staged = upload(asha, PNG, "shot.png").json()
    row = db.get(Attachment, staged["id"])
    assert row is not None
    (Path(settings.attachments_dir) / row.storage_key).unlink()
    assert asha.get(f"/attachments/{staged['id']}/content").status_code == 410


def test_uploads_stop_at_25_mb(people) -> None:
    asha, *_ = people
    big = b"%PDF-1.4\n" + b"0" * (25 * 1024 * 1024)
    assert upload(asha, big, "big.pdf").status_code == 413


def test_type_check_reads_only_the_start_of_a_zip_entry(tmp_path: Path) -> None:
    """An OpenDocument look-alike whose `mimetype` entry unpacks to 64 MB."""
    import tracemalloc

    from app.core.filetypes import detect

    bomb = tmp_path / "bomb.odt"
    with zipfile.ZipFile(bomb, "w", zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("mimetype", b"application/vnd.oasis.opendocument.text" + b" " * 2**26)
    assert bomb.stat().st_size < 200_000
    tracemalloc.start()
    try:
        assert detect(bomb, "bomb.odt").mime == "application/vnd.oasis.opendocument.text"
        peak = tracemalloc.get_traced_memory()[1]
    finally:
        tracemalloc.stop()
    assert peak < 8 * 2**20


def test_no_database_connection_is_held_while_a_file_arrives(
    app: FastAPI, people, monkeypatch: pytest.MonkeyPatch
) -> None:
    """A slow upload must not keep one of the pool's few connections (or leave a transaction
    idle until Postgres ends it)."""
    from app.services import attachments as files

    asha, *_ = people
    held: list[int] = []
    receive = files.receive_to_temp

    async def watched(settings, chunks):
        held.append(app.state.db.engine.pool.checkedout())
        return await receive(settings, chunks)

    monkeypatch.setattr(files, "receive_to_temp", watched)
    assert upload(asha, PNG, "shot.png").status_code == 201
    assert held == [0]


def test_daily_cap_and_disk_guard(app: FastAPI, db: Session) -> None:
    from app.main import create_app

    user = make_user(db, "asha@example.com")
    make_project(db, "MKT", {user: "member"})
    capped = signed_in(create_app(make_settings(upload_daily_cap_bytes=10)), user)
    assert upload(capped, PNG, "a.png").status_code == 201
    assert upload(capped, PNG, "b.png").status_code == 429
    full = signed_in(create_app(make_settings(disk_min_free_ratio=1.0)), user)
    assert upload(full, PNG, "c.png").status_code == 507


def test_viewers_cannot_upload(people) -> None:
    *_, viewer = people
    assert upload(viewer, PNG, "a.png").status_code == 403


def test_sweep_removes_unclaimed_uploads(people, db: Session, settings) -> None:
    asha, *_ = people
    staged = upload(asha, PNG, "old.png").json()
    kept = upload(asha, PNG, "new.png").json()
    db.execute(
        update(Attachment)
        .where(Attachment.id == staged["id"])
        .values(created_at=datetime.now(UTC) - timedelta(hours=25))
    )
    db.commit()
    assert sweep_staged(db, settings) == 1
    db.commit()
    assert set(db.scalars(select(Attachment.id))) == {uuid.UUID(kept["id"])}
