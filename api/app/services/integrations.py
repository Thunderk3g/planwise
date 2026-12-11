"""Settings for the optional Meetings and AI feature: which outside services are used, their
keys (stored encrypted, never sent back), the limits an admin sets, and the usage record."""

from __future__ import annotations

import io
import math
import struct
import uuid
import wave
from dataclasses import dataclass
from datetime import datetime, timedelta
from typing import Any

from sqlalchemy import func, select
from sqlalchemy.orm import Session

from app.config import Settings
from app.core.errors import AppError
from app.core.secretbox import open_secret, seal_secret
from app.core.session import Actor
from app.core.text import clean_line
from app.integrations import llm, speech
from app.integrations.http import ProviderError
from app.models import AiUsage, IntegrationSetting, User
from app.services.common import audit, field_error, user_brief, utcnow

SPEECH_MODES = ("transcribe", "codemix", "verbatim")
LIMIT_DEFAULTS = {"audio_retention_days": 14, "monthly_audio_hours": 40, "daily_drafts": 30}
LIMIT_RANGES = {
    "audio_retention_days": (0, 90),
    "monthly_audio_hours": (0, 2000),
    "daily_drafts": (0, 500),
}


@dataclass(frozen=True)
class Credentials:
    provider: str
    model: str
    key: str
    options: dict[str, Any]


def _row(db: Session, kind: str) -> IntegrationSetting | None:
    return db.get(IntegrationSetting, kind)


def _secret_key(settings: Settings) -> str:
    return settings.planwise_secret_key.get_secret_value()


def credentials(db: Session, settings: Settings, kind: str) -> Credentials | None:
    """The service and key for `kind` ("speech" or "ai"), or None when it is not usable:
    nothing saved, no key, or a key that can no longer be decrypted."""
    row = _row(db, kind)
    if row is None or not row.provider or not row.model:
        return None
    key = open_secret(_secret_key(settings), row.secret)
    if not key:
        return None
    return Credentials(row.provider, row.model, key, dict(row.options or {}))


def limits(db: Session) -> dict[str, int]:
    row = _row(db, "meetings")
    stored = dict(row.options or {}) if row else {}
    return {name: int(stored.get(name, default)) for name, default in LIMIT_DEFAULTS.items()}


def ai_ready(db: Session, settings: Settings) -> bool:
    return credentials(db, settings, "ai") is not None


def meetings_ready(db: Session, settings: Settings) -> bool:
    return ai_ready(db, settings) and credentials(db, settings, "speech") is not None


def require_ai(db: Session, settings: Settings) -> Credentials:
    found = credentials(db, settings, "ai")
    if found is None:
        raise AppError("feature_off")
    return found


def require_speech(db: Session, settings: Settings) -> Credentials:
    found = credentials(db, settings, "speech")
    if found is None:
        raise AppError("feature_off")
    return found


def public_state(db: Session, settings: Settings, actor: Actor) -> dict[str, Any]:
    """What the web app needs to know to show or hide the feature for this person."""
    access = actor.is_admin or actor.ai_access
    if not access:
        return {"access": False, "ai_ready": False, "meetings_ready": False}
    return {
        "access": True,
        "ai_ready": ai_ready(db, settings),
        "meetings_ready": meetings_ready(db, settings),
    }


def _service_out(db: Session, settings: Settings, kind: str) -> dict[str, Any]:
    row = _row(db, kind)
    if row is None:
        return {"provider": "", "model": "", "key_set": False, "key_hint": "", "options": {}}
    readable = open_secret(_secret_key(settings), row.secret) is not None
    editor = db.get(User, row.updated_by) if row.updated_by else None
    return {
        "provider": row.provider,
        "model": row.model,
        "key_set": readable,
        # A key that was saved but can't be decrypted (PLANWISE_SECRET_KEY changed, or the
        # database was restored onto another server) must be entered again.
        "key_unreadable": row.secret is not None and not readable,
        "key_hint": row.secret_hint if readable else "",
        "options": dict(row.options or {}),
        "updated_at": row.updated_at,
        "updated_by": user_brief(editor),
    }


def month_start(now: datetime | None = None) -> datetime:
    current = now or utcnow()
    return current.replace(day=1, hour=0, minute=0, second=0, microsecond=0)


def month_audio_seconds(db: Session) -> int:
    return int(
        db.scalar(
            select(func.coalesce(func.sum(AiUsage.audio_seconds), 0)).where(
                AiUsage.kind == "speech", AiUsage.created_at >= month_start()
            )
        )
        or 0
    )


def drafts_today(db: Session, user_id: uuid.UUID) -> int:
    return int(
        db.scalar(
            select(func.count())
            .select_from(AiUsage)
            .where(
                AiUsage.user_id == user_id,
                AiUsage.purpose.like("draft%"),
                AiUsage.created_at >= utcnow() - timedelta(hours=24),
            )
        )
        or 0
    )


def usage_summary(db: Session) -> dict[str, Any]:
    row = db.execute(
        select(
            func.coalesce(func.sum(AiUsage.audio_seconds), 0),
            func.coalesce(func.sum(AiUsage.input_tokens), 0),
            func.coalesce(func.sum(AiUsage.output_tokens), 0),
            func.count(),
        ).where(AiUsage.created_at >= month_start())
    ).one()
    return {
        "since": month_start(),
        "audio_minutes": round(int(row[0]) / 60),
        "input_tokens": int(row[1]),
        "output_tokens": int(row[2]),
        "calls": int(row[3]),
    }


def record_usage(
    db: Session,
    *,
    kind: str,
    purpose: str,
    provider: str,
    model: str,
    user_id: uuid.UUID | None = None,
    meeting_id: uuid.UUID | None = None,
    audio_seconds: int = 0,
    input_tokens: int = 0,
    output_tokens: int = 0,
) -> None:
    db.add(
        AiUsage(
            kind=kind,
            purpose=purpose,
            provider=provider,
            model=model,
            user_id=user_id,
            meeting_id=meeting_id,
            audio_seconds=audio_seconds,
            input_tokens=input_tokens,
            output_tokens=output_tokens,
        )
    )


def overview(db: Session, settings: Settings) -> dict[str, Any]:
    return {
        "speech": _service_out(db, settings, "speech"),
        "ai": _service_out(db, settings, "ai"),
        "limits": limits(db),
        "usage": usage_summary(db),
        "meetings_ready": meetings_ready(db, settings),
        "ai_ready": ai_ready(db, settings),
        "speech_providers": [
            {"id": name, "label": p.label, "default_model": p.default_model, "hint": p.hint}
            for name, p in speech.SPEECH_PROVIDERS.items()
        ],
        "ai_providers": [
            {"id": name, "label": p.label, "default_model": p.default_model, "host": p.host}
            for name, p in llm.AI_PROVIDERS.items()
        ],
        "speech_modes": list(SPEECH_MODES),
    }


def save_service(
    db: Session,
    settings: Settings,
    actor: Actor,
    kind: str,
    data: dict[str, Any],
    ip: str | None,
) -> None:
    known = speech.SPEECH_PROVIDERS if kind == "speech" else llm.AI_PROVIDERS
    provider = data.get("provider") or ""
    if provider not in known:
        raise field_error("provider", "Choose one of the services in the list.")
    model = clean_line(data.get("model") or "") or known[provider].default_model
    if not model:
        raise field_error("model", "Enter the model name from your account with this service.")
    key = (data.get("api_key") or "").strip()
    row = _row(db, kind)
    if row is None:
        row = IntegrationSetting(kind=kind)
        db.add(row)
    provider_changed = row.provider not in ("", provider)
    if key:
        if len(key) < 8 or any(ch.isspace() for ch in key):
            raise field_error("api_key", "That doesn't look like a key. Paste it again.")
        row.secret = seal_secret(_secret_key(settings), key)
        row.secret_hint = key[-4:]
    elif provider_changed or open_secret(_secret_key(settings), row.secret) is None:
        raise field_error("api_key", "Enter the key for this service.")
    options: dict[str, Any] = {}
    if kind == "speech":
        mode = data.get("mode") or "transcribe"
        if mode not in SPEECH_MODES:
            raise field_error("mode", "Choose one of the modes in the list.")
        options["mode"] = mode
    row.provider, row.model, row.options = provider, model[:120], options
    row.updated_by = actor.user_id
    audit(
        db,
        actor.user_id,
        "integration.saved",
        ip=ip,
        details={
            "service": kind,
            "provider": provider,
            "model": row.model,
            "key_replaced": bool(key),
            "key_ends": row.secret_hint,
        },
    )
    db.flush()


def save_limits(db: Session, actor: Actor, data: dict[str, Any], ip: str | None) -> None:
    current = limits(db)
    for name, (low, high) in LIMIT_RANGES.items():
        if data.get(name) is None:
            continue
        value = int(data[name])
        if not low <= value <= high:
            raise field_error(name, f"Enter a number from {low} to {high}.")
        current[name] = value
    row = _row(db, "meetings")
    if row is None:
        row = IntegrationSetting(kind="meetings")
        db.add(row)
    row.options = current
    row.updated_by = actor.user_id
    audit(db, actor.user_id, "integration.limits_saved", ip=ip, details=current)
    db.flush()


def remove_service(db: Session, actor: Actor, kind: str, ip: str | None) -> None:
    row = _row(db, kind)
    if row is None:
        return
    audit(
        db,
        actor.user_id,
        "integration.removed",
        ip=ip,
        details={"service": kind, "provider": row.provider},
    )
    db.delete(row)
    db.flush()


def _silence_wav(seconds: float = 1.0) -> bytes:
    """A quiet 440 Hz tone: enough for a speech service to accept and answer."""
    buffer = io.BytesIO()
    with wave.open(buffer, "wb") as out:
        out.setnchannels(1)
        out.setsampwidth(2)
        out.setframerate(16000)
        frames = int(16000 * seconds)
        out.writeframes(
            b"".join(
                struct.pack("<h", int(600 * math.sin(2 * math.pi * 440 * i / 16000)))
                for i in range(frames)
            )
        )
    return buffer.getvalue()


def check_service(db: Session, settings: Settings, actor: Actor, kind: str) -> dict[str, Any]:
    """One small real call with the saved key, so a typo is found now and not after a
    whole meeting has been uploaded."""
    found = credentials(db, settings, kind)
    if found is None:
        return {"ok": False, "code": "not_set", "message": "Save a service and its key first."}
    db.commit()  # no transaction is held while Planwise waits for the outside service
    try:
        if kind == "speech":
            speech.transcribe(
                found.provider, found.model, found.key, _silence_wav(), language="en-IN", pause=0
            )
            usage = {"audio_seconds": 1}
        else:
            reply = llm.complete(
                found.provider,
                found.model,
                found.key,
                "You check that a connection works.",
                'Answer with this JSON object and nothing else: {"ok": true}',
                schema={
                    "type": "object",
                    "properties": {"ok": {"type": "boolean"}},
                    "required": ["ok"],
                    "additionalProperties": False,
                },
                pause=0,
            )
            llm.parse_json(reply.text)
            usage = {"input_tokens": reply.input_tokens, "output_tokens": reply.output_tokens}
    except ProviderError as exc:
        return {"ok": False, "code": exc.code, "message": exc.message}
    record_usage(
        db,
        kind=kind,
        purpose="test",
        provider=found.provider,
        model=found.model,
        user_id=actor.user_id,
        **usage,
    )
    return {"ok": True, "code": "ok", "message": "It works. The service accepted the key."}
