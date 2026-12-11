"""Issue templates, defined in code (architecture.md 8, A16).

Each template fills the description with short headings and prompts. Lines a person
leaves unchanged are not indexed for search (architecture.md 7).
"""

from __future__ import annotations

from dataclasses import dataclass

FEEDBACK_PROJECT = "FEED"


@dataclass(frozen=True)
class Template:
    key: str
    name: str
    summary: str
    type: str
    body: str
    projects: tuple[str, ...] | None = None  # None: every project

    @property
    def lines(self) -> frozenset[str]:
        return frozenset(line.strip() for line in self.body.splitlines() if line.strip())


TEMPLATES: tuple[Template, ...] = (
    Template(
        "request",
        "Request",
        "Ask a team for something",
        "task",
        "**What do you need?**\n_Describe what you'd like done._\n\n"
        "**Why is it needed?**\n_Who benefits, or what happens if it isn't done._\n\n"
        "**By when?**\n_Add a due date if there's a deadline._",
    ),
    Template(
        "bug",
        "Bug",
        "Something isn't working",
        "bug",
        "**What happened?**\n_Describe what went wrong._\n\n"
        "**What did you expect?**\n_What should have happened instead._\n\n"
        "**Steps to see it**\n1. _First step_\n2. _Second step_\n\n"
        "**Screenshots**\n_Paste or drop screenshots here._",
    ),
    Template(
        "content",
        "Content task",
        "Write, design or publish something",
        "task",
        "**What is the content?**\n_Post, article, video, flyer…_\n\n"
        "**Audience and channel**\n_Who will see it, and where._\n\n"
        "**Key message**\n_The one thing people should remember._\n\n"
        "**Links and files**\n_Briefs, drafts, brand assets._",
    ),
    Template("blank", "Blank", "Start from an empty page", "task", ""),
    Template(
        "use_case",
        "Our use case",
        "Something your team needs Planwise to handle",
        "story",
        "**Team**\n_Which team this is for._\n\n"
        "**What we need to do**\n_Describe the work, as you do it today._\n\n"
        "**How we'll know it works**\n_What has to be true before we switch over._",
        projects=(FEEDBACK_PROJECT,),
    ),
    Template(
        "missing",
        "Something's missing",
        "Planwise can't do something you need",
        "task",
        "**What's missing?**\n_What you tried to do._\n\n"
        "**How do you work around it today?**\n_Spreadsheets, chat, email…_",
        projects=(FEEDBACK_PROJECT,),
    ),
)

BY_KEY = {template.key: template for template in TEMPLATES}


def for_project(project_key: str) -> list[Template]:
    return [t for t in TEMPLATES if t.projects is None or project_key in t.projects]


def strip_unchanged(template_key: str | None, description: str) -> str:
    """The description without template lines that were left as they are."""
    template = BY_KEY.get(template_key or "")
    if template is None or not template.body:
        return description
    lines = template.lines
    return "\n".join(line for line in description.splitlines() if line.strip() not in lines)
