"""Comments, mentions and internal notes (architecture.md 6.2, A6, docs/ticketing.md)."""

from __future__ import annotations

import uuid

from fastapi import FastAPI
from sqlalchemy import select
from sqlalchemy.orm import Session

from app.models import Notification, Project, ProjectMember, Ticket, User
from tests.helpers import make_project, make_user, signed_in


def _world(app: FastAPI, db: Session):
    lead = make_user(db, "lead@example.com", "Lena")
    asha = make_user(db, "asha@example.com", "Asha")
    bikash = make_user(db, "bikash@example.com", "Bikash")
    outsider = make_user(db, "out@example.com", "Out")
    make_project(db, "MKT", {lead: "admin", asha: "member", bikash: "member"})
    asha_api = signed_in(app, asha)
    issue = asha_api.post(
        "/projects/MKT/issues", json={"title": "Flyer", "assignee_id": str(bikash.id)}
    ).json()
    return lead, asha, bikash, outsider, asha_api, issue


def test_comments_notify_the_people_involved_and_mentions(app: FastAPI, db: Session) -> None:
    lead, asha, bikash, _out, asha_api, issue = _world(app, db)
    db.query(Notification).delete()
    db.commit()
    response = asha_api.post(
        f"/issues/{issue['key']}/comments",
        json={"body_md": f"Can you check, @[Lena](user:{lead.id})?"},
    )
    assert response.status_code == 201
    comment = response.json()
    assert "@Lena" in comment["body_html"] and comment["can_edit"] and comment["can_delete"]
    assert comment["is_internal"] is False
    kinds = {(n.user_id, n.kind) for n in db.scalars(select(Notification))}
    assert kinds == {(lead.id, "mentioned"), (bikash.id, "commented")}  # never the author

    # A later comment by Bikash notifies Asha (reporter and earlier commenter).
    db.query(Notification).delete()
    db.commit()
    signed_in(app, bikash).post(f"/issues/{issue['key']}/comments", json={"body_md": "Done"})
    assert {(n.user_id, n.kind) for n in db.scalars(select(Notification))} == {
        (asha.id, "commented")
    }
    history = asha_api.get(f"/issues/{issue['key']}/history").json()
    assert [e["kind"] for e in history].count("comment_added") == 2


def test_only_members_can_be_mentioned(app: FastAPI, db: Session) -> None:
    _lead, _asha, _bikash, outsider, asha_api, issue = _world(app, db)
    response = asha_api.post(
        f"/issues/{issue['key']}/comments", json={"body_md": f"@[Out](user:{outsider.id})"}
    )
    assert response.status_code == 422


def test_authors_edit_their_own_and_admins_delete_any(app: FastAPI, db: Session) -> None:
    lead, _asha, bikash, _out, asha_api, issue = _world(app, db)
    comment = asha_api.post(f"/issues/{issue['key']}/comments", json={"body_md": "First"}).json()
    bikash_api = signed_in(app, bikash)
    assert (
        bikash_api.patch(f"/comments/{comment['id']}", json={"body_md": "Hijack"}).status_code
        == 403
    )
    assert bikash_api.delete(f"/comments/{comment['id']}").status_code == 403
    edited = asha_api.patch(f"/comments/{comment['id']}", json={"body_md": "First, fixed"})
    assert edited.json()["edited_at"] and edited.json()["body_md"] == "First, fixed"
    deleted = signed_in(app, lead).delete(f"/comments/{comment['id']}")
    assert deleted.status_code == 200
    listed = asha_api.get(f"/issues/{issue['key']}/comments").json()
    assert listed[0]["deleted_at"] and listed[0]["body_md"] is None
    assert listed[0]["deleted_by"]["display_name"] == "Lena"
    assert (
        asha_api.patch(f"/comments/{comment['id']}", json={"body_md": "again"}).status_code == 409
    )


def test_empty_comments_are_refused(app: FastAPI, db: Session) -> None:
    *_, asha_api, issue = _world(app, db)
    assert (
        asha_api.post(f"/issues/{issue['key']}/comments", json={"body_md": "  \n "}).status_code
        == 422
    )


def test_internal_notes_are_marked_and_cannot_be_made_public_by_editing(
    app: FastAPI, db: Session
) -> None:
    lead, _asha, _bikash, _out, asha_api, issue = _world(app, db)
    note = asha_api.post(
        f"/issues/{issue['key']}/comments", json={"body_md": "Customer is VIP", "is_internal": True}
    )
    assert note.status_code == 201
    assert note.json()["is_internal"] is True
    edited = asha_api.patch(
        f"/comments/{note.json()['id']}", json={"body_md": "Still internal", "is_internal": False}
    )
    assert edited.status_code == 200
    assert edited.json()["is_internal"] is True
    listed = signed_in(app, lead).get(f"/issues/{issue['key']}/comments").json()
    assert [c["is_internal"] for c in listed] == [True]


def test_viewers_cannot_post_internal_notes(app: FastAPI, db: Session) -> None:
    _lead, _asha, _bikash, _out, _asha_api, issue = _world(app, db)
    viewer = make_user(db, "viewer@example.com")
    project = db.scalars(select(Project).where(Project.key == "MKT")).one()
    db.add(ProjectMember(project_id=project.id, user_id=viewer.id, role="viewer"))
    db.commit()
    response = signed_in(app, viewer).post(
        f"/issues/{issue['key']}/comments", json={"body_md": "x", "is_internal": True}
    )
    assert response.status_code == 403


def _make_ticket(db: Session, issue: dict) -> User:
    """Makes the issue a ticket raised by a requester account (not a project member)."""
    requester = make_user(db, "req@example.com", "Rita", account_type="requester")
    project = db.scalars(select(Project).where(Project.key == "MKT")).one()
    db.add(
        Ticket(issue_id=uuid.UUID(issue["id"]), project_id=project.id, requester_id=requester.id)
    )
    db.commit()
    return requester


def test_internal_notes_never_reach_the_requester(app: FastAPI, db: Session) -> None:
    _lead, _asha, _bikash, _out, asha_api, issue = _world(app, db)
    requester = _make_ticket(db, issue)
    db.query(Notification).delete()
    db.commit()
    response = asha_api.post(
        f"/issues/{issue['key']}/comments", json={"body_md": "Internal only", "is_internal": True}
    )
    assert response.status_code == 201
    assert requester.id not in {n.user_id for n in db.scalars(select(Notification))}
    db.expire_all()
    ticket = db.scalars(select(Ticket)).one()
    assert ticket.first_responded_at is None
    assert ticket.waiting_on == "agent"

    # A public reply meets the first response, waits on the requester and tells them.
    response = asha_api.post(f"/issues/{issue['key']}/comments", json={"body_md": "We're on it"})
    assert response.status_code == 201
    assert (requester.id, "ticket_reply") in {
        (n.user_id, n.kind) for n in db.scalars(select(Notification))
    }
    db.expire_all()
    ticket = db.scalars(select(Ticket)).one()
    assert ticket.first_responded_at is not None
    assert ticket.waiting_on == "requester"
