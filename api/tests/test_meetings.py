"""The optional Meetings and AI feature: settings and keys, recording upload, the worker
pipeline (with real ffmpeg and fake outside services), proposed tasks and AI drafting."""

from __future__ import annotations

import io
import json
import math
import shutil
import struct
import uuid
import wave
from collections.abc import Callable, Iterator
from datetime import timedelta
from pathlib import Path
from typing import Any

import httpx2
import pytest
from fastapi import FastAPI
from sqlalchemy import event, select, update
from sqlalchemy.orm import Session

from app.config import Settings
from app.core.secretbox import open_secret, seal_secret
from app.db import Database
from app.integrations import http, llm, speech
from app.integrations.http import ProviderError
from app.jobs import meetings as job
from app.models import (
    AiUsage,
    AuditEvent,
    IntegrationSetting,
    Issue,
    Meeting,
    MeetingPiece,
    TaskList,
    User,
)
from app.services import meetings as service
from app.services.common import utcnow
from tests.helpers import Api, error_code, make_project, make_user, signed_in

SPEECH_KEY = "sk-speech-key-1234"
AI_KEY = "sk-ai-key-5678"

MINUTES = {
    "summary": "The team agreed the launch date.",
    "minutes_markdown": "## Discussed\n- Launch plan\n\n## Decided\n- Launch on the 15th",
    "decisions": ["Launch on 15 December."],
    "tasks": [
        {
            "title": "Send the launch checklist",
            "description": "Share the checklist with the whole team.",
            "owner": "Asha",
            "owner_spoken": "Asha",
            "due_date": "2026-12-11",
            "due_spoken": "by Friday",
            "task_list": "Launch",
            "priority": 2,
            "quote": "[00:29] Asha will send the checklist by Friday.",
        },
        {
            "title": "Book the hall",
            "description": "",
            "owner": "Somebody Else",
            "owner_spoken": "Somebody",
            "due_date": "soon",
            "due_spoken": "soon",
            "task_list": "",
            "priority": 9,
            "quote": "",
        },
    ],
}


def tone(seconds: float) -> bytes:
    buffer = io.BytesIO()
    with wave.open(buffer, "wb") as out:
        out.setnchannels(1)
        out.setsampwidth(2)
        out.setframerate(16000)
        out.writeframes(
            b"".join(
                struct.pack("<h", int(3000 * math.sin(2 * math.pi * 330 * i / 16000)))
                for i in range(int(16000 * seconds))
            )
        )
    return buffer.getvalue()


class Outside:
    """Stands in for every outside service. Records what Planwise sent."""

    def __init__(self) -> None:
        self.calls: list[httpx2.Request] = []
        self.speech_status = 200
        self.chat_status = 200
        self.chat_answers: list[str] = []
        self.heard = "नमस्ते, launch plan"

    def __call__(self, request: httpx2.Request) -> httpx2.Response:
        self.calls.append(request)
        path = request.url.path
        if path.endswith("/speech-to-text"):
            if self.speech_status != 200:
                return httpx2.Response(self.speech_status, json={"error": {"message": "no"}})
            return httpx2.Response(200, json={"transcript": self.heard})
        if path.endswith("/audio/transcriptions"):
            return httpx2.Response(200, json={"text": "hello from whisper"})
        if path.endswith("/v1/messages"):
            body = json.loads(request.content)
            text = '{"ok": true}' if "output_config" in body else "Claude says hello"
            return httpx2.Response(
                200,
                json={
                    "id": "msg_1",
                    "type": "message",
                    "role": "assistant",
                    "model": body["model"],
                    "content": [{"type": "text", "text": text}],
                    "stop_reason": "end_turn",
                    "stop_sequence": None,
                    "usage": {"input_tokens": 11, "output_tokens": 7},
                },
            )
        if path.endswith("/chat/completions"):
            if self.chat_status != 200:
                return httpx2.Response(
                    self.chat_status, json={"error": {"message": f"bad {AI_KEY} request"}}
                )
            body = json.loads(request.content)
            if self.chat_answers:
                text = self.chat_answers.pop(0)
            elif "JSON Schema" in body["messages"][0]["content"]:
                text = json.dumps(MINUTES)
            else:
                text = "[00:00] नमस्ते, launch plan (corrected)"
            return httpx2.Response(
                200,
                json={
                    "choices": [{"message": {"content": text}, "finish_reason": "stop"}],
                    "usage": {"prompt_tokens": 100, "completion_tokens": 40},
                },
            )
        return httpx2.Response(404, json={"error": {"message": "unknown path"}})

    def paths(self) -> list[str]:
        return [f"{call.url.host}{call.url.path}" for call in self.calls]

    def count(self, ending: str) -> int:
        return len([call for call in self.calls if call.url.path.endswith(ending)])


@pytest.fixture
def outside(monkeypatch: pytest.MonkeyPatch) -> Outside:
    fake = Outside()
    monkeypatch.setattr(http, "TRANSPORT", httpx2.MockTransport(fake))
    return fake


@pytest.fixture(autouse=True)
def _clean_recordings(settings: Settings) -> Iterator[None]:
    yield
    shutil.rmtree(settings.meetings_dir, ignore_errors=True)


@pytest.fixture
def team(app: FastAPI, db: Session) -> dict[str, Any]:
    admin = make_user(db, "admin@example.com", "Admin", is_admin=True)
    asha = make_user(db, "asha@example.com", "Asha")
    binod = make_user(db, "binod@example.com", "Binod")
    project = make_project(db, "MKT", {asha: "member", binod: "member"})
    launch = TaskList(project_id=project.id, name="Launch")
    db.add(launch)
    db.commit()
    return {
        "admin": signed_in(app, admin),
        "asha": asha,
        "binod": binod,
        "project": project,
        "launch": launch,
    }


def set_up(admin: Api, ai_provider: str = "sarvam", ai_model: str = "sarvam-105b") -> None:
    saved = admin.put(
        "/admin/integrations/speech",
        json={"provider": "sarvam", "model": "", "api_key": SPEECH_KEY, "mode": "codemix"},
    )
    assert saved.status_code == 200, saved.text
    saved = admin.put(
        "/admin/integrations/ai",
        json={"provider": ai_provider, "model": ai_model, "api_key": AI_KEY},
    )
    assert saved.status_code == 200, saved.text


def new_meeting(api: Api, **extra: Any) -> dict[str, Any]:
    body = {"title": "Weekly sync", "language": "ne-IN", "source": "upload", "consent": True}
    body.update(extra)
    response = api.post("/projects/MKT/meetings", json=body)
    assert response.status_code == 201, response.text
    return dict(response.json())


def send(api: Api, meeting_id: str, seq: int, data: bytes) -> Any:
    return api.post(
        f"/projects/MKT/meetings/{meeting_id}/parts/{seq}",
        content=data,
        headers={"Content-Type": "application/octet-stream"},
    )


def upload(api: Api, audio: bytes, **extra: Any) -> str:
    meeting = new_meeting(api, **extra)
    size = 400_000
    for seq, start in enumerate(range(0, len(audio), size)):
        assert send(api, meeting["id"], seq, audio[start : start + size]).status_code == 200
    finished = api.post(f"/projects/MKT/meetings/{meeting['id']}/finish")
    assert finished.json()["status"] == "queued"
    return str(meeting["id"])


def run(database: Database, settings: Settings, times: int = 12) -> None:
    for _ in range(times):
        if not job.run_slice(database, settings):
            return


# --- keys and settings -------------------------------------------------------------------


def test_secretbox_round_trip_and_wrong_key() -> None:
    sealed = seal_secret("server-secret", "sk-live-123")
    assert b"sk-live-123" not in sealed
    assert open_secret("server-secret", sealed) == "sk-live-123"
    assert open_secret("another-secret", sealed) is None
    assert open_secret("server-secret", None) is None
    assert open_secret("server-secret", b"not a token") is None


def test_admin_saves_keys_and_they_are_never_sent_back(
    team: dict[str, Any], db: Session, outside: Outside
) -> None:
    admin: Api = team["admin"]
    before = admin.get("/admin/integrations").json()
    assert before["meetings_ready"] is False and before["speech"]["key_set"] is False
    assert {p["id"] for p in before["ai_providers"]} == {
        "anthropic", "openai", "gemini", "xai", "sarvam",
    }  # fmt: skip
    set_up(admin)
    after = admin.get("/admin/integrations")
    assert SPEECH_KEY not in after.text and AI_KEY not in after.text
    body = after.json()
    assert body["meetings_ready"] is True
    assert body["speech"]["provider"] == "sarvam" and body["speech"]["model"] == "saaras:v4"
    assert body["speech"]["key_set"] is True and body["speech"]["key_hint"] == "1234"
    assert body["speech"]["options"] == {"mode": "codemix"}
    assert body["ai"]["updated_by"]["display_name"] == "Admin"
    stored = db.get(IntegrationSetting, "ai")
    assert stored is not None and AI_KEY.encode() not in bytes(stored.secret or b"")
    events = db.scalars(select(AuditEvent).where(AuditEvent.action == "integration.saved")).all()
    assert len(events) == 2
    assert all(AI_KEY not in json.dumps(e.details) for e in events)
    # Changing the model keeps the key; changing the service needs a new one.
    same = admin.put("/admin/integrations/ai", json={"provider": "sarvam", "model": "m2"})
    assert same.status_code == 200 and same.json()["ai"]["key_set"] is True
    for bad in (
        {"provider": "openai", "model": "gpt"},
        {"provider": "nope", "api_key": AI_KEY},
        {"provider": "openai", "api_key": AI_KEY},  # OpenAI has no default model
    ):
        assert admin.put("/admin/integrations/ai", json=bad).status_code == 422, bad
    for bad in (
        {"provider": "sarvam", "api_key": "short"},
        {"provider": "sarvam", "api_key": SPEECH_KEY, "mode": "sing"},
    ):
        assert admin.put("/admin/integrations/speech", json=bad).status_code == 422, bad


def test_test_button_reports_what_the_service_said(team: dict[str, Any], outside: Outside) -> None:
    admin: Api = team["admin"]
    assert admin.post("/admin/integrations/ai/test").json()["code"] == "not_set"
    set_up(admin)
    assert admin.post("/admin/integrations/speech/test").json()["ok"] is True
    assert admin.post("/admin/integrations/ai/test").json()["ok"] is True
    assert "api.sarvam.ai/speech-to-text" in outside.paths()
    assert outside.calls[0].headers["api-subscription-key"] == SPEECH_KEY
    outside.speech_status = 401
    rejected = admin.post("/admin/integrations/speech/test").json()
    assert rejected["ok"] is False and rejected["code"] == "key_rejected"
    outside.chat_status = 402
    broke = admin.post("/admin/integrations/ai/test").json()
    assert broke["code"] == "no_credit" and AI_KEY not in broke["message"]
    usage = admin.get("/admin/integrations").json()["usage"]
    assert usage["calls"] == 2 and usage["input_tokens"] == 100


def test_limits_and_removal(team: dict[str, Any], outside: Outside) -> None:
    admin: Api = team["admin"]
    set_up(admin)
    assert admin.get("/admin/integrations").json()["limits"] == {
        "audio_retention_days": 14, "monthly_audio_hours": 40, "daily_drafts": 30,
    }  # fmt: skip
    saved = admin.put("/admin/integrations/limits", json={"audio_retention_days": 0})
    assert saved.json()["limits"]["audio_retention_days"] == 0
    assert saved.json()["limits"]["daily_drafts"] == 30
    too_low = admin.put("/admin/integrations/limits", json={"monthly_audio_hours": -1})
    assert too_low.status_code == 422
    removed = admin.delete("/admin/integrations/speech").json()
    assert removed["speech"]["key_set"] is False and removed["meetings_ready"] is False
    assert removed["ai_ready"] is True
    assert admin.delete("/admin/integrations/speech").status_code == 200


def test_a_key_that_cannot_be_decrypted_switches_the_feature_off(
    team: dict[str, Any], db: Session, outside: Outside
) -> None:
    admin: Api = team["admin"]
    set_up(admin)
    row = db.get(IntegrationSetting, "ai")
    assert row is not None
    row.secret = seal_secret("a different PLANWISE_SECRET_KEY", AI_KEY)
    db.commit()
    body = admin.get("/admin/integrations").json()
    assert body["ai"]["key_set"] is False and body["ai"]["key_unreadable"] is True
    assert body["ai_ready"] is False
    assert admin.get("/auth/me").json()["ai"] == {
        "access": True, "ai_ready": False, "meetings_ready": False,
    }  # fmt: skip


def test_admin_names_who_may_use_the_feature(
    app: FastAPI, team: dict[str, Any], db: Session, outside: Outside
) -> None:
    admin: Api = team["admin"]
    set_up(admin)
    asha = signed_in(app, team["asha"])
    assert asha.get("/auth/me").json()["ai"]["access"] is False
    assert asha.get("/projects/MKT/meetings").status_code == 403
    granted = admin.patch(f"/admin/users/{team['asha'].id}", json={"ai_access": True})
    assert granted.json()["ai_access"] is True
    listed = {u["email"]: u["ai_access"] for u in admin.get("/admin/users").json()["users"]}
    assert listed["asha@example.com"] is True and listed["binod@example.com"] is False
    assert asha.get("/auth/me").json()["ai"] == {
        "access": True, "ai_ready": True, "meetings_ready": True,
    }  # fmt: skip
    assert asha.get("/projects/MKT/meetings").json()["ready"] is True
    admin.patch(f"/admin/users/{team['asha'].id}", json={"ai_access": False})
    assert asha.get("/projects/MKT/meetings").status_code == 403
    actions = db.scalars(select(AuditEvent.action)).all()
    assert "user.ai_access_granted" in actions and "user.ai_access_removed" in actions


# --- recording and upload ----------------------------------------------------------------


def test_meetings_are_off_until_both_keys_exist(team: dict[str, Any], outside: Outside) -> None:
    admin: Api = team["admin"]
    listing = admin.get("/projects/MKT/meetings").json()
    assert listing["ready"] is False and listing["meetings"] == []
    refused = admin.post(
        "/projects/MKT/meetings", json={"title": "Sync", "consent": True, "source": "upload"}
    )
    assert refused.status_code == 409 and error_code(refused) == "feature_off"


def test_create_needs_consent_and_valid_choices(team: dict[str, Any], outside: Outside) -> None:
    admin: Api = team["admin"]
    set_up(admin)
    for body in (
        {"title": "Sync", "source": "upload"},
        {"title": " ", "consent": True},
        {"title": "Sync", "consent": True, "language": "xx"},
        {"title": "Sync", "consent": True, "minutes_language": "fr"},
    ):
        assert admin.post("/projects/MKT/meetings", json=body).status_code == 422, body
    meeting = new_meeting(admin)
    assert meeting["status"] == "uploading" and meeting["created_by"]["display_name"] == "Admin"
    services = admin.get("/projects/MKT/meetings").json()["services"]
    assert services == {"speech": "Sarvam", "ai": "Sarvam"}


def test_parts_arrive_in_order(team: dict[str, Any], settings: Settings, outside: Outside) -> None:
    admin: Api = team["admin"]
    set_up(admin)
    meeting_id = new_meeting(admin)["id"]
    base = f"/projects/MKT/meetings/{meeting_id}"
    assert admin.post(f"{base}/finish").status_code == 409
    assert send(admin, meeting_id, 0, b"<html>not a recording</html>").status_code == 415
    assert send(admin, meeting_id, 0, b"").status_code == 400
    audio = tone(2)
    assert send(admin, meeting_id, 0, audio[:30_000]).json() == {"next_seq": 1}
    assert send(admin, meeting_id, 0, audio[:30_000]).json() == {"next_seq": 1}  # sent twice
    gap = send(admin, meeting_id, 5, audio[30_000:])
    assert gap.status_code == 409 and gap.json()["error"]["details"] == {"next_seq": 1}
    assert send(admin, meeting_id, 1, audio[30_000:]).json() == {"next_seq": 2}
    parts = service.folder(settings, uuid.UUID(meeting_id)) / "parts"
    assert sorted(p.name for p in parts.iterdir()) == ["000000.part", "000001.part"]
    assert admin.post(f"{base}/finish").json()["stage"] == "audio"
    assert send(admin, meeting_id, 2, b"more").status_code == 409
    assert admin.post(f"{base}/finish").status_code == 409


def test_parts_do_not_use_up_the_write_limit(
    team: dict[str, Any], outside: Outside, monkeypatch: pytest.MonkeyPatch
) -> None:
    """A long recording is hundreds of parts: they have their own limit, and other changes
    by the same person still go through while it uploads."""
    admin: Api = team["admin"]
    set_up(admin)
    meeting_id = new_meeting(admin)["id"]
    # Three ordinary writes so far (two keys saved, the meeting created); allow two more.
    monkeypatch.setattr("app.core.ratelimit.WRITES_PER_MINUTE", 5)
    monkeypatch.setattr("app.core.ratelimit.RECORDING_PARTS_PER_MINUTE", 4)
    audio = tone(2)
    for seq in range(4):
        assert send(admin, meeting_id, seq, audio[seq * 1000 : (seq + 1) * 1000]).status_code == 200
    # Four parts later the ordinary limit is untouched ...
    assert admin.post("/auth/activity").status_code == 200
    assert admin.post("/auth/activity").status_code == 200
    assert admin.post("/auth/activity").status_code == 429
    # ... and the parts have a ceiling of their own, with the time to wait.
    held = send(admin, meeting_id, 4, audio[4000:5000])
    assert held.status_code == 429 and error_code(held) == "rate_limited"
    assert int(held.headers["retry-after"]) >= 1
    # Only POST .../parts/{seq} is counted apart: finishing is an ordinary write.
    assert admin.post(f"/projects/MKT/meetings/{meeting_id}/finish").status_code == 429


def test_no_database_connection_is_held_while_a_part_arrives(
    app: FastAPI, team: dict[str, Any], outside: Outside, monkeypatch: pytest.MonkeyPatch
) -> None:
    admin: Api = team["admin"]
    set_up(admin)
    meeting_id = new_meeting(admin)["id"]
    held: list[int] = []
    add_part = service.add_part

    def watched(ctx: Any, seq: int, data: bytes) -> dict[str, Any]:
        held.append(app.state.db.engine.pool.checkedout())  # the body has just been read
        return add_part(ctx, seq, data)

    monkeypatch.setattr(service, "add_part", watched)
    assert send(admin, meeting_id, 0, tone(1)).json() == {"next_seq": 1}
    assert held == [0]


def test_size_and_monthly_limits(
    app: FastAPI, team: dict[str, Any], db: Session, outside: Outside
) -> None:
    admin: Api = team["admin"]
    set_up(admin)
    app.state.settings = app.state.settings.model_copy(update={"meeting_max_bytes": 50_000})
    meeting_id = new_meeting(admin)["id"]
    assert send(admin, meeting_id, 0, tone(2)).status_code == 413
    admin.put("/admin/integrations/limits", json={"monthly_audio_hours": 1})
    db.add(
        AiUsage(kind="speech", purpose="meeting", provider="sarvam", model="m", audio_seconds=3600)
    )
    db.commit()
    refused = admin.post(
        "/projects/MKT/meetings", json={"title": "Sync", "consent": True, "source": "upload"}
    )
    assert refused.status_code == 429 and error_code(refused) == "ai_limit"


# --- the worker --------------------------------------------------------------------------


def test_a_recording_becomes_minutes_and_proposed_tasks(
    team: dict[str, Any], database: Database, settings: Settings, db: Session, outside: Outside
) -> None:
    admin: Api = team["admin"]
    set_up(admin)
    meeting_id = upload(admin, tone(65), held_on="2026-12-08")
    run(database, settings)

    detail = admin.get(f"/projects/MKT/meetings/{meeting_id}").json()
    assert detail["status"] == "ready", detail
    assert detail["progress"] == 100 and 60 <= detail["duration_seconds"] <= 70
    assert detail["transcript"].startswith("[00:00] नमस्ते, launch plan\n[00:29] ")
    assert "(corrected)" in detail["transcript_clean"]
    assert detail["summary"] == "The team agreed the launch date."
    assert "<h2>Discussed</h2>" in detail["minutes_html"]
    assert detail["decisions"] == ["Launch on 15 December."]
    assert detail["usage"]["speech_calls"] == 3 and detail["usage"]["ai_calls"] == 2
    assert detail["audio_available"] is True and detail["open_proposals"] == 2

    # The light view for polling: what the list shows, none of the long text.
    light = admin.get(f"/projects/MKT/meetings/{meeting_id}", params={"view": "status"}).json()
    listed = admin.get("/projects/MKT/meetings").json()["meetings"][0]
    assert light == listed and light["status"] == "ready" and light["open_proposals"] == 2
    assert not {"transcript", "transcript_clean", "minutes_html", "proposals"} & set(light)
    full = admin.get(f"/projects/MKT/meetings/{meeting_id}", params={"view": "full"}).json()
    assert full == detail
    bad_view = admin.get(f"/projects/MKT/meetings/{meeting_id}", params={"view": "all"})
    assert bad_view.status_code == 422

    first, second = detail["proposals"]
    assert first["assignee"]["display_name"] == "Asha" and first["due_date"] == "2026-12-11"
    assert first["task_list_id"] == str(team["launch"].id) and first["priority"] == 2
    # A name, date or list the server does not know is left empty, with the words kept.
    assert second["assignee"] is None and second["assignee_spoken"] == "Somebody"
    assert second["due_date"] is None and second["due_spoken"] == "soon"
    assert second["priority"] == 3

    # What went out: pieces of audio with the glossary, then text. Nothing else.
    speech_calls = [c for c in outside.calls if c.url.path.endswith("/speech-to-text")]
    assert len(speech_calls) == 3
    sent = speech_calls[0].content
    assert b"ne-IN" in sent and b"codemix" in sent and b"Asha" in sent
    chats = [json.loads(c.content) for c in outside.calls if c.url.path.endswith("/completions")]
    assert len(chats) == 2 and "tools" not in chats[0] and "tools" not in chats[1]
    assert "People: Asha; Binod" in chats[1]["messages"][1]["content"]
    assert "Tuesday" in chats[1]["messages"][1]["content"]
    assert "asha@example.com" not in json.dumps(chats)

    # The pieces are gone, the compact master stays for playback.
    folder = service.folder(settings, uuid.UUID(meeting_id))
    assert not list((folder / "pieces").glob("*.wav")) and not (folder / "source.bin").exists()
    audio = admin.get(f"/projects/MKT/meetings/{meeting_id}/audio")
    assert audio.status_code == 200 and audio.headers["content-type"] == "audio/webm"
    assert audio.content[:4] == b"\x1a\x45\xdf\xa3"
    rows = db.scalars(select(AiUsage)).all()
    assert {r.kind for r in rows} == {"speech", "ai"}
    assert sum(r.audio_seconds for r in rows) == detail["usage"]["speech_seconds"]


def test_the_list_leaves_the_long_texts_in_the_database(
    app: FastAPI, team: dict[str, Any], db: Session, outside: Outside
) -> None:
    admin: Api = team["admin"]
    set_up(admin)
    done = new_meeting(admin, title="Done")
    correcting = new_meeting(admin, title="Half way")
    db.execute(
        update(Meeting)
        .where(Meeting.id == uuid.UUID(done["id"]))
        .values(status="ready", transcript="x" * 200_000, transcript_clean="y" * 200_000)
    )
    db.execute(
        update(Meeting)
        .where(Meeting.id == uuid.UUID(correcting["id"]))
        .values(status="processing", stage="correcting", pieces_total=40, clean_parts=["a"])
    )
    db.commit()

    statements: list[str] = []

    def note(_c: Any, _cur: Any, statement: str, *_: Any) -> None:
        statements.append(statement)

    engine = app.state.db.engine
    event.listen(engine, "before_cursor_execute", note)
    try:
        listed = admin.get("/projects/MKT/meetings").json()["meetings"]
    finally:
        event.remove(engine, "before_cursor_execute", note)
    progress = {m["title"]: m["progress"] for m in listed}
    assert progress == {"Done": 100, "Half way": 75}
    lists = [s for s in statements if "FROM meetings" in s and "ORDER BY" in s]
    assert len(lists) == 1
    for column in ("transcript", "transcript_clean", "minutes_md", "clean_parts", "usage"):
        assert f"meetings.{column}" not in lists[0]
    # One meeting's page still has them.
    detail = admin.get(f"/projects/MKT/meetings/{done['id']}").json()
    assert len(detail["transcript"]) == 200_000


def test_accept_edit_and_drop_proposals(
    app: FastAPI,
    team: dict[str, Any],
    database: Database,
    settings: Settings,
    db: Session,
    outside: Outside,
) -> None:
    admin: Api = team["admin"]
    set_up(admin)
    meeting_id = upload(admin, tone(31), language="en-IN")
    run(database, settings)
    base = f"/projects/MKT/meetings/{meeting_id}"
    detail = admin.get(base).json()
    assert detail["transcript_clean"] == ""  # English skips the correction pass
    first, second = detail["proposals"]

    edited = admin.patch(
        f"{base}/proposals/{second['id']}",
        json={
            "title": "Book the main hall",
            "description": "For 40 people.",
            "assignee_id": str(team["binod"].id),
            "due_date": "2026-12-20",
            "task_list_id": str(team["launch"].id),
            "priority": 1,
        },
    ).json()
    assert edited["title"] == "Book the main hall"
    assert edited["assignee"]["display_name"] == "Binod"
    outsider = make_user(db, "stranger@example.com")
    for bad in (
        {"title": " "},
        {"assignee_id": str(outsider.id)},
        {"task_list_id": str(uuid.uuid4())},
        {"priority": 7},
    ):
        assert admin.patch(f"{base}/proposals/{second['id']}", json=bad).status_code == 422, bad
    assert admin.patch(f"{base}/proposals/{uuid.uuid4()}", json={}).status_code == 404

    dropped = admin.post(f"{base}/proposals/{second['id']}/drop").json()
    assert dropped["status"] == "dropped"
    assert admin.post(f"{base}/proposals/{second['id']}/restore").json()["status"] == "proposed"

    accepted = admin.post(f"{base}/proposals/{first['id']}/accept").json()
    assert accepted["status"] == "accepted" and accepted["issue_key"] == "MKT-1"
    issue = db.scalars(select(Issue).where(Issue.number == 1)).one()
    assert issue.title == "Send the launch checklist" and issue.assignee_id == team["asha"].id
    assert issue.task_list_id == team["launch"].id and issue.priority == 2
    assert "From the meeting “Weekly sync”" in issue.description_md
    assert "> [00:29] Asha will send the checklist by Friday." in issue.description_md
    assert issue.reporter_id == db.scalars(select(User.id).where(User.is_admin)).one()
    # Asha is told about her new task, like any other assignment.
    asha = signed_in(app, team["asha"])
    assert [n["kind"] for n in asha.get("/notifications").json()["items"]] == ["assigned"]
    for path in ("accept", "drop"):
        assert admin.post(f"{base}/proposals/{first['id']}/{path}").status_code == 409
    assert admin.patch(f"{base}/proposals/{first['id']}", json={"title": "x"}).status_code == 409
    assert admin.get("/projects/MKT/meetings").json()["meetings"][0]["open_proposals"] == 1


def test_model_text_cannot_mention_people_or_claim_files(
    team: dict[str, Any], database: Database, settings: Settings, outside: Outside
) -> None:
    admin: Api = team["admin"]
    set_up(admin)
    hostile = json.loads(json.dumps(MINUTES))
    someone = str(team["binod"].id)
    hostile["tasks"][0]["description"] = f"Ask @[Binod](user:{someone}) see attachment:{someone}"
    hostile["minutes_markdown"] = f"@[Binod](user:{someone}) <script>alert(1)</script>"
    outside.chat_answers = ["```json\n" + json.dumps(hostile) + "\n```"]
    meeting_id = upload(admin, tone(5), language="en-IN")
    run(database, settings)
    detail = admin.get(f"/projects/MKT/meetings/{meeting_id}").json()
    assert detail["proposals"][0]["description"] == "Ask Binod see"
    assert "<script" not in detail["minutes_html"] and "mention" not in detail["minutes_html"]


def test_failures_are_named_and_retry_keeps_what_worked(
    team: dict[str, Any], database: Database, settings: Settings, outside: Outside
) -> None:
    admin: Api = team["admin"]
    set_up(admin)
    meeting_id = upload(admin, tone(65), language="en-IN")
    base = f"/projects/MKT/meetings/{meeting_id}"
    assert admin.post(f"{base}/retry").status_code == 409
    outside.chat_status = 401
    run(database, settings)
    failed = admin.get(base).json()
    assert failed["status"] == "failed" and failed["error_code"] == "key_rejected"
    assert failed["stage"] == "writing" and "Meetings and AI" in failed["error"]
    heard = outside.count("/speech-to-text")
    outside.chat_status = 200
    assert admin.post(f"{base}/retry").json()["status"] == "queued"
    run(database, settings)
    assert admin.get(base).json()["status"] == "ready"
    assert outside.count("/speech-to-text") == heard


def test_unreadable_answer_and_bad_audio(
    team: dict[str, Any], database: Database, settings: Settings, outside: Outside
) -> None:
    admin: Api = team["admin"]
    set_up(admin)
    # Not JSON, then JSON with a part missing: neither is believed.
    outside.chat_answers = ["I cannot do that", json.dumps({"summary": "", "decisions": []})]
    first = upload(admin, tone(5), language="en-IN")
    run(database, settings)
    result = admin.get(f"/projects/MKT/meetings/{first}").json()
    assert result["status"] == "failed" and result["error_code"] == "bad_output"
    assert result["usage"]["ai_calls"] == 2
    broken = upload(admin, b"RIFF" + b"\x00" * 2000)
    run(database, settings)
    result = admin.get(f"/projects/MKT/meetings/{broken}").json()
    assert result["status"] == "failed" and result["error_code"] in ("bad_audio", "no_speech")


def test_a_recording_that_is_too_long_is_not_written_out_in_full(
    team: dict[str, Any], database: Database, settings: Settings, tmp_path: Path
) -> None:
    """A small file can hold days of sound. Conversion stops one piece past the limit, the
    person is told, and the pieces do not stay on the disk."""
    parts = tmp_path / "parts"
    parts.mkdir()
    (parts / "00000.part").write_bytes(tone(100))
    job.convert(tmp_path, lambda: None, 30)
    written = sum(job._wav_seconds(p) for p in (tmp_path / "pieces").glob("p_*.wav"))
    assert 30 < written <= 30 + service.PIECE_SECONDS + 1

    admin: Api = team["admin"]
    set_up(admin)
    meeting_id = upload(admin, tone(100))
    short = settings.model_copy(update={"meeting_max_seconds": 30})
    assert job.run_slice(database, short) is True
    result = admin.get(f"/projects/MKT/meetings/{meeting_id}").json()
    assert (result["status"], result["error_code"]) == ("failed", "too_long")
    assert not service.folder(settings, uuid.UUID(meeting_id)).exists()


def test_a_meeting_deleted_while_a_step_runs_ends_quietly(
    team: dict[str, Any], database: Database, settings: Settings, monkeypatch: pytest.MonkeyPatch
) -> None:
    admin: Api = team["admin"]
    set_up(admin)
    meeting_id = upload(admin, tone(5))

    answers: list[int] = []

    def deleted_meanwhile(*_: Any) -> None:
        answers.append(admin.delete(f"/projects/MKT/meetings/{meeting_id}").status_code)
        raise RuntimeError("the files went away")

    monkeypatch.setattr(job, "_audio", deleted_meanwhile)
    assert job.run_slice(database, settings) is True
    assert answers == [204]
    assert job.run_slice(database, settings) is False


def test_speech_failures(
    team: dict[str, Any], database: Database, settings: Settings, outside: Outside
) -> None:
    admin: Api = team["admin"]
    set_up(admin)
    outside.speech_status = 403
    rejected = upload(admin, tone(5))
    run(database, settings)
    assert admin.get(f"/projects/MKT/meetings/{rejected}").json()["error_code"] == "key_rejected"
    outside.speech_status, outside.heard = 200, ""
    silent = upload(admin, tone(5))
    run(database, settings)
    assert admin.get(f"/projects/MKT/meetings/{silent}").json()["error_code"] == "no_speech"


def test_pieces_that_keep_failing_stop_the_meeting(
    team: dict[str, Any],
    database: Database,
    settings: Settings,
    db: Session,
    outside: Outside,
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    admin: Api = team["admin"]
    set_up(admin)
    meeting_id = uuid.UUID(upload(admin, tone(120)))

    def down(*args: Any, **kwargs: Any) -> str:
        raise ProviderError("unreachable", "down")

    with monkeypatch.context() as patch:
        patch.setattr(speech, "transcribe", down)
        run(database, settings, times=6)
    meeting = db.get(Meeting, meeting_id)
    assert meeting is not None
    assert meeting.status == "failed" and meeting.error_code == "partial"
    pieces = db.scalars(select(MeetingPiece).where(MeetingPiece.meeting_id == meeting_id)).all()
    assert {p.status for p in pieces} == {"failed"} and all(p.attempts == 3 for p in pieces)
    admin.post(f"/projects/MKT/meetings/{meeting_id}/retry")
    run(database, settings)
    db.expire_all()
    again = db.get(Meeting, meeting_id)
    assert again is not None and again.status == "ready"


def test_a_crashed_step_is_tried_again_and_then_reported(
    team: dict[str, Any],
    database: Database,
    settings: Settings,
    db: Session,
    outside: Outside,
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    admin: Api = team["admin"]
    set_up(admin)
    meeting_id = uuid.UUID(upload(admin, tone(5), language="en-IN"))

    def boom(*args: Any, **kwargs: Any) -> None:
        raise RuntimeError("disk on fire")

    monkeypatch.setattr(job, "_audio", boom)
    assert job.run_slice(database, settings) is True
    meeting = db.get(Meeting, meeting_id)
    assert meeting is not None and meeting.status == "processing" and meeting.heartbeat_at is None
    assert meeting.attempts == 1
    job.run_slice(database, settings)
    job.run_slice(database, settings)
    db.expire_all()
    failed = db.get(Meeting, meeting_id)
    assert failed is not None and failed.error_code == "internal"
    assert job.run_slice(database, settings) is False


def test_delete_and_audio_clean_up(
    team: dict[str, Any], database: Database, settings: Settings, db: Session, outside: Outside
) -> None:
    admin: Api = team["admin"]
    set_up(admin)
    kept = uuid.UUID(upload(admin, tone(5), language="en-IN"))
    gone = uuid.UUID(upload(admin, tone(5), language="en-IN"))
    run(database, settings)
    assert service.master_path(settings, kept).is_file()
    assert admin.delete(f"/projects/MKT/meetings/{gone}").status_code == 204
    assert not service.folder(settings, gone).exists()
    assert admin.get(f"/projects/MKT/meetings/{gone}").status_code == 404
    stray = Path(settings.meetings_dir) / str(uuid.uuid4())
    stray.mkdir(parents=True)
    abandoned = new_meeting(admin)
    with database.session() as session, session.begin():
        assert job.sweep_audio(session, settings) == 0
    assert not stray.exists() and service.master_path(settings, kept).is_file()
    with database.session() as session, session.begin():
        later = utcnow() + timedelta(days=15)
        assert job.sweep_audio(session, settings, now=later) == 2
    assert not service.folder(settings, kept).exists()
    assert admin.get(f"/projects/MKT/meetings/{abandoned['id']}").status_code == 404
    assert admin.get(f"/projects/MKT/meetings/{kept}").json()["audio_available"] is False
    assert admin.get(f"/projects/MKT/meetings/{kept}/audio").status_code == 410
    assert "meeting.deleted" in db.scalars(select(AuditEvent.action)).all()


# --- the adapters ------------------------------------------------------------------------


def test_claude_goes_through_the_anthropic_sdk(outside: Outside) -> None:
    reply = llm.complete("anthropic", "claude-opus-5-5", AI_KEY, "Be brief.", "Say hello")
    assert reply == llm.Reply("Claude says hello", 11, 7)
    request = outside.calls[0]
    sent_key = request.headers.get("x-api-key") or request.headers.get("authorization", "")
    assert request.url.host == "api.anthropic.com" and AI_KEY in sent_key
    body = json.loads(request.content)
    assert body["system"] == "Be brief." and "tools" not in body and "output_config" not in body
    schema = {"type": "object", "properties": {"ok": {"type": "boolean"}}}
    structured = llm.complete("anthropic", "claude-opus-5-5", AI_KEY, "s", "u", schema=schema)
    assert llm.parse_json(structured.text) == {"ok": True}
    assert json.loads(outside.calls[1].content)["output_config"]["format"]["schema"] == schema


@pytest.mark.parametrize(
    ("status", "code"),
    [(401, "key_rejected"), (404, "bad_model"), (429, "rate_limited"), (500, "unreachable"),
     (400, "bad_request")],
)  # fmt: skip
def test_claude_errors_are_named(monkeypatch: pytest.MonkeyPatch, status: int, code: str) -> None:
    def handler(request: httpx2.Request) -> httpx2.Response:
        return httpx2.Response(
            status, json={"type": "error", "error": {"type": "x", "message": "nope"}}
        )

    monkeypatch.setattr(http, "TRANSPORT", httpx2.MockTransport(handler))
    monkeypatch.setattr(llm, "CLAUDE_RETRIES", 0)
    with pytest.raises(ProviderError) as caught:
        llm.complete("anthropic", "claude-opus-5-5", AI_KEY, "s", "u")
    assert caught.value.code == code


def test_claude_refusal_and_cut_off(monkeypatch: pytest.MonkeyPatch) -> None:
    def answer(stop_reason: str) -> Callable[[httpx2.Request], httpx2.Response]:
        def handler(request: httpx2.Request) -> httpx2.Response:
            return httpx2.Response(
                200,
                json={
                    "id": "msg_1", "type": "message", "role": "assistant", "model": "m",
                    "content": [], "stop_reason": stop_reason, "stop_sequence": None,
                    "usage": {"input_tokens": 1, "output_tokens": 0},
                },
            )  # fmt: skip

        return handler

    for stop_reason, code in (("refusal", "refused"), ("max_tokens", "too_long")):
        monkeypatch.setattr(http, "TRANSPORT", httpx2.MockTransport(answer(stop_reason)))
        with pytest.raises(ProviderError) as caught:
            llm.complete("anthropic", "claude-opus-5-5", AI_KEY, "s", "u")
        assert caught.value.code == code


def test_chat_adapter_hosts_and_fields(outside: Outside) -> None:
    for provider, host, field in (
        ("openai", "api.openai.com", "max_completion_tokens"),
        ("gemini", "generativelanguage.googleapis.com", "max_tokens"),
        ("xai", "api.x.ai", "max_tokens"),
        ("sarvam", "api.sarvam.ai", "max_tokens"),
    ):
        outside.calls.clear()
        llm.complete(provider, "some-model", AI_KEY, "s", "u", schema={"type": "object"})
        request = outside.calls[0]
        body = json.loads(request.content)
        assert request.url.host == host and request.headers["authorization"] == f"Bearer {AI_KEY}"
        assert body[field] == llm.MAX_OUTPUT_TOKENS
        # Sarvam's model leaves parts out in JSON mode, so it is asked in the prompt only.
        assert ("response_format" in body) == (provider != "sarvam")
        assert "JSON Schema" in body["messages"][0]["content"]
    with pytest.raises(ProviderError):
        llm.complete("nobody", "m", AI_KEY, "s", "u")


def test_chat_adapter_errors(monkeypatch: pytest.MonkeyPatch) -> None:
    replies: list[httpx2.Response] = []

    def handler(request: httpx2.Request) -> httpx2.Response:
        return replies.pop(0)

    def ask() -> llm.Reply:
        return llm.complete("xai", "m", AI_KEY, "s", "u", pause=0)

    monkeypatch.setattr(http, "TRANSPORT", httpx2.MockTransport(handler))
    replies[:] = [
        httpx2.Response(503, text="busy"),
        httpx2.Response(429, json={"message": "slow"}),
        httpx2.Response(200, json={"choices": [{"message": {"content": "ok"}}]}),
    ]
    assert ask().text == "ok"
    replies[:] = [httpx2.Response(200, json={"choices": []})]
    with pytest.raises(ProviderError, match="could not read"):
        ask()
    cut = {"choices": [{"message": {"content": "cut"}, "finish_reason": "length"}]}
    replies[:] = [httpx2.Response(200, json=cut)]
    with pytest.raises(ProviderError) as caught:
        ask()
    assert caught.value.code == "too_long"
    in_parts = {"choices": [{"message": {"content": [{"type": "text", "text": "parts"}]}}]}
    replies[:] = [httpx2.Response(200, json=in_parts)]
    assert ask().text == "parts"
    replies[:] = [httpx2.Response(400, json={"error": {"message": f"model {AI_KEY} is wrong"}})]
    with pytest.raises(ProviderError) as caught:
        ask()
    assert caught.value.code == "bad_request" and AI_KEY not in caught.value.message

    def offline(request: httpx2.Request) -> httpx2.Response:
        raise httpx2.ConnectError("no route")

    monkeypatch.setattr(http, "TRANSPORT", httpx2.MockTransport(offline))
    with pytest.raises(ProviderError) as caught:
        ask()
    assert caught.value.code == "unreachable" and caught.value.retryable
    with pytest.raises(ProviderError) as caught:
        speech.transcribe("sarvam", "saaras:v4", SPEECH_KEY, b"wav", pause=0)
    assert caught.value.code == "unreachable"


def test_an_untrusted_certificate_is_named_and_not_retried(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    """A network that inspects HTTPS re-signs it; waiting does not help, so say what to do."""
    calls: list[str] = []

    def inspected(request: httpx2.Request) -> httpx2.Response:
        calls.append(request.url.host)
        raise httpx2.ConnectError("[SSL: CERTIFICATE_VERIFY_FAILED] unable to get local issuer")

    monkeypatch.setattr(http, "TRANSPORT", httpx2.MockTransport(inspected))
    monkeypatch.setattr(llm, "CLAUDE_RETRIES", 0)
    for ask in (
        lambda: llm.complete("xai", "m", AI_KEY, "s", "u", pause=0),
        lambda: llm.complete("anthropic", "m", AI_KEY, "s", "u"),
        lambda: speech.transcribe("sarvam", "saaras:v4", SPEECH_KEY, b"wav", pause=0),
    ):
        calls.clear()
        with pytest.raises(ProviderError) as caught:
            ask()
        assert caught.value.code == "untrusted" and "deploy/ca" in caught.value.message
        assert len(calls) == 1


def test_extra_certificate_authorities_are_trusted(tmp_path: Path) -> None:
    from cryptography import x509
    from cryptography.hazmat.primitives import hashes, serialization
    from cryptography.hazmat.primitives.asymmetric import ec
    from cryptography.x509.oid import NameOID

    key = ec.generate_private_key(ec.SECP256R1())
    name = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, "Company Inspection Root")])
    certificate = (
        x509.CertificateBuilder()
        .subject_name(name)
        .issuer_name(name)
        .public_key(key.public_key())
        .serial_number(x509.random_serial_number())
        .not_valid_before(utcnow() - timedelta(days=1))
        .not_valid_after(utcnow() + timedelta(days=30))
        .add_extension(x509.BasicConstraints(ca=True, path_length=None), critical=True)
        .sign(key, hashes.SHA256())
    )
    (tmp_path / "company.crt").write_bytes(certificate.public_bytes(serialization.Encoding.PEM))
    (tmp_path / "notes.txt").write_text("not a certificate")
    usual = {c["serialNumber"] for c in http.trust(tmp_path / "missing").get_ca_certs()}
    extended = {c["serialNumber"] for c in http.trust(tmp_path).get_ca_certs()}
    assert len(extended - usual) == 1 and usual <= extended


def test_parse_json_tolerates_fences_and_chatter() -> None:
    assert llm.parse_json('{"a": 1}') == {"a": 1}
    assert llm.parse_json('```json\n{"a": 1}\n```') == {"a": 1}
    assert llm.parse_json('Here you go: {"a": 1} hope it helps') == {"a": 1}
    for bad in ("nothing here", "[1, 2]", "{broken", "x {not json} y"):
        with pytest.raises(ProviderError):
            llm.parse_json(bad)


def test_other_speech_services_use_the_whisper_format(outside: Outside) -> None:
    for provider, host in (("openai", "api.openai.com"), ("groq", "api.groq.com")):
        outside.calls.clear()
        heard = speech.transcribe(provider, "whisper", SPEECH_KEY, tone(1), language="ne-IN")
        assert heard == "hello from whisper"
        request = outside.calls[0]
        assert request.url.host == host and b'name="language"\r\n\r\nne' in request.content
    with pytest.raises(ProviderError):
        speech.transcribe("nobody", "m", SPEECH_KEY, b"")
    outside.calls.clear()
    outside.speech_status = 500
    with pytest.raises(ProviderError) as caught:
        speech.transcribe("sarvam", "saaras:v4", SPEECH_KEY, tone(1), pause=0)
    assert caught.value.code == "unreachable" and len(outside.calls) == 3


# --- AI drafting on a task ---------------------------------------------------------------


def test_draft_a_description_and_sub_tasks(
    app: FastAPI, team: dict[str, Any], db: Session, outside: Outside
) -> None:
    admin: Api = team["admin"]
    created = admin.post(
        "/projects/MKT/issues",
        json={"title": "Plan the launch event", "task_list_id": str(team["launch"].id)},
    ).json()
    key = created["key"]
    off = admin.post(f"/issues/{key}/ai/description")
    assert off.status_code == 409 and error_code(off) == "feature_off"
    asha = signed_in(app, team["asha"])
    assert asha.post(f"/issues/{key}/ai/description").status_code == 403

    admin.put(
        "/admin/integrations/ai", json={"provider": "xai", "model": "grok", "api_key": AI_KEY}
    )
    subtasks = {"subtasks": ["Book the hall", "book the hall", " ", "Invite the press"]}
    outside.chat_answers = ["## Goal\nHold the event.", json.dumps(subtasks)]
    drafted = admin.post(f"/issues/{key}/ai/description").json()
    assert drafted == {"text": "## Goal\nHold the event."}
    sent = json.loads(outside.calls[-1].content)["messages"][1]["content"]
    assert "Title: Plan the launch event" in sent and "Task list: Launch" in sent
    suggested = admin.post(f"/issues/{key}/ai/subtasks").json()
    assert suggested == {"items": ["Book the hall", "Invite the press"]}
    # Nothing was saved on the task.
    assert admin.get(f"/issues/{key}").json()["description_md"] == ""
    purposes = {u.purpose for u in db.scalars(select(AiUsage))}
    assert purposes == {"draft_description", "draft_subtasks"}

    outside.chat_answers = ["not json", ""]
    assert error_code(admin.post(f"/issues/{key}/ai/subtasks")) == "provider_error"
    assert error_code(admin.post(f"/issues/{key}/ai/description")) == "provider_error"
    outside.chat_status = 404
    wrong = admin.post(f"/issues/{key}/ai/description")
    assert wrong.status_code == 502
    assert wrong.json()["error"]["details"] == {"reason": "bad_model"}
    outside.chat_status = 200
    admin.put("/admin/integrations/limits", json={"daily_drafts": 4})
    capped = admin.post(f"/issues/{key}/ai/description")
    assert capped.status_code == 429 and error_code(capped) == "ai_limit"
