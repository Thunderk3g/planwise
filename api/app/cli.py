"""Admin command line, run inside the api container:

docker compose exec api python -m app.cli invite-admin you@example.com
    Prints a one-time link (valid 72 hours) to create the first admin account.
    Also creates the "TaskHub feedback" project (architecture.md 1) if it is missing.

docker compose exec api python -m app.cli create-user EMAIL NAME [--admin] [--requester]
    Creates an account directly; the password is read from TASKHUB_NEW_PASSWORD.
    --requester makes a portal-only account (docs/ticketing.md).

docker compose exec api python -m app.cli seed-demo
    Development only: demo people, projects and items (password from TASKHUB_NEW_PASSWORD,
    default "demo password 1"). seed-e2e prepares the end-to-end test accounts and
    seed-load the accounts for scripts/load-test.sh.
"""

from __future__ import annotations

import argparse
import os
import sys

from sqlalchemy import select

from app.config import Settings, get_settings
from app.core.security import check_password_rules, hash_password
from app.db import Database
from app.models import NotificationPref, Project, User
from app.services.auth import create_invite
from app.services.common import find_user_by_email
from app.services.projects import create_project

FEEDBACK_KEY = "FEED"


def ensure_feedback_project(db: Database) -> None:
    with db.session() as session, session.begin():
        if session.scalar(select(Project.id).where(Project.key == FEEDBACK_KEY)) is None:
            create_project(
                session,
                None,
                FEEDBACK_KEY,
                "TaskHub feedback",
                "Team leads file their use cases here before rollout and close each one when it "
                "works in TaskHub. Use 'Something's missing' for anything TaskHub can't do yet.",
            )


def invite_admin(settings: Settings, db: Database, email: str) -> str:
    ensure_feedback_project(db)
    with db.session() as session, session.begin():
        _invite, link, _ = create_invite(session, settings, None, email, make_admin=True)
    return link


def create_user(
    db: Database, email: str, name: str, password: str, *, admin: bool, requester: bool = False
) -> None:
    check_password_rules(password, email=email)
    if admin and requester:
        raise SystemExit("A requester account can't be an admin.")
    with db.session() as session, session.begin():
        if find_user_by_email(session, email):
            raise SystemExit(f"{email} already has an account")
        user = User(
            email=email.strip(),
            display_name=name.strip(),
            password_hash=hash_password(password),
            is_admin=admin,
            account_type="requester" if requester else "staff",
        )
        session.add(user)
        session.flush()
        session.add(NotificationPref(user_id=user.id))


E2E_PASSWORD = "e2e password 123"  # noqa: S105 - fixed test account, refused in production
E2E_PEOPLE = (
    ("e2e-admin@example.com", "Erin Admin", True, None),
    ("e2e-member@example.com", "Manish Member", False, "member"),
    ("e2e-viewer@example.com", "Vina Viewer", False, "viewer"),
    ("e2e-outsider@example.com", "Oscar Outsider", False, None),
)


def seed_e2e(db: Database) -> None:
    """Development and CI only: fixed people and an E2E project for the Playwright tests."""
    from app.models import ProjectMember

    with db.session() as session, session.begin():
        project = session.scalar(select(Project).where(Project.key == "E2E"))
        if project is None:
            project = create_project(session, None, "E2E", "E2E Team")
        for email, name, admin, role in E2E_PEOPLE:
            user = find_user_by_email(session, email)
            if user is None:
                user = User(
                    email=email,
                    display_name=name,
                    password_hash=hash_password(E2E_PASSWORD),
                    is_admin=admin,
                )
                session.add(user)
                session.flush()
                session.add(NotificationPref(user_id=user.id))
            if role and session.get(ProjectMember, (project.id, user.id)) is None:
                session.add(ProjectMember(project_id=project.id, user_id=user.id, role=role))


def seed_load(db: Database, people: int = 30) -> None:
    """Development and CI only: one account per simulated person for scripts/load-test.sh."""
    from app.models import ProjectMember

    seed_e2e(db)
    with db.session() as session, session.begin():
        project = session.scalar(select(Project).where(Project.key == "E2E"))
        for number in range(1, people + 1):
            email = f"load-{number:02d}@example.com"
            if find_user_by_email(session, email) is None:
                user = User(
                    email=email,
                    display_name=f"Load Tester {number:02d}",
                    password_hash=hash_password(E2E_PASSWORD),
                )
                session.add(user)
                session.flush()
                session.add(NotificationPref(user_id=user.id))
                session.add(ProjectMember(project_id=project.id, user_id=user.id, role="member"))


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(prog="python -m app.cli")
    commands = parser.add_subparsers(dest="command", required=True)
    invite = commands.add_parser("invite-admin", help="print a link to create an admin account")
    invite.add_argument("email")
    create = commands.add_parser("create-user", help="create an account (password from env)")
    create.add_argument("email")
    create.add_argument("name")
    create.add_argument("--admin", action="store_true")
    create.add_argument("--requester", action="store_true", help="a portal-only account")
    commands.add_parser("seed-e2e", help="development only: people for the end-to-end tests")
    load = commands.add_parser("seed-load", help="development only: people for the load test")
    load.add_argument("people", nargs="?", type=int, default=30)
    commands.add_parser("seed-demo", help="development or pilot: demo people, projects and items")
    args = parser.parse_args(argv)

    settings = get_settings()
    db = Database(settings, pool_size=1)
    try:
        if args.command == "invite-admin":
            link = invite_admin(settings, db, args.email)
            print(f"Open this link within 72 hours to create the admin account:\n\n  {link}\n")
        elif args.command == "create-user":
            password = os.environ.get("TASKHUB_NEW_PASSWORD", "")
            if not password:
                print("Set TASKHUB_NEW_PASSWORD to the new account's password.", file=sys.stderr)
                return 2
            create_user(
                db, args.email, args.name, password, admin=args.admin, requester=args.requester
            )
            print(f"Created {args.email}")
        elif args.command == "seed-e2e":
            if settings.taskhub_env == "production":
                print("seed-e2e only runs with TASKHUB_ENV=development.", file=sys.stderr)
                return 2
            seed_e2e(db)
            print("End-to-end test people and the E2E project are ready.")
        elif args.command == "seed-load":
            if settings.taskhub_env == "production":
                print("seed-load only runs with TASKHUB_ENV=development.", file=sys.stderr)
                return 2
            seed_load(db, args.people)
            print(f"{args.people} load test people are ready.")
        elif args.command == "seed-demo":
            if settings.taskhub_env == "production":
                print("seed-demo only runs with TASKHUB_ENV=development.", file=sys.stderr)
                return 2
            from app.demo import seed_demo

            password = os.environ.get("TASKHUB_NEW_PASSWORD", "demo password 1")
            print(seed_demo(settings, db, password))
    finally:
        db.dispose()
    return 0


if __name__ == "__main__":  # pragma: no cover
    sys.exit(main())
