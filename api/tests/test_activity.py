"""F-02: the activity log, for global admins only, with CSV and Excel downloads."""

from __future__ import annotations

import csv
import io
import zipfile
from datetime import date, timedelta
from itertools import pairwise

from fastapi import FastAPI
from sqlalchemy.orm import Session

from app.services.xlsx import workbook
from tests.helpers import make_project, make_user, signed_in


def test_activity_log_lists_actions_newest_first_with_filters(app: FastAPI, db: Session) -> None:
    admin = make_user(db, "admin@example.com", "Sita Admin", is_admin=True)
    lead = make_user(db, "lead@example.com", "Asha Lead")
    make_project(db, "MKT", {lead: "admin"})
    make_project(db, "OPS", {lead: "admin"})
    boss, asha = signed_in(app, admin), signed_in(app, lead)

    item = asha.post("/projects/MKT/issues", json={"title": "Print flyers"}).json()
    statuses = {s["name"]: s["id"] for s in asha.get("/projects/MKT/statuses").json()}
    asha.post(f"/issues/{item['key']}/move", json={"status_id": statuses["In Progress"]})
    log = asha.post(f"/issues/{item['key']}/time-logs", json={"hours": 1.5}).json()
    asha.post(f"/projects/MKT/time-logs/{log['id']}/reject")
    asha.post("/projects/OPS/issues", json={"title": "Check the van"})

    # Only global admins see it.
    assert asha.get("/admin/activity").status_code == 403
    assert asha.get("/admin/activity.csv").status_code == 403

    entries = boss.get("/admin/activity").json()["entries"]
    whats = [e["what"] for e in entries]
    assert whats[0] == "Created the item"  # newest first: the OPS task
    assert entries[0]["project"]["key"] == "OPS"
    assert "Moved from To Do to In Progress" in whats
    assert any(w.startswith("Logged 1.5 h") for w in whats)
    assert any(w.startswith("Rejected 1.5 h logged by Asha Lead") for w in whats)
    assert all(e["at"] >= n["at"] for e, n in pairwise(entries))

    mkt = boss.get("/admin/activity", params={"project": "mkt"}).json()["entries"]
    assert mkt and all(e["project"]["key"] == "MKT" for e in mkt)
    assert {e["area"] for e in mkt} >= {"Task", "Status", "Time"}

    mine = boss.get("/admin/activity", params={"user": str(admin.id)}).json()["entries"]
    assert all(e["actor"]["id"] == str(admin.id) for e in mine)
    assert not any(e["area"] == "Task" for e in mine)

    tomorrow = date.today() + timedelta(days=2)
    later = boss.get("/admin/activity", params={"start": str(tomorrow)}).json()
    assert later["entries"] == []
    assert (
        boss.get(
            "/admin/activity", params={"start": str(tomorrow), "end": "2020-01-01"}
        ).status_code
        == 422
    )
    assert boss.get("/admin/activity", params={"project": "NOPE"}).status_code == 404

    # Downloads match the page and are written to the audit trail.
    download = boss.get("/admin/activity.csv", params={"project": "MKT"})
    assert download.status_code == 200
    assert "attachment" in download.headers["content-disposition"]
    rows = list(csv.reader(io.StringIO(download.content.decode("utf-8-sig"))))
    assert rows[0] == ["When", "Who", "Project", "Item", "Area", "What happened"]
    assert len(rows) - 1 == len(mkt)
    assert [r[3] for r in rows].count(f"{item['key']} Print flyers") >= 3

    excel = boss.get("/admin/activity.xlsx")
    assert excel.headers["content-type"].startswith("application/vnd.openxmlformats")
    with zipfile.ZipFile(io.BytesIO(excel.content)) as archive:
        sheet = archive.read("xl/worksheets/sheet1.xml").decode()
    assert "What happened" in sheet and "Print flyers" in sheet

    assert boss.get("/admin/activity").json()["entries"][0]["what"].startswith("Activity xlsx")


def test_excel_cells_stay_text_and_valid_xml() -> None:
    data = workbook("Log: one/two", ["A", "B"], [["=SUM(1)", 2], ["a & <b>\x01", None]])
    with zipfile.ZipFile(io.BytesIO(data)) as archive:
        sheet = archive.read("xl/worksheets/sheet1.xml").decode()
        book = archive.read("xl/workbook.xml").decode()
    assert '<c r="A2" s="0" t="inlineStr"><is><t xml:space="preserve">=SUM(1)</t>' in sheet
    assert '<c r="B2" s="0"><v>2</v></c>' in sheet
    assert "a &amp; &lt;b&gt;</t>" in sheet
    assert 'name="Log  one two"' in book
