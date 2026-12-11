from __future__ import annotations

import json
import logging

import pytest
from pydantic import ValidationError

from app.logging import JsonFormatter, configure_logging, request_id_var
from tests.conftest import make_settings


def test_invalid_timezone_rejected() -> None:
    with pytest.raises(ValidationError, match="unknown time zone"):
        make_settings(planwise_tz="Mars/Olympus")


def test_sizing_settings_come_from_the_environment(monkeypatch: pytest.MonkeyPatch) -> None:
    for name in ("API_WORKERS", "DB_POOL_SIZE", "DB_MAX_OVERFLOW"):
        monkeypatch.delenv(name, raising=False)
    shipped = make_settings()
    assert (shipped.api_workers, shipped.db_pool_size, shipped.db_max_overflow) == (2, 5, 2)
    monkeypatch.setenv("API_WORKERS", "4")
    monkeypatch.setenv("DB_POOL_SIZE", "8")
    monkeypatch.setenv("DB_MAX_OVERFLOW", "4")
    sized = make_settings()
    assert (sized.api_workers, sized.db_pool_size, sized.db_max_overflow) == (4, 8, 4)
    assert sized.database_connections == 4 * 12 + 7
    with pytest.raises(ValidationError):
        make_settings(api_workers=0)


def test_database_url_escapes_password() -> None:
    settings = make_settings(planwise_app_password="p@ss:w/rd#1")
    url = settings.app_database_url
    assert url.password == "p@ss:w/rd#1"
    assert url.username == "planwise_app"
    assert "p@ss" not in str(url)  # rendered URL hides the password


def test_public_url_follows_the_tls_mode() -> None:
    assert make_settings(planwise_domain="10.10.10.74").public_url == "https://10.10.10.74"
    https = make_settings(planwise_domain="pw.corp", planwise_https_port=8443)
    assert https.public_url == "https://pw.corp:8443"
    plain = make_settings(planwise_domain="10.10.10.74", caddy_tls="off", planwise_http_port=5081)
    assert plain.plain_http and plain.public_url == "http://10.10.10.74:5081"
    assert make_settings(caddy_tls="OFF", planwise_http_port=80).public_url == "http://localhost"


def test_json_formatter_includes_request_id_extra_and_exception() -> None:
    formatter = JsonFormatter()
    token = request_id_var.set("abc12345")
    try:
        try:
            raise ValueError("bad")
        except ValueError:
            record = logging.getLogger("t").makeRecord(
                "t",
                logging.ERROR,
                __file__,
                1,
                "failed %s",
                ("x",),
                exc_info=True,
                extra={"task": "prune"},
            )
            import sys

            record.exc_info = sys.exc_info()
        payload = json.loads(formatter.format(record))
    finally:
        request_id_var.reset(token)
    assert payload["msg"] == "failed x"
    assert payload["request_id"] == "abc12345"
    assert payload["task"] == "prune"
    assert "ValueError: bad" in payload["exc"]


def test_configure_logging_routes_library_loggers_to_root() -> None:
    configure_logging("WARNING")
    assert logging.getLogger().level == logging.WARNING
    assert logging.getLogger("uvicorn.error").handlers == []
    assert logging.getLogger("uvicorn.error").propagate is True
    configure_logging("INFO")
