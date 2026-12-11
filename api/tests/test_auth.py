"""Sign-in, sessions, CSRF, rate limits, invites and password resets (architecture.md 4.2, 4.3)."""

from __future__ import annotations

from datetime import UTC, datetime, timedelta

import pytest
from fastapi import FastAPI
from fastapi.testclient import TestClient
from sqlalchemy import select, text, update
from sqlalchemy.orm import Session

from app.core.ratelimit import RateLimiter
from app.core.session import COOKIE_NAME, HTTP_COOKIE_NAME
from app.main import create_app
from app.models import AuditEvent, ProjectMember, User, UserActivityDay, UserSession
from tests.conftest import make_settings
from tests.helpers import PASSWORD, Api, error_code, make_project, make_user, signed_in


def _age_session(
    db: Session, user: User, *, idle: timedelta, absolute: timedelta | None = None
) -> None:
    now = datetime.now(UTC)
    values: dict[str, object] = {"last_activity_at": now - idle}
    if absolute is not None:
        values["expires_at"] = now + absolute
    db.execute(update(UserSession).where(UserSession.user_id == user.id).values(**values))
    db.commit()


def test_login_sets_a_secure_host_cookie_and_returns_csrf(app: FastAPI, db: Session) -> None:
    make_user(db, "asha@example.com", "Asha")
    api = Api(app)
    response = api.login("ASHA@example.com")  # email case does not matter
    assert response.status_code == 200
    cookie = response.headers["set-cookie"]
    assert cookie.startswith(f"{COOKIE_NAME}=")
    for flag in ("HttpOnly", "Secure", "SameSite=Lax", "Path=/"):
        assert flag in cookie
    body = response.json()
    assert body["user"]["display_name"] == "Asha"
    assert body["user"]["account_type"] == "staff"
    assert len(body["csrf_token"]) == 64
    assert "x-session-idle-deadline" in api.get("/auth/me").headers
    stored = db.scalar(select(UserSession.token_hash))
    assert stored is not None and len(stored) == 32  # only the SHA-256 hash is stored


def test_plain_http_mode_uses_a_cookie_browsers_keep_without_https(db: Session) -> None:
    """CADDY_TLS=off: browsers drop __Host- and Secure cookies on http://, so neither is used."""
    make_user(db, "asha@example.com", "Asha")
    api = Api(create_app(make_settings(caddy_tls="off", planwise_env="production")))
    api.client.base_url = api.client.base_url.copy_with(scheme="http")
    response = api.login("asha@example.com")
    assert response.status_code == 200
    cookie = response.headers["set-cookie"]
    assert cookie.startswith(f"{HTTP_COOKIE_NAME}=")
    assert "Secure" not in cookie and "HttpOnly" in cookie
    assert api.get("/auth/me").status_code == 200
    assert api.post("/auth/activity", headers={"Origin": "http://testserver"}).status_code == 200
    assert api.post("/auth/activity", headers={"Origin": "http://evil.example"}).status_code == 403
    logout = api.post("/auth/logout")
    assert logout.status_code == 204
    assert logout.headers["set-cookie"].startswith(f"{HTTP_COOKIE_NAME}=;")


def test_https_mode_ignores_the_plain_http_cookie(app: FastAPI, db: Session) -> None:
    user = make_user(db, "asha@example.com")
    api = signed_in(app, user)
    token = api.client.cookies.get(COOKIE_NAME)
    assert token
    api.client.cookies.clear()
    api.client.cookies.set(HTTP_COOKIE_NAME, token)
    assert api.get("/auth/me").status_code == 401


def test_wrong_password_and_unknown_account_get_the_same_answer(app: FastAPI, db: Session) -> None:
    make_user(db, "asha@example.com")
    api = Api(app)
    wrong = api.login("asha@example.com", "not the password")
    unknown = api.login("nobody@example.com", "not the password")
    assert wrong.status_code == unknown.status_code == 401
    assert wrong.json()["error"]["message"] == unknown.json()["error"]["message"]
    assert error_code(wrong) == "invalid_credentials"


def test_requests_without_a_session_get_401(client) -> None:
    response = client.get("/api/v1/auth/me")
    assert response.status_code == 401
    assert error_code(response) == "unauthenticated"


def test_unsafe_requests_need_the_csrf_token(app: FastAPI, db: Session) -> None:
    user = make_user(db, "asha@example.com")
    api = signed_in(app, user)
    api.csrf = None
    response = api.post("/auth/activity")
    assert response.status_code == 403
    assert error_code(response) == "csrf_invalid"
    api.csrf = "0" * 64
    assert api.post("/auth/activity").status_code == 403


def test_a_foreign_origin_is_refused_even_with_the_token(app: FastAPI, db: Session) -> None:
    user = make_user(db, "asha@example.com")
    api = signed_in(app, user)
    response = api.post("/auth/activity", headers={"Origin": "https://evil.example"})
    assert response.status_code == 403
    assert api.post("/auth/activity", headers={"Origin": "https://testserver"}).status_code == 200
    login = api.client.post(
        "/api/v1/auth/login",
        json={"email": user.email, "password": PASSWORD},
        headers={"Origin": "null"},
    )
    assert login.status_code == 403


def test_get_requests_never_extend_the_session(app: FastAPI, db: Session) -> None:
    """A client sending only GETs for 31 minutes gets a 401 (architecture.md 4.2)."""
    user = make_user(db, "asha@example.com")
    api = signed_in(app, user)
    _age_session(db, user, idle=timedelta(minutes=29))
    assert api.get("/auth/me").status_code == 200
    assert api.get("/auth/session").status_code == 200
    _age_session(db, user, idle=timedelta(minutes=31))
    response = api.get("/auth/me")
    assert response.status_code == 401
    assert error_code(response) == "session_expired_idle"
    assert "Max-Age=0" in response.headers["set-cookie"]
    assert db.scalar(select(UserSession.revoke_reason)) == "idle"


def test_activity_extends_the_session_and_records_the_day(app: FastAPI, db: Session) -> None:
    user = make_user(db, "asha@example.com")
    api = signed_in(app, user)
    _age_session(db, user, idle=timedelta(minutes=29))
    assert api.post("/auth/activity").status_code == 200
    _age_session(db, user, idle=timedelta(minutes=2))
    assert api.get("/auth/me").status_code == 200
    assert db.scalar(select(UserActivityDay.user_id)) == user.id


def test_absolute_limit_cannot_be_extended(app: FastAPI, db: Session) -> None:
    user = make_user(db, "asha@example.com")
    api = signed_in(app, user)
    _age_session(db, user, idle=timedelta(minutes=1), absolute=timedelta(seconds=-1))
    response = api.post("/auth/activity")
    assert response.status_code == 401
    assert error_code(response) == "session_expired_absolute"


def test_logout_ends_the_session(app: FastAPI, db: Session) -> None:
    user = make_user(db, "asha@example.com")
    api = signed_in(app, user)
    response = api.post("/auth/logout")
    assert response.status_code == 204
    assert "Max-Age=0" in response.headers["set-cookie"]
    assert db.scalar(select(UserSession.revoke_reason)) == "logout"


def test_five_failures_lock_the_account_and_an_admin_can_clear_it(
    app: FastAPI, db: Session
) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    user = make_user(db, "asha@example.com")
    api = Api(app)
    for _ in range(4):
        assert api.login(user.email, "wrong password!").status_code == 401
    locked = api.login(user.email, "wrong password!")
    assert locked.status_code == 429
    assert error_code(locked) == "account_locked"
    assert "Try again after" in locked.json()["error"]["message"]
    # Even the right password is refused while locked.
    assert api.login(user.email).status_code == 429

    admin_api = signed_in(app, admin)
    users = admin_api.get("/admin/users").json()["users"]
    assert next(u for u in users if u["email"] == user.email)["sign_in_locked"] is True
    assert admin_api.post(f"/admin/users/{user.id}/clear-lock").status_code == 204
    assert api.login(user.email).status_code == 200


def test_people_behind_one_address_still_sign_in_while_another_fails(
    app: FastAPI, db: Session
) -> None:
    attacker = make_user(db, "c@example.com")
    first, second = make_user(db, "a@example.com"), make_user(db, "b@example.com")
    for _ in range(6):
        Api(app).login(attacker.email, "wrong password!")
    assert Api(app).login(first.email).status_code == 200
    assert Api(app).login(second.email).status_code == 200


def test_no_database_connection_is_held_while_a_password_is_checked(
    app: FastAPI, db: Session, monkeypatch: pytest.MonkeyPatch
) -> None:
    from app.services import auth as service

    user = make_user(db, "asha@example.com")
    held: list[int] = []
    verify = service.verify_password

    def watched(password_hash: str | None, password: str) -> bool:
        held.append(app.state.db.engine.pool.checkedout())
        return verify(password_hash, password)

    monkeypatch.setattr(service, "verify_password", watched)
    assert Api(app).login(user.email).status_code == 200
    assert Api(app).login(user.email, "wrong password!").status_code == 401
    assert held == [0, 0]
    assert db.scalar(select(User.last_login_at)) is not None


def test_no_database_connection_is_held_while_a_new_password_is_hashed(
    app: FastAPI, db: Session, monkeypatch: pytest.MonkeyPatch
) -> None:
    """Changing a password, accepting an invite and finishing a reset hash a password too."""
    from app.services import auth as service

    admin = make_user(db, "admin@example.com", is_admin=True)
    user = make_user(db, "asha@example.com")
    held: list[int] = []
    hash_password, verify = service.hash_password, service.verify_password

    def hashing(password: str) -> str:
        held.append(app.state.db.engine.pool.checkedout())
        return hash_password(password)

    def checking(password_hash: str | None, password: str) -> bool:
        held.append(app.state.db.engine.pool.checkedout())
        return verify(password_hash, password)

    api = signed_in(app, user)
    invited = signed_in(app, admin).post("/admin/invites", json={"email": "new@example.com"})
    assert invited.status_code == 201, invited.text
    monkeypatch.setattr(service, "hash_password", hashing)
    monkeypatch.setattr(service, "verify_password", checking)

    changed = api.post(
        "/auth/password",
        json={"current_password": PASSWORD, "new_password": "an entirely new passphrase"},
    )
    assert changed.status_code == 204, changed.text
    accepted = Api(app).client.post(
        "/api/v1/auth/invites/accept",
        json={
            "token": invited.json()["link"].split("#token=")[1],
            "display_name": "New Person",
            "password": "a long enough passphrase",
        },
    )
    assert accepted.status_code == 200, accepted.text
    reset = service.create_reset(db, app.state.settings, user, None).split("#token=")[1]
    db.commit()
    finished = Api(app).client.post(
        "/api/v1/auth/password-reset/complete",
        json={"token": reset, "password": "yet another long passphrase"},
    )
    assert finished.status_code == 200, finished.text
    assert held == [0, 0, 0, 0]
    # Each token still works once only.
    again = Api(app).client.post(
        "/api/v1/auth/password-reset/complete",
        json={"token": reset, "password": "yet another long passphrase"},
    )
    assert again.status_code in (400, 410, 422)
    assert Api(app).login(user.email, "yet another long passphrase").status_code == 200
    assert held == [0, 0, 0, 0, 0]  # and the sign-in just now


def test_sign_in_gives_its_connection_back_before_the_answer_is_built(
    app: FastAPI, db: Session, monkeypatch: pytest.MonkeyPatch
) -> None:
    """After the endpoint returns, the framework checks the answer in another worker thread
    and only then ends the request. In a wave of sign-ins those threads are all waiting for a
    password-hash slot, so a sign-in must not still hold a connection at that point."""
    from fastapi import routing

    admin = make_user(db, "admin@example.com", is_admin=True)
    user = make_user(db, "asha@example.com")
    invited = signed_in(app, admin).post("/admin/invites", json={"email": "new@example.com"})
    from app.services import auth as service

    reset = service.create_reset(db, app.state.settings, user, None).split("#token=")[1]
    db.commit()
    held: list[int] = []
    serialize = routing.serialize_response

    async def checking(**kwargs: object) -> object:
        held.append(app.state.db.engine.pool.checkedout())
        return await serialize(**kwargs)  # type: ignore[arg-type]

    monkeypatch.setattr(routing, "serialize_response", checking)
    assert Api(app).login(user.email).status_code == 200
    accepted = Api(app).client.post(
        "/api/v1/auth/invites/accept",
        json={
            "token": invited.json()["link"].split("#token=")[1],
            "display_name": "New Person",
            "password": "a long enough passphrase",
        },
    )
    assert accepted.status_code == 200, accepted.text
    finished = Api(app).client.post(
        "/api/v1/auth/password-reset/complete",
        json={"token": reset, "password": "yet another long passphrase"},
    )
    assert finished.status_code == 200, finished.text
    assert held == [0, 0, 0]
    # What they did was saved all the same.
    assert Api(app).login(user.email, "yet another long passphrase").status_code == 200
    assert Api(app).login("new@example.com", "a long enough passphrase").status_code == 200


def test_a_slowed_down_address_still_signs_in_the_people_it_knows(
    valkey, monkeypatch: pytest.MonkeyPatch
) -> None:
    """architecture.md 4.3: an office behind one address is slowed down, never locked out."""
    from app.core import ratelimit
    from app.core.errors import AppError
    from tests.conftest import VALKEY_URL

    monkeypatch.setattr(ratelimit, "IP_FAILURES", 3)
    limiter = RateLimiter(VALKEY_URL)
    office = "203.0.113.9"

    def fail_three_times() -> None:
        for number in range(3):  # three people mistype: no account gets locked
            limiter.record_login_failure(f"person{number}@example.com", office)

    try:
        limiter.record_login_success(" Asha@Example.com ", office)  # she works here
        fail_three_times()
        limiter.check_login_allowed("asha@example.com", office)  # and is not held up
        with pytest.raises(AppError) as waiting:  # an account this address has never used
            limiter.check_login_allowed("stranger@example.com", office)
        assert waiting.value.code == "rate_limited"
        assert 0 < int(waiting.value.headers["Retry-After"]) <= 60
        limiter.check_login_allowed("stranger@example.com", "203.0.113.10")  # another address
        assert 29 * 86400 < valkey.ttl(f"login:known:{office}:asha@example.com") <= 30 * 86400
        valkey.delete(f"login:ipwait:{office}")  # the minute passes
        limiter.check_login_allowed("stranger@example.com", office)
        # More failures within the hour: the next slow-down is longer.
        fail_three_times()
        assert 60 < valkey.ttl(f"login:ipwait:{office}") <= 120
    finally:
        limiter.close()


def test_colleagues_sign_in_while_someone_else_keeps_failing(
    app: FastAPI, db: Session, monkeypatch: pytest.MonkeyPatch
) -> None:
    """One address for the whole office. Failures by some never stop the people who have
    signed in from here before; an account that never has waits a minute."""
    from app.core import ratelimit

    monkeypatch.setattr(ratelimit, "IP_FAILURES", 6)
    asha = make_user(db, "asha@example.com")
    binod = make_user(db, "binod@example.com")
    newcomer = make_user(db, "newcomer@example.com")

    def office() -> Api:
        api = Api(app)
        api.client = TestClient(app, base_url="https://testserver", client=("203.0.113.9", 40000))
        return api

    assert office().login(asha.email).status_code == 200
    assert office().login(binod.email).status_code == 200
    for number in range(6):  # a script trying one password on many accounts
        assert office().login(f"guess{number}@example.com", "Winter2026!").status_code == 401
    assert office().login(asha.email).status_code == 200
    assert office().login(binod.email, "a typing mistake").status_code == 401
    assert office().login(binod.email).status_code == 200
    held_up = office().login(newcomer.email)
    assert held_up.status_code == 429 and error_code(held_up) == "rate_limited"
    assert 0 < int(held_up.headers["retry-after"]) <= 60
    guess = office().login("guess7@example.com", "Winter2026!")
    assert guess.status_code == 429  # the guessing is what is slowed down
    assert Api(app).login(newcomer.email).status_code == 200  # from somewhere else


def test_sign_in_fails_closed_when_valkey_is_down(app: FastAPI, db: Session) -> None:
    make_user(db, "asha@example.com")
    app.state.limiter = RateLimiter("redis://127.0.0.1:1/0")
    response = Api(app).login("asha@example.com")
    assert response.status_code == 503


def test_write_limit_returns_429_with_retry_after(app: FastAPI, db: Session, monkeypatch) -> None:
    user = make_user(db, "asha@example.com")
    api = signed_in(app, user)
    monkeypatch.setattr("app.core.ratelimit.WRITES_PER_MINUTE", 2)
    assert api.post("/auth/activity").status_code == 200
    assert api.post("/auth/activity").status_code == 200
    response = api.post("/auth/activity")
    assert response.status_code == 429
    assert int(response.headers["retry-after"]) >= 1


def test_deactivated_people_are_signed_out_at_once(app: FastAPI, db: Session) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    user = make_user(db, "asha@example.com")
    api = signed_in(app, user)
    admin_api = signed_in(app, admin)
    assert admin_api.patch(f"/admin/users/{user.id}", json={"is_active": False}).status_code == 200
    assert api.get("/auth/me").status_code == 401
    assert Api(app).login(user.email).status_code == 401
    actions = set(db.scalars(select(AuditEvent.action)))
    assert "user.deactivated" in actions


def test_admins_cannot_lock_themselves_out(app: FastAPI, db: Session) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    api = signed_in(app, admin)
    response = api.patch(f"/admin/users/{admin.id}", json={"is_admin": False})
    assert response.status_code == 409
    response = api.patch(f"/admin/users/{admin.id}", json={"account_type": "requester"})
    assert response.status_code == 409


def test_invite_flow_creates_the_account_and_membership(app: FastAPI, db: Session) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    project = make_project(db, "MKT")
    admin_api = signed_in(app, admin)
    created = admin_api.post(
        "/admin/invites",
        json={"email": "new.person@example.com", "project_key": "mkt", "project_role": "viewer"},
    )
    assert created.status_code == 201, created.text
    assert created.json()["invite"]["account_type"] == "staff"
    link = created.json()["link"]
    assert "/accept#token=" in link  # the token travels in the fragment, never in logs
    token = link.split("#token=")[1]

    visitor = Api(app)
    info = visitor.client.post("/api/v1/auth/invites/inspect", json={"token": token})
    assert info.json()["email"] == "new.person@example.com"
    weak = visitor.client.post(
        "/api/v1/auth/invites/accept",
        json={"token": token, "display_name": "New", "password": "short"},
    )
    assert weak.status_code == 422
    accepted = visitor.client.post(
        "/api/v1/auth/invites/accept",
        json={"token": token, "display_name": "  New   Person ", "password": PASSWORD},
    )
    assert accepted.status_code == 200, accepted.text
    assert accepted.json()["user"]["display_name"] == "New Person"
    user = db.scalar(select(User).where(User.email == "new.person@example.com"))
    assert user is not None
    assert db.get(ProjectMember, (project.id, user.id)).role == "viewer"  # type: ignore[union-attr]
    # Single use.
    again = visitor.client.post("/api/v1/auth/invites/inspect", json={"token": token})
    assert again.status_code == 410


def test_expired_and_revoked_invites_are_refused(app: FastAPI, db: Session) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    admin_api = signed_in(app, admin)
    first = admin_api.post("/admin/invites", json={"email": "x@example.com"}).json()
    token = first["link"].split("#token=")[1]
    db.execute(text("UPDATE invites SET expires_at = now() - interval '1 minute'"))
    db.commit()
    assert (
        Api(app).client.post("/api/v1/auth/invites/inspect", json={"token": token}).status_code
        == 410
    )
    second = admin_api.post("/admin/invites", json={"email": "y@example.com"}).json()
    assert admin_api.delete(f"/admin/invites/{second['invite']['id']}").status_code == 204
    token2 = second["link"].split("#token=")[1]
    assert (
        Api(app).client.post("/api/v1/auth/invites/inspect", json={"token": token2}).status_code
        == 410
    )
    existing = admin_api.post("/admin/invites", json={"email": "ADMIN@example.com"})
    assert existing.status_code == 409


def test_admin_reset_link_revokes_every_session(app: FastAPI, db: Session) -> None:
    admin = make_user(db, "admin@example.com", is_admin=True)
    user = make_user(db, "asha@example.com")
    old_api = signed_in(app, user)
    link = signed_in(app, admin).post(f"/admin/users/{user.id}/reset-link").json()["link"]
    token = link.split("#token=")[1]
    visitor = Api(app)
    done = visitor.client.post(
        "/api/v1/auth/password-reset/complete",
        json={"token": token, "password": "a brand new password"},
    )
    assert done.status_code == 200, done.text
    assert old_api.get("/auth/me").status_code == 401
    assert Api(app).login(user.email, "a brand new password").status_code == 200
    reuse = visitor.client.post(
        "/api/v1/auth/password-reset/complete",
        json={"token": token, "password": "another password!"},
    )
    assert reuse.status_code == 410
    actions = set(db.scalars(select(AuditEvent.action)))
    assert {"password_reset.link_created", "password_reset.used"} <= actions


def test_self_service_reset_answers_the_same_for_everyone(client) -> None:
    known = client.post("/api/v1/auth/password-reset/request", json={"email": "a@example.com"})
    unknown = client.post("/api/v1/auth/password-reset/request", json={"email": "zz@example.com"})
    assert known.status_code == unknown.status_code == 202
    assert known.json() == unknown.json()


def test_change_password_signs_out_other_sessions(app: FastAPI, db: Session) -> None:
    user = make_user(db, "asha@example.com")
    phone = signed_in(app, user)
    laptop = signed_in(app, user)
    wrong = laptop.post(
        "/auth/password", json={"current_password": "nope", "new_password": "x" * 12}
    )
    assert wrong.status_code == 422
    ok = laptop.post(
        "/auth/password", json={"current_password": PASSWORD, "new_password": "x" * 12}
    )
    assert ok.status_code == 204
    assert laptop.get("/auth/me").status_code == 200
    assert phone.get("/auth/me").status_code == 401


def test_requester_accounts_sign_in_but_only_reach_the_portal_side(
    app: FastAPI, db: Session
) -> None:
    requester = make_user(db, "req@example.com", account_type="requester")
    api = signed_in(app, requester)
    assert api.user is not None and api.user["account_type"] == "requester"
    assert api.get("/auth/me").json()["user"]["account_type"] == "requester"
    assert api.get("/notifications").status_code == 200
    # Staff-only routes are refused before anything else is looked up.
    response = api.get("/admin/users")
    assert response.status_code == 403
    assert error_code(response) == "forbidden"


def test_the_people_list_asks_for_locks_in_one_round_trip(
    app: FastAPI, db: Session, monkeypatch: pytest.MonkeyPatch
) -> None:
    """One question per person made this page slower with every account added."""
    admin = make_user(db, "admin@example.com", is_admin=True)
    user = make_user(db, "asha@example.com")
    for n in range(5):
        make_user(db, f"person{n}@example.com", f"Person {n}")
    limiter: RateLimiter = app.state.limiter
    for _ in range(5):
        limiter.record_login_failure(user.email, "203.0.113.9")
    assert limiter.locked_emails([]) == set()
    assert limiter.locked_emails([f" {user.email.upper()} ", "nobody@example.com"]) == {user.email}

    def one_at_a_time(*_: object) -> int:
        raise AssertionError("asked about one account at a time")

    monkeypatch.setattr(limiter.redis, "exists", one_at_a_time)
    users = signed_in(app, admin).get("/admin/users").json()["users"]
    assert len(users) == 7
    assert [u["email"] for u in users if u["sign_in_locked"]] == [user.email]


def test_the_current_password_cannot_be_guessed_through_the_change_form(
    app: FastAPI, db: Session
) -> None:
    user = make_user(db, "asha@example.com")
    api = signed_in(app, user)
    guess = {"current_password": "not the password 1", "new_password": "a brand new passphrase"}
    answers = [api.post("/auth/password", json=guess).status_code for _ in range(12)]
    assert answers == [422] * 10 + [429] * 2
    # Even the right one waits now, and says for how long.
    right = api.post("/auth/password", json={**guess, "current_password": PASSWORD})
    assert right.status_code == 429 and int(right.headers["retry-after"]) > 0
    assert Api(app).login(user.email).status_code == 200
