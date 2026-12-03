"""The admin command line and demo data."""

from __future__ import annotations

import pytest
from sqlalchemy import func, select
from sqlalchemy.orm import Session

from app import cli
from app.core.errors import AppError
from app.db import Database
from app.demo import seed_demo
from app.models import Invite, Issue, Project, User


def test_invite_admin_creates_the_feedback_project(
    database: Database, settings, db: Session
) -> None:
    link = cli.invite_admin(settings, database, "first@example.com")
    assert "/accept#token=" in link
    assert db.scalar(select(Project.name).where(Project.key == "FEED")) == "TaskHub feedback"
    assert db.scalar(select(Invite.make_admin)) is True


def test_create_user_checks_the_password(database: Database, db: Session) -> None:
    with pytest.raises(AppError) as refused:
        cli.create_user(database, "a@example.com", "A", "short", admin=False)
    assert "at least" in refused.value.message
    cli.create_user(database, "a@example.com", "A", "long enough password", admin=True)
    assert db.scalar(select(User.is_admin).where(User.email == "a@example.com")) is True
    with pytest.raises(SystemExit):
        cli.create_user(database, "A@example.com", "A", "long enough password", admin=False)


def test_seed_demo_and_e2e_are_repeatable(database: Database, settings, db: Session) -> None:
    seed_demo(settings, database, "demo password 1")
    count = db.scalar(select(func.count()).select_from(Issue))
    seed_demo(settings, database, "demo password 1")
    cli.seed_e2e(database)
    cli.seed_e2e(database)
    assert db.scalar(select(func.count()).select_from(Issue)) == count
    assert {p for p in db.scalars(select(Project.key))} >= {"MKT", "OPS", "FEED", "E2E"}


def test_main_refuses_demo_data_in_production(monkeypatch: pytest.MonkeyPatch, settings) -> None:
    production = settings.model_copy(update={"taskhub_env": "production"})
    monkeypatch.setattr(cli, "get_settings", lambda: production)
    assert cli.main(["seed-demo"]) == 2
    assert cli.main(["seed-e2e"]) == 2
    assert cli.main(["seed-load"]) == 2


def test_seed_load_gives_each_person_an_account(database: Database, db: Session) -> None:
    cli.seed_load(database, 3)
    cli.seed_load(database, 3)
    emails = set(db.scalars(select(User.email).where(User.email.like("load-%"))))
    assert emails == {"load-01@example.com", "load-02@example.com", "load-03@example.com"}
