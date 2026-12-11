"""Demo data for the planning features: project groups, teams, a flagship project with
phases, task lists, sub-tasks, dependencies, bugs, time logs, pages, custom fields, a
workflow rule, followers and documents, plus two more projects built from the gallery.

Called by `app.demo.seed_demo` inside its transaction. Projects are built with the same
builder the template gallery uses, then moved forward in time: work that should be over is
done, work under way is in progress and has time logged against it.
"""

# ruff: noqa: E501 - demo sentences, some in Nepali, read better on one line

from __future__ import annotations

import hashlib
import uuid
from collections.abc import Iterable
from datetime import date, datetime, time, timedelta
from decimal import Decimal
from typing import Any

from sqlalchemy import select
from sqlalchemy.orm import Session

from app.config import Settings
from app.models import (
    Attachment,
    Comment,
    Issue,
    IssueFollower,
    Label,
    Meeting,
    MeetingProposal,
    Phase,
    Project,
    ProjectGroup,
    Status,
    TaskList,
    Team,
    TimeLog,
    User,
)
from app.project_templates import TEMPLATES, T, build_project
from app.services import extras
from app.services.common import utcnow
from app.services.issues import event, insert_issue, issue_key
from app.services.notify import notify
from app.services.projects import add_members, create_project
from app.services.workflow import lock_project

GROUPS = ("Product", "Marketing", "Operations")
TEAMS = {
    "Product team": (
        "Designers and developers.",
        ("asha@example.com", "bikash@example.com", "deepa@example.com", "esha@example.com"),
    ),
    "Operations team": (
        "Office, purchasing and IT.",
        ("chandra@example.com", "firoz@example.com"),
    ),
}

FLAGSHIP: dict[str, Any] = {
    "name": "Mobile app launch",
    "summary": "Design, build and launch the customer mobile app.",
    "phases": [
        {
            "name": "Discovery and design",
            "days": 14,
            "lists": [
                {
                    "name": "Research",
                    "tasks": [
                        T("Interview ten customers", 0, 5, 20, priority=2),
                        T("Review three competitor apps", 1, 3, 9),
                        T("Agree the feature list", 5, 3, 8, after=["Interview ten customers"]),
                        T("Write the product brief", 7, 3, 10, after=["Agree the feature list"]),
                        T("Budget sign-off", 10, 2, 3, after=["Write the product brief"]),
                    ],
                },
                {
                    "name": "Design",
                    "tasks": [
                        T(
                            "Sketch the main screens",
                            7,
                            3,
                            18,
                            subtasks=["Home screen", "Policy summary screen", "Payment screen"],
                            after=["Agree the feature list"],
                        ),
                        T("Choose colours and fonts", 8, 2, 6),
                        T(
                            "Build the clickable prototype",
                            9,
                            4,
                            16,
                            after=["Sketch the main screens"],
                        ),
                        T(
                            "Test the prototype with five users",
                            12,
                            2,
                            8,
                            after=["Build the clickable prototype"],
                        ),
                    ],
                },
            ],
        },
        {
            "name": "Build",
            "days": 21,
            "lists": [
                {
                    "name": "Backend",
                    "tasks": [
                        T("Set up the servers", 0, 3, 12, priority=2),
                        T(
                            "Build sign-in and accounts",
                            2,
                            6,
                            28,
                            subtasks=["Sign-in with phone number", "Password reset", "Profile"],
                            after=["Set up the servers"],
                        ),
                        T("Build the policy API", 7, 7, 30, after=["Build sign-in and accounts"]),
                        T("Connect the payment gateway", 10, 6, 24, priority=2),
                        T("Send SMS and email alerts", 14, 4, 12),
                    ],
                },
                {
                    "name": "Mobile app",
                    "tasks": [
                        T("Set up the app project", 1, 2, 6),
                        T(
                            "Build the home and policy screens",
                            3,
                            8,
                            36,
                            subtasks=["Home screen layout", "Policy list", "Policy detail"],
                            after=["Set up the app project"],
                        ),
                        T(
                            "Build the payment screens",
                            11,
                            6,
                            24,
                            after=["Connect the payment gateway"],
                        ),
                        T("Add Nepali and Hindi text", 12, 5, 14),
                        T(
                            "Sign-in button does nothing on small phones",
                            8,
                            3,
                            4,
                            type="bug",
                            priority=1,
                        ),
                        T(
                            "App closes when a large photo is uploaded",
                            9,
                            5,
                            6,
                            type="bug",
                            priority=2,
                        ),
                        T("Amounts show the wrong currency symbol", 5, 2, 2, type="bug"),
                        T("Policy list scrolls slowly", 13, 4, 5, type="bug", priority=4),
                    ],
                },
            ],
        },
        {
            "name": "Test and launch",
            "days": 12,
            "lists": [
                {
                    "name": "Testing",
                    "tasks": [
                        T("Write the test plan", 0, 2, 6),
                        T("Test on ten phone models", 2, 4, 20, after=["Write the test plan"]),
                        T("Security review", 2, 4, 16, priority=2),
                        T(
                            "Fix problems found in testing",
                            5,
                            4,
                            24,
                            type="bug",
                            priority=2,
                            after=["Test on ten phone models"],
                        ),
                    ],
                },
                {
                    "name": "Launch",
                    "tasks": [
                        T("Prepare the app store pages", 4, 3, 8),
                        T("Train the call centre", 6, 3, 10),
                        T(
                            "Submit the app for review",
                            8,
                            2,
                            3,
                            priority=1,
                            after=["Fix problems found in testing", "Prepare the app store pages"],
                        ),
                        T("Announce the launch", 10, 1, 4, after=["Submit the app for review"]),
                        T("Launch-week support rota", 10, 2, 6),
                    ],
                },
            ],
        },
    ],
}

# Work that is late on purpose, so the dashboards have something to point at.
LATE = {"Test the prototype with five users", "Amounts show the wrong currency symbol"}

PAGES = (
    (
        "Launch plan",
        "## Goal\n\nLaunch the customer mobile app before the new year.\n\n"
        "## What is in the first release\n\n"
        "- Sign in with a phone number\n- See policies and due dates\n- Pay a premium\n\n"
        "## What waits for later\n\n- Claims\n- Chat with an advisor\n\n"
        "## Who decides\n\nAsha owns the plan. Changes to the feature list go through her.",
    ),
    (
        "Kick-off meeting notes",
        "**Present:** Sita, Asha, Bikash, Chandra, Deepa, Esha\n\n"
        "1. Three phases: design, build, test and launch.\n"
        "2. Everyone logs time against tasks each day.\n"
        "3. Bugs are filed as bugs so they show on the Bugs tab.\n\n"
        "**Next meeting:** Monday, 10:00.",
    ),
    (
        "Release checklist",
        "- [ ] All high-priority bugs closed\n- [ ] Security review signed\n"
        "- [ ] App store pages approved\n- [ ] Call centre trained\n- [ ] Rollback plan agreed",
    ),
)

DOCUMENTS = (
    ("Write the product brief", "product-brief.txt", "Product brief\n\nGoal, audience and scope."),
    ("Agree the feature list", "feature-list.csv", "feature,release\nSign in,1\nPay premium,1\n"),
    ("Write the test plan", "test-plan.txt", "Test plan\n\nPhones, cases and who signs off."),
)


def _pick(seed: str, options: tuple[Any, ...]) -> Any:
    return options[int(hashlib.sha256(seed.encode()).hexdigest(), 16) % len(options)]


def _statuses(session: Session, project: Project) -> dict[str, Status]:
    rows = session.scalars(select(Status).where(Status.project_id == project.id))
    return {status.category: status for status in rows}


def _set_status(session: Session, issue: Issue, status: Status, who: uuid.UUID | None) -> None:
    old = session.get(Status, issue.status_id)
    if old is None or old.id == status.id:
        return
    event(
        session,
        issue,
        who,
        "field_changed",
        "status",
        {"id": str(old.id), "name": old.name},
        {"id": str(status.id), "name": status.name},
    )
    issue.status_id = status.id


def advance(
    session: Session,
    settings: Settings,
    project: Project,
    today: date,
    approver: uuid.UUID,
    late: Iterable[str] = (),
) -> None:
    """Move a freshly built project to where it would be today, and log the time spent."""
    late = set(late)
    by_category = _statuses(session, project)
    issues = session.scalars(
        select(Issue).where(Issue.project_id == project.id).order_by(Issue.number)
    ).all()
    children: dict[uuid.UUID, list[Issue]] = {}
    for issue in issues:
        if issue.parent_task_id:
            children.setdefault(issue.parent_task_id, []).append(issue)
    busy: dict[tuple[uuid.UUID, date], Decimal] = {}
    for issue in issues:
        if issue.start_date is None or issue.due_date is None:
            continue
        parent = session.get(Issue, issue.parent_task_id) if issue.parent_task_id else None
        title = parent.title if parent else issue.title
        if issue.due_date < today and title not in late:
            target = "done"
        elif issue.start_date <= today:
            target = "in_progress"
            # A task under way has its first sub-task finished.
            if parent and children[parent.id][0].id == issue.id:
                target = "done"
        else:
            continue
        _set_status(session, issue, by_category[target], issue.assignee_id)
        issue.created_at = datetime.combine(
            min(issue.start_date - timedelta(days=4), today), time(9, 30), settings.tz
        )
        if target == "done":
            issue.resolved_at = datetime.combine(
                min(issue.due_date, today), time(17, 0), settings.tz
            )
        if issue.id in children or issue.assignee_id is None:
            continue  # time is logged on the sub-tasks
        budget = (issue.estimate_hours or Decimal(6)) * (
            Decimal("1.0") if target == "done" else Decimal("0.6")
        )
        day = issue.start_date
        while day <= min(issue.due_date, today) and budget > 0:
            if day.weekday() < 5:
                key = (issue.assignee_id, day)
                free = Decimal(8) - busy.get(key, Decimal(0))
                wanted = Decimal(str(_pick(f"{issue.number}{day}", (2, 2.5, 3, 4, 1.5))))
                hours = min(wanted, free, budget)
                if hours >= Decimal("0.5"):
                    busy[key] = busy.get(key, Decimal(0)) + hours
                    budget -= hours
                    age = (today - day).days
                    approval = "approved" if age > 6 else "pending"
                    if age > 6 and _pick(f"r{issue.number}{day}", tuple(range(14))) == 0:
                        approval = "rejected"
                    session.add(
                        TimeLog(
                            project_id=project.id,
                            issue_id=issue.id,
                            user_id=issue.assignee_id,
                            log_date=day,
                            hours=hours,
                            is_billable=issue.type != "bug",
                            note=_pick(
                                f"n{issue.number}{day}",
                                ("", "", "Worked with the team", "Review and fixes", "First pass"),
                            ),
                            approval=approval,
                            decided_by=approver if approval != "pending" else None,
                            decided_at=utcnow() if approval != "pending" else None,
                        )
                    )
            day += timedelta(days=1)
    session.flush()


def _group(session: Session, name: str) -> ProjectGroup:
    group = session.scalar(select(ProjectGroup).where(ProjectGroup.name == name))
    if group is None:
        group = ProjectGroup(name=name)
        session.add(group)
        session.flush()
    return group


def _exists(session: Session, key: str) -> bool:
    return session.scalar(select(Project.id).where(Project.key == key)) is not None


def _documents(
    session: Session, settings: Settings, project: Project, tasks: dict[str, Issue]
) -> None:
    """Small text files attached to tasks, so the Documents tab has something to list."""
    from app.services.attachments import storage_root

    for title, filename, body in DOCUMENTS:
        issue = tasks[title]
        data = body.encode()
        attachment_id = uuid.uuid4()
        storage_key = f"{utcnow():%Y/%m}/{attachment_id}"
        try:
            path = storage_root(settings) / storage_key
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(data)
        except OSError:
            return  # no writable attachment store here: skip the documents
        session.add(
            Attachment(
                id=attachment_id,
                project_id=project.id,
                issue_id=issue.id,
                state="attached",
                uploaded_by=issue.assignee_id or issue.reporter_id,
                filename=filename,
                storage_key=storage_key,
                mime_type="text/csv" if filename.endswith(".csv") else "text/plain",
                size_bytes=len(data),
                sha256=hashlib.sha256(data).hexdigest(),
            )
        )


def _flagship(
    session: Session, settings: Settings, users: dict[str, User], today: date, group: ProjectGroup
) -> int:
    admin, asha = users["demo-admin@example.com"], users["asha@example.com"]
    start = today - timedelta(days=24)
    project = create_project(
        session,
        admin.id,
        "APP",
        "Mobile app launch",
        "Design, build and launch the customer mobile app. Three phases, six task lists.",
        owner_id=asha.id,
        group_id=group.id,
        start_date=start,
        template_key=None,
    )
    people = [
        users[email]
        for email in (
            "demo-admin@example.com",
            "asha@example.com",
            "bikash@example.com",
            "chandra@example.com",
            "deepa@example.com",
            "esha@example.com",
        )
    ]
    add_members(session, project.id, [p.id for p in people], "member")
    add_members(session, project.id, [users["firoz@example.com"].id], "viewer")
    tasks = build_project(session, project, admin.id, FLAGSHIP, start, [p.id for p in people])

    # Custom fields, with values on a few tasks.
    platform = extras.insert_field(
        session, project.id, "Platform", "select", ["Android", "iPhone", "Both"]
    )
    cost = extras.insert_field(session, project.id, "Cost (NPR)", "number")
    for title, where, amount in (
        ("Build the home and policy screens", "Both", None),
        ("Sign-in button does nothing on small phones", "Android", None),
        ("App closes when a large photo is uploaded", "iPhone", None),
        ("Connect the payment gateway", "Both", 250000),
        ("Set up the servers", None, 180000),
    ):
        values: dict[str, Any] = {}
        if where:
            values[str(platform.id)] = where
        if amount:
            values[str(cost.id)] = amount
        tasks[title].custom_fields = values

    labels = {}
    for name, color in (("Customer", "blue"), ("Urgent", "red"), ("Design", "purple")):
        label = Label(project_id=project.id, name=name, color=color)
        session.add(label)
        labels[name] = label
    session.flush()

    advance(session, settings, project, today, asha.id, LATE)

    done = _statuses(session, project)["done"]
    extras.insert_rule(
        session,
        project.id,
        admin.id,
        {
            "name": "Tell the project owner when a task is done",
            "trigger": "status_changed",
            "to_status_id": done.id,
            "action": "notify_user",
            "action_user_id": asha.id,
        },
    )
    extras.insert_rule(
        session,
        project.id,
        admin.id,
        {
            "name": "New work is high priority until planned",
            "trigger": "created",
            "action": "set_priority",
            "action_priority": 2,
            "is_active": False,
        },
    )
    for title, body in PAGES:
        extras.insert_page(session, project.id, asha.id, title, body)

    locked = lock_project(session, project.id)
    build = session.scalar(
        select(TaskList).where(TaskList.project_id == project.id, TaskList.name == "Backend")
    )
    insert_issue(
        session,
        locked,
        admin.id,
        {
            "title": "Weekly status report",
            "assignee_id": admin.id,
            "task_list_id": build.id if build else None,
            "start_date": today - timedelta(days=today.weekday()),
            "due_date": today - timedelta(days=today.weekday()) + timedelta(days=4),
            "estimate_hours": 2,
            "recurrence": {"unit": "week", "interval": 1, "remaining": None},
            "description_md": "Repeats every week: finishing it creates next week's report.",
        },
    )

    for title in (
        "Connect the payment gateway",
        "Build the policy API",
        "App closes when a large photo is uploaded",
    ):
        session.add(
            IssueFollower(project_id=project.id, issue_id=tasks[title].id, user_id=admin.id)
        )
    gateway, crash = (
        tasks["Connect the payment gateway"],
        tasks["App closes when a large photo is uploaded"],
    )
    session.add_all(
        [
            Comment(
                issue_id=gateway.id,
                author_id=users["bikash@example.com"].id,
                body_md="The bank sent the test keys. Sandbox payments work from today.",
            ),
            Comment(
                issue_id=gateway.id,
                author_id=asha.id,
                body_md=f"@[Sita](user:{admin.id}) can you confirm the settlement account?",
            ),
            Comment(
                issue_id=crash.id,
                author_id=users["deepa@example.com"].id,
                body_md="Happens with photos above 8 MB. Smaller ones upload fine.",
            ),
        ]
    )
    for issue, actor, kind, extra in (
        (gateway, asha, "mentioned", {}),
        (
            tasks["Build the policy API"],
            users["bikash@example.com"],
            "status_changed",
            {"status": "In Progress"},
        ),
        (
            tasks["Set up the servers"],
            users["chandra@example.com"],
            "status_changed",
            {"status": "Done"},
        ),
        (crash, asha, "commented", {}),
    ):
        notify(
            session,
            settings,
            kind=kind,
            recipients=[admin.id],
            actor_id=actor.id,
            project_id=project.id,
            issue_id=issue.id,
            payload={
                "issue_key": issue_key(project, issue),
                "issue_title": issue.title,
                "actor_name": actor.display_name,
                **extra,
            },
        )
    _documents(session, settings, project, tasks)
    _meeting(session, project, users, today)
    session.flush()
    return len(tasks) + 1


def _from_gallery(
    session: Session,
    settings: Settings,
    users: dict[str, User],
    today: date,
    *,
    key: str,
    name: str,
    description: str,
    template: str,
    start: date,
    owner: str,
    group: ProjectGroup,
    members: tuple[str, ...],
) -> int:
    admin = users["demo-admin@example.com"]
    project = create_project(
        session,
        admin.id,
        key,
        name,
        description,
        owner_id=users[owner].id,
        group_id=group.id,
        start_date=start,
        template_key=template,
    )
    people = [users[email].id for email in members]
    add_members(session, project.id, people, "member")
    tasks = build_project(session, project, admin.id, TEMPLATES[template], start, people)
    advance(session, settings, project, today, users[owner].id)
    return len(tasks)


def _plan_existing(
    session: Session, users: dict[str, User], today: date, groups: dict[str, ProjectGroup]
) -> None:
    """Give the two small team projects an owner, a group, dates and one phase."""
    for key, owner, group, phase_name, list_name in (
        ("MKT", "asha@example.com", "Marketing", "Dashain campaign", "Campaign work"),
        ("OPS", "chandra@example.com", "Operations", "This month", "Office requests"),
    ):
        project = session.scalar(select(Project).where(Project.key == key))
        if project is None or project.group_id is not None:
            continue
        project.owner_id = users[owner].id
        project.group_id = groups[group].id
        project.start_date = today - timedelta(days=12)
        project.end_date = today + timedelta(days=18)
        phase = Phase(
            project_id=project.id,
            name=phase_name,
            owner_id=users[owner].id,
            start_date=project.start_date,
            end_date=project.end_date,
        )
        session.add(phase)
        session.flush()
        task_list = TaskList(project_id=project.id, phase_id=phase.id, name=list_name)
        session.add(task_list)
        session.flush()
        for issue in session.scalars(
            select(Issue).where(Issue.project_id == project.id, Issue.type != "epic")
        ):
            issue.task_list_id = task_list.id
            if issue.due_date:
                issue.start_date = issue.due_date - timedelta(days=3)
                issue.estimate_hours = Decimal(_pick(issue.title, (2, 4, 6, 8)))


MEETING_MINUTES = """## Discussed

- **Testing.** Five of the eight test users have finished. Two could not find where to pay a premium; the button sits below the fold on small phones.
- **Payments.** The payment gateway's test account works. The live account needs a signed form from Finance.
- **Launch date.** The store review takes up to a week, so the build has to be sent a week before the launch.

## Agreed

- The payment button moves to the top of the policy screen before more testing.
- The launch stays on the planned date as long as the store build goes in on time.

## Open questions

- Who signs the payment gateway form if the Finance head is still away?
"""

MEETING_HEARD = (
    "[00:00] नमस्ते सबैलाई, आज launch readiness review गरौं। सुरुमा testing को status।",
    "[00:29] Testing मा आठ जना मध्ये पाँच जनाले सकिसके। दुई जनाले premium तिर्ने button भेट्टाएनन्।",
    "[00:58] त्यो button सानो phone मा तल पर्छ। Policy screen को माथि सार्नुपर्छ, Deepa ले शुक्रबार सम्म गर्छिन्।",
    "[01:27] Payment gateway को test account चल्यो। Live account को लागि Finance बाट form चाहिन्छ, Chandra ले follow up गर्ने।",
    "[01:56] Store review एक हप्ता लाग्न सक्छ। त्यसैले build launch भन्दा एक हप्ता अगाडि पठाउनुपर्छ। Bikash ले release checklist बनाउने।",
    "[02:25] Launch announcement को draft Asha ले अर्को बुधबार सम्म तयार गर्ने। अरू केही छ? छैन भने धन्यवाद।",
)

MEETING_TASKS = (
    (
        "Move the payment button to the top of the policy screen",
        "Two of five test users could not find where to pay. On small phones the button is below the fold.",
        "deepa@example.com", "Deepa", 3, "by Friday", "Mobile app", 2,
        "[00:58] त्यो button सानो phone मा तल पर्छ। Policy screen को माथि सार्नुपर्छ, Deepa ले शुक्रबार सम्म गर्छिन्।",
    ),
    (
        "Get the payment gateway form signed by Finance",
        "The live payment account needs a signed form. Find out who signs if the Finance head is away.",
        "chandra@example.com", "Chandra", None, "", "Backend", 2,
        "[01:27] Live account को लागि Finance बाट form चाहिन्छ, Chandra ले follow up गर्ने।",
    ),
    (
        "Write the release checklist for the store build",
        "The store review can take a week, so the build goes in one week before the launch.",
        "bikash@example.com", "Bikash", None, "", "Launch", 3,
        "[01:56] Bikash ले release checklist बनाउने।",
    ),
    (
        "Draft the launch announcement",
        "",
        "asha@example.com", "Asha", 8, "by next Wednesday", "Launch", 3,
        "[02:25] Launch announcement को draft Asha ले अर्को बुधबार सम्म तयार गर्ने।",
    ),
    (
        "Finish testing with the last three users",
        "Three of the eight test users have not finished yet.",
        None, "the testing team", None, "", "Testing", 3,
        "[00:29] Testing मा आठ जना मध्ये पाँच जनाले सकिसके।",
    ),
)  # fmt: skip


def _meeting(session: Session, project: Project, users: dict[str, User], today: date) -> None:
    """A finished meeting, as the optional Meetings and AI feature leaves it: minutes, the
    text of what was said, and proposed tasks waiting for a person. No recording is kept,
    and nothing here was sent anywhere: it is demo data."""
    asha = users["asha@example.com"]
    asha.ai_access = True
    now = utcnow()
    meeting = Meeting(
        project_id=project.id,
        created_by=asha.id,
        title="Launch readiness review",
        held_on=today - timedelta(days=1),
        language="ne-IN",
        minutes_language="en",
        source="recording",
        status="ready",
        stage="writing",
        consent_at=now - timedelta(days=1),
        duration_seconds=2340,
        size_bytes=9_400_000,
        pieces_total=81,
        pieces_done=81,
        summary=(
            "Testing is going well but two users could not find the payment button. The launch "
            "date stays, provided the store build goes in a week early."
        ),
        minutes_md=MEETING_MINUTES,
        decisions=[
            "Move the payment button to the top of the policy screen.",
            "Keep the launch date; send the store build one week before it.",
        ],
        transcript="\n".join(MEETING_HEARD),
        transcript_clean="\n".join(MEETING_HEARD),
        audio_state="deleted",
        usage={
            "speech_calls": 81,
            "speech_seconds": 2340,
            "ai_calls": 6,
            "ai_input_tokens": 21400,
            "ai_output_tokens": 5200,
        },
        processed_at=now - timedelta(hours=20),
    )
    session.add(meeting)
    session.flush()
    lists = {
        row.name: row.id
        for row in session.scalars(select(TaskList).where(TaskList.project_id == project.id))
    }
    for position, (
        title,
        text,
        owner,
        spoken,
        due_in,
        due_spoken,
        task_list,
        priority,
        quote,
    ) in enumerate(MEETING_TASKS):
        session.add(
            MeetingProposal(
                meeting_id=meeting.id,
                position=position,
                title=title,
                description=text,
                assignee_id=users[owner].id if owner else None,
                assignee_spoken=spoken,
                due_date=today + timedelta(days=due_in) if due_in is not None else None,
                due_spoken=due_spoken,
                task_list_id=lists.get(task_list),
                priority=priority,
                quote=quote,
            )
        )


def seed_plan(session: Session, settings: Settings, users: dict[str, User], today: date) -> int:
    groups = {name: _group(session, name) for name in GROUPS}
    for name, (description, emails) in TEAMS.items():
        if session.scalar(select(Team.id).where(Team.name == name)) is None:
            extras.insert_team(session, name, description, [users[e].id for e in emails])
    _plan_existing(session, users, today, groups)
    created = 0
    if not _exists(session, "APP"):
        created += _flagship(session, settings, users, today, groups["Product"])
    if not _exists(session, "WEB"):
        created += _from_gallery(
            session,
            settings,
            users,
            today,
            key="WEB",
            name="Website redesign",
            description="New public website: design, build, test and ship.",
            template="software-release",
            start=today - timedelta(days=13),
            owner="bikash@example.com",
            group=groups["Product"],
            members=("bikash@example.com", "deepa@example.com", "esha@example.com"),
        )
    if not _exists(session, "EVT"):
        created += _from_gallery(
            session,
            settings,
            users,
            today,
            key="EVT",
            name="Annual partner meet",
            description="Venue, guests and the day itself.",
            template="event",
            start=today + timedelta(days=5),
            owner="chandra@example.com",
            group=groups["Operations"],
            members=("chandra@example.com", "firoz@example.com", "asha@example.com"),
        )
    return created
