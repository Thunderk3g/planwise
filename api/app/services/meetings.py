"""Meetings: record or upload a meeting, read its minutes, and turn the tasks the AI
proposes into real tasks, one at a time, after a person has checked each one.

The audio arrives in numbered parts of under 1 MB (so no upload limit has to be raised and a
dropped connection loses seconds, not the meeting). The worker does the rest
(app/jobs/meetings.py).
"""

from __future__ import annotations

import logging
import re
import shutil
import uuid
from pathlib import Path
from typing import Any

from sqlalchemy import func, select
from sqlalchemy.orm import Session, defer

from app.authz import Ctx
from app.config import Settings
from app.core.errors import AppError
from app.core.markdown import ATTACHMENT_RE, MENTION_RE, render
from app.core.text import clean, clean_line
from app.integrations.speech import LANGUAGES
from app.models import (
    Issue,
    Meeting,
    MeetingPiece,
    MeetingProposal,
    Project,
    ProjectMember,
    TaskList,
    User,
)
from app.services import integrations
from app.services import issues as issue_service
from app.services.common import audit, field_error, local_today, user_brief, users_by_id, utcnow

logger = logging.getLogger("planwise.meetings")

MINUTES_LANGUAGES = {"en": "English", "ne": "Nepali"}
PIECE_SECONDS = 29
PART_LIMIT_BYTES = 1024 * 1024

# First bytes of the audio and video files Planwise accepts for a meeting.
_SIGNATURES: tuple[tuple[int, bytes], ...] = (
    (0, b"\x1a\x45\xdf\xa3"),  # WebM, Matroska
    (0, b"OggS"),
    (0, b"RIFF"),  # WAV
    (0, b"ID3"),  # MP3 with a tag
    (0, b"\xff\xfb"),
    (0, b"\xff\xf3"),
    (0, b"\xff\xf2"),
    (0, b"\xff\xf1"),  # AAC
    (0, b"\xff\xf9"),
    (0, b"fLaC"),
    (4, b"ftyp"),  # MP4, M4A, MOV
)


def root(settings: Settings) -> Path:
    return Path(settings.meetings_dir)


def folder(settings: Settings, meeting_id: uuid.UUID) -> Path:
    return root(settings) / str(meeting_id)


def master_path(settings: Settings, meeting_id: uuid.UUID) -> Path:
    return folder(settings, meeting_id) / "master.webm"


def looks_like_media(head: bytes) -> bool:
    return any(head[offset : offset + len(magic)] == magic for offset, magic in _SIGNATURES)


def check_disk(settings: Settings) -> None:
    base = root(settings)
    base.mkdir(parents=True, exist_ok=True)
    usage = shutil.disk_usage(base)
    needed = max(settings.disk_min_free_bytes, int(usage.total * settings.disk_min_free_ratio))
    if usage.free < needed:
        logger.warning("meeting refused: low disk", extra={"free": usage.free, "needed": needed})
        raise AppError("disk_full")


def delete_files(settings: Settings, meeting_id: uuid.UUID) -> None:
    shutil.rmtree(folder(settings, meeting_id), ignore_errors=True)


def plain_text(value: str) -> str:
    """Model text made safe to store as a task or minutes: no mention tokens (they would
    notify people) and no attachment references (they would claim someone's upload)."""
    return ATTACHMENT_RE.sub("", MENTION_RE.sub(lambda m: m.group(1), value or ""))


# --- reading ----------------------------------------------------------------------------


def _progress(meeting: Meeting) -> int:
    if meeting.status == "ready":
        return 100
    if meeting.status != "processing":
        return 0
    if meeting.stage == "audio":
        return 5
    if meeting.stage == "transcribing":
        done = meeting.pieces_done / meeting.pieces_total if meeting.pieces_total else 0
        return 10 + round(done * 55)
    if meeting.stage == "correcting":
        windows = max(1, -(-meeting.pieces_total // 20))
        return 65 + round(len(meeting.clean_parts or []) / windows * 20)
    return 90


def meeting_out(meeting: Meeting, creator: User | None, open_proposals: int = 0) -> dict[str, Any]:
    return {
        "id": meeting.id,
        "title": meeting.title,
        "held_on": meeting.held_on,
        "language": meeting.language,
        "minutes_language": meeting.minutes_language,
        "source": meeting.source,
        "status": meeting.status,
        "stage": meeting.stage,
        "progress": _progress(meeting),
        "error_code": meeting.error_code,
        "error": meeting.error,
        "duration_seconds": meeting.duration_seconds,
        "size_bytes": meeting.size_bytes,
        "next_seq": meeting.next_seq,
        "summary": meeting.summary,
        "open_proposals": open_proposals,
        "audio_available": meeting.audio_state == "master",
        "audio_delete_after": meeting.audio_delete_after,
        "created_by": user_brief(creator),
        "created_at": meeting.created_at,
        "processed_at": meeting.processed_at,
    }


def list_meetings(ctx: Ctx) -> dict[str, Any]:
    assert ctx.project is not None
    db = ctx.db
    # The list shows none of the long texts; a few hours of speech is hundreds of kilobytes
    # per meeting, and this list is asked for again and again while a recording is processed.
    meetings = db.scalars(
        select(Meeting)
        .options(
            defer(Meeting.transcript),
            defer(Meeting.transcript_clean),
            defer(Meeting.minutes_md),
            defer(Meeting.decisions),
            defer(Meeting.clean_parts),
            defer(Meeting.usage),
        )
        .where(Meeting.project_id == ctx.project.id)
        .order_by(Meeting.held_on.desc(), Meeting.created_at.desc())
        .limit(200)
    ).all()
    waiting = dict(
        db.execute(
            select(MeetingProposal.meeting_id, func.count())
            .where(
                MeetingProposal.meeting_id.in_([m.id for m in meetings]),
                MeetingProposal.status == "proposed",
            )
            .group_by(MeetingProposal.meeting_id)
        ).all()
    )
    people = users_by_id(db, {m.created_by for m in meetings})
    return {
        "ready": integrations.meetings_ready(db, ctx.settings),
        "languages": LANGUAGES,
        "minutes_languages": MINUTES_LANGUAGES,
        "max_seconds": ctx.settings.meeting_max_seconds,
        "max_bytes": ctx.settings.meeting_max_bytes,
        "services": _services(db, ctx.settings),
        "meetings": [
            meeting_out(m, people.get(m.created_by) if m.created_by else None, waiting.get(m.id, 0))
            for m in meetings
        ],
    }


def _services(db: Session, settings: Settings) -> dict[str, str]:
    """Named in the consent text, so people know where the recording goes."""
    from app.integrations.llm import AI_PROVIDERS
    from app.integrations.speech import SPEECH_PROVIDERS

    spoken = integrations.credentials(db, settings, "speech")
    ai = integrations.credentials(db, settings, "ai")
    return {
        "speech": SPEECH_PROVIDERS[spoken.provider].label if spoken else "",
        "ai": AI_PROVIDERS[ai.provider].label if ai else "",
    }


def proposal_out(
    proposal: MeetingProposal, people: dict[uuid.UUID, User], keys: dict[uuid.UUID, str]
) -> dict[str, Any]:
    return {
        "id": proposal.id,
        "position": proposal.position,
        "title": proposal.title,
        "description": proposal.description,
        "assignee": user_brief(people.get(proposal.assignee_id)) if proposal.assignee_id else None,
        "assignee_spoken": proposal.assignee_spoken,
        "due_date": proposal.due_date,
        "due_spoken": proposal.due_spoken,
        "task_list_id": proposal.task_list_id,
        "priority": proposal.priority,
        "quote": proposal.quote,
        "status": proposal.status,
        "issue_key": keys.get(proposal.issue_id) if proposal.issue_id else None,
    }


def status(ctx: Ctx) -> dict[str, Any]:
    """The meeting as the list shows it: status, stage and progress, without the transcript,
    the minutes or the proposals. A page that waits for a meeting polls this every few
    seconds; the full meeting is tens of kilobytes once there is a transcript."""
    db, meeting = ctx.db, ctx.resource
    waiting = db.scalar(
        select(func.count())
        .select_from(MeetingProposal)
        .where(MeetingProposal.meeting_id == meeting.id, MeetingProposal.status == "proposed")
    )
    creator = db.get(User, meeting.created_by) if meeting.created_by else None
    return meeting_out(meeting, creator, waiting or 0)


def detail(ctx: Ctx) -> dict[str, Any]:
    assert ctx.project is not None
    db, meeting = ctx.db, ctx.resource
    proposals = db.scalars(
        select(MeetingProposal)
        .where(MeetingProposal.meeting_id == meeting.id)
        .order_by(MeetingProposal.position)
    ).all()
    people = users_by_id(
        db, {meeting.created_by, *(p.assignee_id for p in proposals if p.assignee_id)}
    )
    numbers = dict(
        db.execute(
            select(Issue.id, Issue.number).where(
                Issue.id.in_([p.issue_id for p in proposals if p.issue_id])
            )
        ).all()
    )
    keys = {issue_id: f"{ctx.project.key}-{number}" for issue_id, number in numbers.items()}
    out = meeting_out(
        meeting,
        people.get(meeting.created_by) if meeting.created_by else None,
        sum(1 for p in proposals if p.status == "proposed"),
    )
    out.update(
        minutes_html=render(meeting.minutes_md) if meeting.minutes_md else "",
        decisions=meeting.decisions or [],
        transcript=meeting.transcript,
        transcript_clean=meeting.transcript_clean,
        usage=meeting.usage or {},
        proposals=[proposal_out(p, people, keys) for p in proposals],
    )
    return out


# --- recording and upload ---------------------------------------------------------------


def create(ctx: Ctx, data: dict[str, Any]) -> dict[str, Any]:
    assert ctx.project is not None
    db, settings = ctx.db, ctx.settings
    if not integrations.meetings_ready(db, settings):
        raise AppError("feature_off")
    if data.get("consent") is not True:
        raise field_error(
            "consent", "Confirm that everyone in the meeting knows it is being recorded."
        )
    title = clean_line(data.get("title") or "")[:200]
    if not title:
        raise field_error("title", "Give the meeting a name.")
    language = data.get("language") or "unknown"
    if language not in LANGUAGES:
        raise field_error("language", "Choose one of the languages in the list.")
    minutes_language = data.get("minutes_language") or "en"
    if minutes_language not in MINUTES_LANGUAGES:
        raise field_error("minutes_language", "Choose English or Nepali.")
    source = data.get("source") or "recording"
    if source not in ("recording", "upload"):
        raise field_error("source", "Choose a recording or a file.")
    cap_hours = integrations.limits(db)["monthly_audio_hours"]
    if cap_hours and integrations.month_audio_seconds(db) >= cap_hours * 3600:
        raise AppError(
            "ai_limit",
            message=f"This month's limit of {cap_hours} hours of meeting audio is used up. "
            "A Planwise admin can raise it in Admin, Meetings and AI.",
        )
    check_disk(settings)
    meeting = Meeting(
        project_id=ctx.project.id,
        created_by=ctx.actor.user_id,
        title=title,
        held_on=data.get("held_on") or local_today(settings.tz),
        language=language,
        minutes_language=minutes_language,
        source=source,
        filename=clean_line(data.get("filename") or "")[:200],
        consent_at=utcnow(),
        audio_state="parts",
    )
    db.add(meeting)
    db.flush()
    audit(
        db,
        ctx.actor.user_id,
        "meeting.created",
        target_type="meeting",
        target_id=meeting.id,
        ip=ctx.ip,
        details={"project": ctx.project.key, "source": source, **_services(db, settings)},
    )
    return meeting_out(meeting, db.get(User, ctx.actor.user_id))


def _locked(ctx: Ctx) -> Meeting:
    return ctx.db.execute(
        select(Meeting)
        .where(Meeting.id == ctx.resource.id)
        .with_for_update()
        .execution_options(populate_existing=True)
    ).scalar_one()


def add_part(ctx: Ctx, seq: int, data: bytes) -> dict[str, Any]:
    """Store one numbered part. A part that was already stored is acknowledged again; a
    part that skips ahead is refused with the number Planwise expects next."""
    settings = ctx.settings
    meeting = _locked(ctx)
    if meeting.status != "uploading":
        raise AppError("conflict", message="This meeting is no longer taking audio.")
    if seq < meeting.next_seq:
        return {"next_seq": meeting.next_seq}
    if seq > meeting.next_seq:
        raise AppError(
            "conflict",
            message="A part of the recording is missing. Planwise will ask for it again.",
            details={"next_seq": meeting.next_seq},
        )
    if not data:
        raise AppError("bad_request", message="That part of the recording was empty.")
    if meeting.size_bytes + len(data) > settings.meeting_max_bytes:
        limit_mb = settings.meeting_max_bytes // (1024 * 1024)
        raise AppError(
            "payload_too_large", message=f"A meeting recording can be up to {limit_mb} MB."
        )
    if seq == 0 and not looks_like_media(data[:16]):
        raise AppError(
            "unsupported_file_type",
            message="Planwise can't read this file as a recording. "
            "Use WebM, MP3, M4A, MP4, WAV, OGG or FLAC.",
        )
    if seq % 64 == 0:
        check_disk(settings)
    parts = folder(settings, meeting.id) / "parts"
    parts.mkdir(parents=True, exist_ok=True)
    target = parts / f"{seq:06d}.part"
    scratch = target.with_suffix(".tmp")
    scratch.write_bytes(data)
    scratch.replace(target)
    meeting.next_seq = seq + 1
    meeting.size_bytes += len(data)
    return {"next_seq": meeting.next_seq}


def finish(ctx: Ctx) -> dict[str, Any]:
    meeting = _locked(ctx)
    if meeting.status != "uploading":
        raise AppError("conflict", message="This meeting was already sent for minutes.")
    if meeting.next_seq == 0:
        raise AppError("conflict", message="Nothing was recorded yet.")
    meeting.status, meeting.stage, meeting.attempts = "queued", "audio", 0
    ctx.db.flush()
    return meeting_out(
        meeting, ctx.db.get(User, meeting.created_by) if meeting.created_by else None
    )


def retry(ctx: Ctx) -> dict[str, Any]:
    """Carry on from the step that failed. Text that was already heard is kept."""
    db = ctx.db
    if not integrations.meetings_ready(db, ctx.settings):
        raise AppError("feature_off")
    meeting = _locked(ctx)
    if meeting.status != "failed":
        raise AppError("conflict", message="Only a meeting that failed can be tried again.")
    for piece in db.scalars(
        select(MeetingPiece).where(
            MeetingPiece.meeting_id == meeting.id, MeetingPiece.status == "failed"
        )
    ):
        piece.status, piece.attempts = "pending", 0
    meeting.status, meeting.attempts = "queued", 0
    meeting.error_code = meeting.error = None
    meeting.stage = meeting.stage or "audio"
    db.flush()
    return meeting_out(meeting, db.get(User, meeting.created_by) if meeting.created_by else None)


def remove(ctx: Ctx) -> None:
    """Really deletes the meeting: its audio, transcript, minutes and proposals. Tasks that
    were already created from it stay. Backups keep the text until they expire."""
    assert ctx.project is not None
    meeting = _locked(ctx)
    audit(
        ctx.db,
        ctx.actor.user_id,
        "meeting.deleted",
        target_type="meeting",
        target_id=meeting.id,
        ip=ctx.ip,
        details={"project": ctx.project.key, "title": meeting.title},
    )
    ctx.db.delete(meeting)
    ctx.db.flush()
    delete_files(ctx.settings, meeting.id)


def audio_file(ctx: Ctx) -> Path:
    meeting = ctx.resource
    path = master_path(ctx.settings, meeting.id)
    if meeting.audio_state != "master" or not path.is_file():
        raise AppError("file_missing", message="The recording of this meeting has been deleted.")
    return path


# --- proposed tasks ---------------------------------------------------------------------


def _proposal(ctx: Ctx, proposal_id: uuid.UUID) -> MeetingProposal:
    proposal = ctx.db.execute(
        select(MeetingProposal)
        .where(MeetingProposal.id == proposal_id, MeetingProposal.meeting_id == ctx.resource.id)
        .with_for_update()
    ).scalar_one_or_none()
    if proposal is None:
        raise ctx.deny(404, "missing_proposal")
    return proposal


def _open(proposal: MeetingProposal) -> None:
    if proposal.status == "accepted":
        raise AppError("conflict", message="This task was already created.")


def _one_out(ctx: Ctx, proposal: MeetingProposal) -> dict[str, Any]:
    assert ctx.project is not None
    people = users_by_id(ctx.db, {proposal.assignee_id})
    keys: dict[uuid.UUID, str] = {}
    if proposal.issue_id:
        number = ctx.db.scalar(select(Issue.number).where(Issue.id == proposal.issue_id))
        if number is not None:
            keys[proposal.issue_id] = f"{ctx.project.key}-{number}"
    return proposal_out(proposal, people, keys)


def member_id(db: Session, project: Project, user_id: uuid.UUID | None) -> uuid.UUID | None:
    if user_id is None:
        return None
    found = db.scalar(
        select(ProjectMember.user_id).where(
            ProjectMember.project_id == project.id, ProjectMember.user_id == user_id
        )
    )
    if found is None:
        raise field_error("assignee_id", "Choose a member of this project.")
    return found


def update_proposal(ctx: Ctx, proposal_id: uuid.UUID, changes: dict[str, Any]) -> dict[str, Any]:
    assert ctx.project is not None
    proposal = _proposal(ctx, proposal_id)
    _open(proposal)
    if "title" in changes:
        title = clean_line(changes["title"] or "")[:1000]
        if not title:
            raise field_error("title", "Give the task a title.")
        proposal.title = title
    if "description" in changes:
        proposal.description = clean(changes["description"] or "")[:20_000]
    if "assignee_id" in changes:
        proposal.assignee_id = member_id(ctx.db, ctx.project, changes["assignee_id"])
    if "due_date" in changes:
        proposal.due_date = changes["due_date"]
    if "task_list_id" in changes:
        task_list_id = changes["task_list_id"]
        if task_list_id is not None and not ctx.db.scalar(
            select(TaskList.id).where(
                TaskList.id == task_list_id, TaskList.project_id == ctx.project.id
            )
        ):
            raise field_error("task_list_id", "Choose a task list in this project.")
        proposal.task_list_id = task_list_id
    if changes.get("priority") is not None:
        proposal.priority = int(changes["priority"])
    ctx.db.flush()
    return _one_out(ctx, proposal)


_QUOTE_LINE = re.compile(r"\s*\n\s*")


def accept_proposal(ctx: Ctx, proposal_id: uuid.UUID) -> dict[str, Any]:
    """Create the task, as the person who accepted it and with their permissions."""
    assert ctx.project is not None
    proposal = _proposal(ctx, proposal_id)
    _open(proposal)
    meeting: Meeting = ctx.resource
    source = f"From the meeting “{meeting.title}” on {meeting.held_on.isoformat()}."
    quote = _QUOTE_LINE.sub(" ", proposal.quote).strip()
    parts = [proposal.description.strip(), source, f"> {quote}" if quote else ""]
    issue = issue_service.create_issue(
        ctx,
        {
            "title": proposal.title,
            "description_md": "\n\n".join(part for part in parts if part),
            "assignee_id": proposal.assignee_id,
            "due_date": proposal.due_date,
            "task_list_id": proposal.task_list_id,
            "priority": proposal.priority,
        },
    )
    proposal.status, proposal.issue_id = "accepted", issue.id
    proposal.decided_by, proposal.decided_at = ctx.actor.user_id, utcnow()
    ctx.db.flush()
    return _one_out(ctx, proposal)


def drop_proposal(ctx: Ctx, proposal_id: uuid.UUID, dropped: bool = True) -> dict[str, Any]:
    proposal = _proposal(ctx, proposal_id)
    _open(proposal)
    proposal.status = "dropped" if dropped else "proposed"
    proposal.decided_by, proposal.decided_at = ctx.actor.user_id, utcnow()
    ctx.db.flush()
    return _one_out(ctx, proposal)
