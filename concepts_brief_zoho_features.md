# Planwise: Zoho Projects feature parity for the demo

* **Author:** Diwakar Adhikari
* **Date:** 2026-12-03

## Overview

The concept is to extend Planwise, before a demo on 5 Dec 2026, with as many non-AI Zoho Projects features as fit in two days. Features are built in order of how visible they are in a walkthrough, and each must work on seeded demo data. The work-item hierarchy becomes Project > Phase > Task list > Task > Sub-task. The target user is the audience of that demo. The value is a self-hosted tracker that reads as "like Zoho Projects" on one 2 vCPU / 4 GB VM with no third-party service.

The concept cannot be built as written. Seven reviewers read the code and all seven reached the same three conclusions:

1. **There is no stopping rule.** "As many as fit" has no cut line, no freeze time and no test for "working end to end". The reviewers' estimates say the must-show set alone fills the two days.
2. **The hierarchy is not decided, and the code forbids it today.** `issues.parent_id` means "epic parent" in a database check, a service rule, the UI, the CSV and a test. Keeping epics and sprints while adding phases and task lists gives a task four groupings.
3. **There is no safe ground to build on.** Phase 7 is uncommitted, including the untracked seed. The seed refuses to run on the default compose stack and cannot top up or reset an existing database.

Of the 64 rows, the code covers 5, partly covers 20, and lacks 31. Eight are out of scope by the owner's decision. The brief proposes a build order in three tiers with a freeze at 18:00 on 4 Dec. If only the first tier lands, about 21 of the 56 non-AI rows can be shown. If all three land, about 35.

Nothing was run for this review. All sizes and hour budgets are reviewer judgement from reading the code.

## Analysis

Paths in this section are relative to `C:/Users/Diwakar.Adhikari01/Desktop/JIRA-opensource`.

### Reviewer status

| Reviewer | Status |
| --- | --- |
| `egm-design` | completed |
| `egm-codebase-details` | completed |
| `egm-zoom-out` | completed |
| `egm-comprehension` | completed |
| `egm-implementation-readiness` | completed |
| `egm-structural` | completed |
| `egm-inventive-catalyst` | completed |

All seven completed on the first attempt. None could run tests, CI or git commands. None could check whether new npm or Python packages install on the build network.

### Blockers

**B1. No cut line, freeze or definition of done.** (all seven lenses)
The concept gives no minimum, no stop time and no rule for a half-built feature. One reviewer sized the must-show set at about 22 agent-hours with 6 more needed in reserve. Another assumed 20 agent-hours in total and placed the cut line after the Gantt. A half-built feature with a navigation link is the worst outcome for a demo. The ranking key, "visible in a walkthrough", also does not exist yet, because no walkthrough script is written.

**B2. The hierarchy mapping is undecided and the reviewers split on it.** (all seven lenses)
- An epic is not a table. It is an `issues` row with `type = 'epic'` (`api/app/models/base.py:20`).
- `issues.parent_id` is the only parent link and it is reserved for epics: the check `NOT (type = 'epic' AND parent_id IS NOT NULL)` (`api/app/models/issue.py:74`), the service rule "Only an epic can contain other items" (`api/app/services/issues.py:183-199`), the children list for epics only (`api/app/services/issues.py:159-165`), the CSV column `epic` (`api/app/services/reports.py`), `EpicSelect` (`web/src/components/issue/fields.tsx:88-103`) and the test `test_epics_hold_items_one_level_deep` (`api/tests/test_issues.py:182-197`).
- Phases, task lists and sub-tasks do not exist as a table, a type or a field.
- The reviewers proposed three different mappings. See "Hierarchy mapping" below. The choice must be made before the first migration, because roll-up, Gantt, templates and the seed all sit on it.

**B3. The fields that the visible features rest on are absent.** (codebase-details, comprehension, readiness)
`issues` has `due_date` and `story_points` only. It has no start date, no estimate and no percent complete (`api/app/models/issue.py:96-121`). `projects` has no owner, dates, group or visibility (`api/app/models/project.py:42-53`). Gantt, roll-up, strict project, dependencies and timesheets all need these first. Visibility order and dependency order disagree: the most visible screens sit downstream of the least visible schema work.

**B4. The Phase 7 work is uncommitted, so there is no rollback point.** (zoom-out, structural, readiness, design, catalyst)
Eleven files are modified and six are untracked, including `api/app/demo.py` and `api/tests/test_cli.py`. One wrong `git clean`, `stash` or `checkout` loses the seed. CI has never run on this tree, so the first red build cannot be traced to Phase 7 or to a new feature. Feature work will edit the same files (`demo.py`, `cli.py`, `docker-compose.yml`, `README.md`).

**B5. Demo data cannot be seeded on the default stack, topped up or reset.** (six lenses)
- `seed-demo` exits when `PLANWISE_ENV=production` (`api/app/cli.py:165-168`). `docker-compose.yml:13` sets production. Only `compose.dev.yml:15` sets development.
- The seed skips any project whose key exists (`api/app/demo.py:126-127`). New seed content never reaches a seeded database.
- The app role cannot delete history rows (`api/alembic/versions/0002_core_schema.py:817`), so there is no in-app reset.
- `docker compose down -v` also deletes `caddy_data`, which holds the internal CA. The presenter's browser would then show a certificate warning.
- Seed dates are relative to the seed day. Data seeded on 3 Dec is stale on 5 Dec.

**B6. The approved documents say the opposite of the concept.** (comprehension, structural, zoom-out, readiness, design)
`docs/requirements.md:7` says "Optimise for simplicity and maintainability over feature count". `docs/architecture.md:50-56` lists sub-tasks, time tracking, custom fields, automations, issue links, UI-editable templates and following items as non-goals. Assumption A7 (`docs/architecture.md:743`) says "There are no sub-tasks". A coding agent that reads these will refuse or water down half the list unless the brief says which document wins.

**B7. Four groups of rows need a permission model that does not exist.** (design, zoom-out, structural)
Client users (15), internal phases (20), custom profiles (14) and module permissions (52) need row-level or per-module rules. The policy is project-granular with a linear role rank (`api/app/authz/registry.py`). Hiding internal items from a client means filtering at least a dozen read paths. Public projects (12) change `visible_project_ids` and break the generated non-member 404 tests.

### Major findings

**M1. The generated permission tests do not cover the routes most likely to leak.** (design, codebase-details)
`project_routes()` in `api/tests/test_authz.py:115-123` walks `PROJECT_RESOURCES` only. Actions on the `user` resource return from `authorize` with no project check (`api/app/authz/policy.py:196-197`). A home dashboard, weekly timesheet or "My approvals" page that forgets `visible_project_ids` passes every generated test. The body-ID cross-project test is hand-written and covers five fields (`api/tests/test_issues.py:153-179`).

**M2. Each new project-scoped resource has a fixed cost of four edits.** (five lenses)
The `Resource` literal and `PROJECT_RESOURCES` (`api/app/authz/registry.py:24-31`), `LOOKUPS` (`api/app/authz/policy.py:181-189`), and the `World` fixture (`api/tests/test_authz.py:60-105`). If the fixture is missed, `fill()` substitutes a random UUID and the Viewer tests see 404 where they expect 403.

**M3. Lists that back database CHECKs can drift without any test failing.** (readiness, design, codebase-details)
Issue types and event kinds are `text` with CHECK. `alembic check` does not compare CHECK constraints or server defaults. A new kind in Python with no migration passes CI and returns a 500 on the first insert during the demo. Notification kinds are asserted in `api/app/services/notify.py:80`. The issue type list is repeated in five or six places.

**M4. Existing screens will break when sub-tasks appear in the issues table.** (design, catalyst)

| Screen | Query or component | Failure |
| --- | --- | --- |
| Board | `board._visible` (`api/app/services/board.py:41-57`), the ETag, `board.tsx` | Sub-tasks show as cards and inflate totals. Roll-up on cards goes stale. |
| Issue page | `issue_detail` line 159, the Epic field in `issue-view.tsx` | Sub-tasks not listed. An Epic change overwrites the parent if one column is shared. |
| List | `list_issues` keyset paging, `issue-list.tsx` | A parent on page 1 and its sub-tasks on page 2. |
| Dashboard, project list | `project_stats`, `list_projects` open count | Numbers disagree with roll-up unless one counting rule is used. |
| CSV | `export_rows`, `CSV_COLUMNS` | Wrong headers, blank parent. |
| Saved filters | `FilterQueryV1` (`api/app/services/search.py:149-163`) | Unknown keys are dropped without an error. |
| Create dialog | `useDraft` in `create-dialog.tsx` | Old drafts restore without the new fields. |

**M5. Status changes have more than one write path.** (design, catalyst)
`update_issue` and `board.move` each set `resolved_at` and notify. A rule or roll-up hook placed in one will not fire on a Kanban drag, which is the most visible action in the demo.

**M6. `create_issue` is tied to the HTTP request.** (design, codebase-details)
It needs a `Ctx` with a FastAPI request (`api/app/services/issues.py:276-297`). The worker, a template function and the seed cannot call it. The seed hand-builds `Issue` rows today (`api/app/demo.py:167`), which bypasses validation and search text.

**M7. CI gates every addition.** (five lenses)
Coverage must be 80 % overall and on `app/services` plus `app/authz` (`.github/workflows/ci.yml:39-46`). A route walk fails any route with no registered action. One test asserts a single Alembic head and a clean `alembic check` (`api/tests/test_database.py:120-124`). Test clean-up truncates `users, projects, job_runs` only (`api/tests/conftest.py:45`), so a new table with no path to those keeps rows between tests.

**M8. Rolling back a feature by reverting its commit breaks start-up.** (readiness)
The revert removes the revision file. The database is then ahead of the code, `migrate` exits 1, and `api`, `worker` and `backup` wait on it. Rollback means revert plus database reset, or hiding the tab.

**M9. No chart, Gantt or spreadsheet library is present.** (five lenses)
`web/package.json:12-24` has dnd-kit and TanStack Query only. The dashboard draws bars with plain divs. `api/pyproject.toml` has no XLSX library. A new package must pass the Linux-lockfile rule, `npm audit` or `pip-audit --strict`, the page CSP and React 19. `docs/architecture.md:837` records a registry that was blocked on the build network.

**M10. Three classes of rows cannot be shown live as built.** (structural, design, zoom-out)
- Time-triggered: reminders (29), recurring tasks (30), scheduled export (34). Periodic jobs run once per day per key, so a rehearsal uses up the day's run.
- Second login: timesheet approval (40), public projects (12), client users (15).
- Email: the stack has no mail catcher. Without `SMTP_HOST` every email is skipped (`api/app/services/notify.py:26-27`). `notify()` also drops the actor as a recipient, so a presenter who triggers their own alert sees no bell.

**M11. Infrastructure limits constrain import.** (structural, readiness, codebase-details)
Request bodies are capped at 1 MB except on the uploads path (`deploy/caddy/Caddyfile:68-86`). The upload allowlist has CSV and XLSX but not JSON or MPP.

**M12. Words collide.** (comprehension, structural)
"Phase" means build phase 0 to 7 in the docs, tests and commit titles, and a work item in the feature list. "Template" has three meanings, "dashboard" three, "team" two, "resource" two, "workflow" two. The work item is "issue" in code and URLs, "item" in the UI and "task" in Zoho. Playwright selects by visible text (`e2e/tests/board.spec.ts:55`, `e2e/tests/issues.spec.ts:38`), so a rename can break the e2e suite.

**M13. The feature list is not shaped as a build input.** (structural, comprehension)
It has no column for current state, depth, walkthrough step or keep/cut. Rows 10, 22, 15, 24 and 64 straddle a scope line. Sub-tasks have no row of their own. The data model sketch refers to entities it never defines (`group_id`, `template_id`), has no member table for teams, and clashes with the built schema (`status` text against `status_id`, `tags[]` against `issue_labels`).

### Nits

- 5 Dec 2026 is a Saturday. Seed time logs relative to the demo day and check that "this week" on the timesheet has data.
- All seeded rows have `created_at` of "now" and empty descriptions. Weekly charts are flat and task pages look bare.
- The seed adds a comment that mentions a user on OPS-2 where he is not a member (`api/app/demo.py:207-218`).
- A global admin sees a warning banner on every page when the backup check is "warn". Run a backup before the demo or present as a project admin.
- Sessions end after 30 idle minutes. Five wrong passwords lock an account for 15 minutes.
- The write limit is 120 per minute per person. A timesheet grid that saves per cell must batch or stay under it.
- The list endpoint caps at 200 rows per page. Keep the seed under 200 tasks per project or page the Gantt.
- If the UI noun becomes "Task", a viewer sees a "Task of type Task".
- `docs/ops.md` "Demo data" and `README.md:5` go stale once the seed changes.
- `docs/architecture.md` section 4.1 describes an `Action` shape and a generated body-ID test that the code does not have.

### Hierarchy mapping

The reviewers proposed three mappings. The brief records all three and recommends one. The owner should confirm it before the first migration.

| Option | Backed by | Schema change | Main cost |
| --- | --- | --- | --- |
| A. New `phases` and `task_lists` tables; `issues.task_list_id`; sub-task as a task under a task | zoom-out, structural, comprehension, readiness | 2 tables, 2 to 5 columns | A new model, service, routes, policy resource and screen for each table (about sprint-sized each). |
| B. Everything in `issues`: the epic row is relabelled Phase, a new type `list` is the task list, a sub-task is a task under a task | inventive-catalyst | 0 tables, 1 column, 1 CHECK change | Container rows live in the work table. At least seven query sites need a type filter, and one missed site puts a task list on the board as a card. Changes a CHECK-backed list (M3). |
| C. Sprints relabelled as phases; new `task_lists`; sub-task on the existing `parent_id` | design | 1 table, 3 or 4 columns | Inherits sprint rules: one active sprint per project, a completed sprint is final, the board filters to the active sprint, and `delete_sprint` and `complete_sprint` must change. |

**Recommended: option A, with a new nullable `issues.parent_task_id` for sub-tasks.**

- It leaves every existing constraint, test and screen for epics and sprints untouched. That is the lowest risk to screens that work today, which matters more in a demo than the amount of new code.
- It honours "epics and sprints stay" as worded. The demo project seeds no epics and leaves `sprints_enabled` off, so a viewer sees one hierarchy.
- The phase table copies the sprint pattern without the one-active and completed-is-final rules, so Gantt bars can overlap and there is no "start phase" step to explain.

This is a judgement call, and the design lens, whose job was the mapping, disagreed. Option C is cheaper by roughly one medium-sized item because the sprint router, service, policy resource, page, filter and CSV column already exist, and Zoho itself lets "Phases" be renamed "sprints" (row 19). Choose C instead if the owner accepts one active phase at a time and is content for sprints to disappear as a separate idea.

The reviewers also split three to three on the sub-task parent. Reusing `parent_id` needs no DDL but changes `_parent()`, `issue_detail`, `EpicSelect`, the CSV and one test. A second column changes none of them. The brief recommends the second column for the same reason as option A.

**Columns for the recommended mapping:**

- `phases(id, project_id, name, owner_id NULL, start_date NULL, end_date NULL, position, timestamps)` with `UNIQUE(project_id, id)`.
- `task_lists(id, project_id, phase_id NULL, name, position, timestamps)` with `UNIQUE(project_id, id)` and a composite FK to `phases`.
- `issues.task_list_id NULL` with a composite FK to `task_lists`. A task's phase comes from its task list.
- `issues.parent_task_id NULL` with a composite FK to `issues`. One level deep, enforced in the service.
- `issues.start_date NULL` and `issues.estimate_hours NULL`.
- No stored percent complete and no stored roll-up. Percent is done leaf tasks over leaf tasks, computed on read.
- No new issue type, no new event kind, no table or URL rename. Code keeps "issue".

### Inventive contradictions and resolutions

| Contradiction | Pattern | Resolution in this codebase | Secondary trade-off |
| --- | --- | --- | --- |
| More features raise the count, and each adds a screen that can fail live. | Prior action; separation in time and on condition | Build row 11 (module toggles) early and use it as the off-switch. Each new tab registers through `tabs()` with a `show` flag (`web/src/components/project/context.tsx:38-50`). The demo project turns on only what passed its check. Freeze features at 18:00 on 4 Dec. | The toggle hides the UI only; the routes stay live. It is not a security control. |
| Zoho's five levels need new entities, and each new entity costs policy, tests and screens. | Copying; taking out | Copy the sprint pattern for phases and task lists, minus its state rules. Do not create entities for sub-task or bug: a sub-task is an issue with a parent, and Bugs is a filter tab. | Phases and task lists get no comments, files or history, because those tables require an issue. |
| Many new resources against one policy layer that no router may bypass. | Taking out; nested doll | Add as few resource kinds as possible. Hang collections off the two parents the registry knows: `/issues/{issue_key}/time-logs`, `/issues/{issue_key}/dependencies`, `/projects/{key}/outline`. Use the existing `_child(Model, param)` factory for true project children. | Child-ID checks then live in services, outside the generated matrix. They need one `owned()` helper and one cross-project test. |
| Many migrations in two days against a seed and tests that must stay in step. | Merging; cheap short-lived object | Treat the demo database as disposable. One reset script drops the data volumes, migrates and seeds. Turn the seed into one "build a project from a structure" function, and use it for the seed, the template gallery and the test fixture. | One bug in the builder breaks all three at once. That is wanted: it fails in a test and not on stage. |
| "Each feature works end to end" against two days for one agent. | Segmentation | Spend the first block on shared substrate: issue columns added in one pass, the two tables, the builder and the reset. After that each row is one screen, its seed rows and one test. | Nothing new shows on screen for the first several hours. |
| Custom fields, modules, statuses, rules and dashboards look like five large systems. | Universality | The only thin routes are: one JSONB column for custom field values with definitions per project; one `issue_links` table; one whitelisted group-by endpoint. Five lenses judged the full set too large for two days. | JSON fields are invisible to search, filters, sort and CSV. The brief cuts rows 48 to 52, 55 and 56 and keeps 25 and 53 as stretch. |
| Gantt, dashboards and roll-up want computed data on a 2 vCPU / 4 GB VM. | The other way round | This contradiction is false at demo scale. Compute on read and store nothing. Roll-up is one grouped query per project. The Gantt is a client view over one unpaged outline endpoint capped at 500 rows. | No cache. Keep roll-up off board cards, because the board ETag does not change when a child changes. |

The VM limit matters in two places only: images must not be rebuilt on the VM on demo day, and any new periodic job must finish in seconds inside the worker's 60-second tick.

### Ideal Final Result

Every Zoho row appears as a relabel, a new nullable column or a new view over the existing issue query. New machinery is limited to two small tables for phases and task lists, a dependency table, a time-log table, a handful of columns and the screens.

A two-day build can reach this for the hierarchy, roll-up, read-only Gantt, dependencies, time logs and the dashboards. The first thing to give up is direct manipulation: drag on the Gantt and drag-to-arrange dashboards. Next are features that act over time and cannot be shown live (30, 34). Then anything that needs a second policy path (12, 14, 15, 52).

### Counter-arguments to the plan

- **Breadth is the wrong measure for a walkthrough.** A 20 to 60 minute demo shows about 15 screens. Zoho's own demo needed 62 minutes for 64 rows on a finished product. Nobody counts rows; they remember the first broken screen.
- **A broken screen costs more than a missing feature.** A missing feature is one sentence. A broken screen makes the audience doubt every screen before it. Each thin feature has one safe click path, and one "can you click that?" lands on an edge.
- **Thin features are not independent.** Hierarchy, roll-up, Gantt, dependencies, time logs, templates and the seed all edit the same three hotspots: `issue_out`, `update_issue` and the create dialog. The cost lands on the board and the issue page, which are the centrepiece.
- **"Like Zoho" is recognised from five things:** a home dashboard, the Phase > Task list > Task > Sub-task tree with roll-up, the Gantt, the weekly timesheet, and a project list with percent complete.
- **If the demo succeeds, every shallow feature becomes a promise** on a product whose approved brief says simplicity over feature count.

What the plan changes in response, while still honouring the owner's wish for many features:

1. The walkthrough script is written first and is the scope. A row not on the script is not built.
2. Breadth is shown as a coverage sheet (row, screen, status) used as the demo script. Rows that Planwise already covers count without new code.
3. Row 11 is the off-switch, and the freeze is a clock time.
4. The work happens on a demo branch. What merges to `main` is decided after the demo.

### Coverage of the 64 rows

Status comes from the codebase-details reviewer, who read the models, routers, services and main screens. "Covered" is strict: a row with any gap against Zoho's description is "partly". Counts: covered 5, partly 20, missing 31, out of scope 8.

Plan values: **Show** means no build. **T1**, **T2**, **T3** are the build tiers below. **Cut** means not built. **Out** means excluded by the owner.

| # | Feature | Status | Evidence file | What exists / what is absent | Plan |
| --- | --- | --- | --- | --- | --- |
| 1 | Home dashboard | partly | `web/src/app/(app)/page.tsx:10` | `/` redirects to My Work. No summary screen. | T2 |
| 2 | Project list views | partly | `web/src/app/(app)/projects/page.tsx:62-86` | Card grid with key, role, open count. No grouping, % complete or phase count. | T1 (% and counts), T2 (groups) |
| 3 | Project templates | missing | `api/app/templates.py:28-78` | Issue-description templates only. | T2 thin: create from a template only |
| 4 | Template gallery | missing | `api/app/services/projects.py:50-91` | `create_project` makes three statuses and nothing else. | T2: three templates in code |
| 5 | New project form | partly | `api/app/routers/projects.py:21-24` | Key, name, description. No owner, dates or tags. | T2: owner, dates, group |
| 6 | Strict project | missing | `api/app/models/project.py:42-53` | No project dates. | T3 |
| 7 | Project groups | missing | `api/app/models/project.py:42-53` | No group field or table. | T2 |
| 8 | Tags | partly | `api/app/models/project.py:85-96` | Per-project labels on issues with a filter. No tags on projects. | Show, relabelled "Tags" |
| 9 | Budget tracking | missing | `api/app/models/project.py:42-53` | Nothing. | Cut |
| 10 | Roll-up | partly | `web/src/components/issue/issue-view.tsx:498-507` | Epic shows "N of M done"; sprint list has counts. No hours, dates or %. | T1 (% and dates); hours with row 38 |
| 11 | Module toggles per project | partly | `web/src/components/project/context.tsx:40-49` | Sprints and story points toggle and hide the tab. No general switch. | T1 |
| 12 | Project access | partly | `api/app/authz/policy.py:97-111` | Private only; non-members get 404. | Show (private). Public is cut. |
| 13 | Invite by email | covered | `api/app/routers/admin.py:92-124` | Invite with project, role and admin flag. No custom invite text. | Show |
| 14 | Roles and custom profiles | partly | `api/app/authz/registry.py:27-31` | Four fixed roles. No custom profiles. | Show (fixed roles). Profiles are cut. |
| 15 | Client users | partly | `api/app/models/base.py:18` | Viewer role is the nearest thing. | Cut. Viewer stands in. |
| 16 | Teams | missing | `api/app/models/__init__.py:18-40` | No team table. | T3 |
| 17 | Resources | missing | `api/app/models/__init__.py:18-40` | Nothing. | Cut |
| 18 | Hierarchy | partly | `api/app/models/issue.py:70-74` | Project > epic > issue, one level, plus sprints. | T1 |
| 19 | Renamable modules | missing | `web/src/components/project/context.tsx:40-49` | Labels are hard-coded. | Cut. Fixed relabels do the visible part. |
| 20 | Phases | missing | `api/app/models/project.py:99-123` | Nearest is Sprint. No owner or internal flag. | T1, without the internal flag |
| 21 | Task lists | missing | `api/app/models/issue.py:96-121` | Nothing. | T1 |
| 22 | Task form | partly | `api/app/routers/issues.py:28-40` | Title, Markdown, uploads, one assignee, due date, priority, labels. No start date, multiple assignees or custom fields. | T1: start date, estimate. Single assignee stays. |
| 23 | AI description | out of scope | n/a | AI. | Out |
| 24 | File attachments | covered | `api/app/routers/collab.py:87-97` | Desktop upload, drag and drop, 25 MB. Drive pickers are out. | Show |
| 25 | Custom fields and layouts | missing | `api/app/models/issue.py:96-121` | No field column on any form. | T3 thin |
| 26 | Work hours per day | missing | `api/app/models/issue.py:107` | Single assignee, no hours. | Cut |
| 27 | Over-allocation warning | missing | `web/src/components/calendar.tsx:61-65` | Calendar groups by due date only. | T3 |
| 28 | Followers and notifications | partly | `api/app/services/comments.py:134-151` | Bell and email to fixed recipients. No follower list. | Show. Follower list is T3. |
| 29 | Reminders | partly | `api/app/jobs/email.py:219-259` | One fixed due-soon job. No per-task setting. | Show |
| 30 | Recurring tasks | missing | `api/app/jobs/tasks.py:98-105` | No periodic task creates items. | T3, last |
| 31 | Dependencies | missing | `api/app/models/issue.py:62-121` | No link table. | T2 |
| 32 | Import | missing | `api/app/routers/__init__.py:13-23` | No import route. | Cut |
| 33 | Export | partly | `api/app/services/reports.py:35-39` | Streamed CSV, fixed columns. No XLS or column choice. | Show (CSV opens in Excel) |
| 34 | Scheduled export | missing | `api/app/jobs/tasks.py:98-105` | Nothing. | Cut |
| 35 | List view | partly | `web/src/components/issue/issue-list.tsx:16-24` | Seven sorts, filters, paging. No grouping. | T1: group by phase and task list |
| 36 | Gantt chart | missing | `web/package.json:12-24` | No library, no start date. | T1, read-only |
| 37 | Kanban board | partly | `api/app/services/board.py:194-238` | Drag changes status and order. No drag to change assignee. | Show |
| 38 | Time logs | missing | `api/app/models/__init__.py:18-40` | Nothing. | T2 |
| 39 | Weekly timesheet | missing | `api/app/models/__init__.py:18-40` | Nothing. | T2 |
| 40 | Timesheet approval | missing | `api/app/models/__init__.py:18-40` | Nothing. | T3 |
| 41 | Pages (wiki) | missing | `api/app/models/__init__.py:18-40` | Nothing. | T3 |
| 42 | Forums | missing | `api/app/models/__init__.py:18-40` | Nothing. | Cut |
| 43 | Comments | covered | `api/app/routers/collab.py:63-84` | Comments with mentions, edit, delete, files. | Show |
| 44 | Activity stream | covered | `api/app/routers/issues.py:192-194` | Per-item history with a History tab. No project feed. | Show |
| 45 | Documents | partly | `api/app/models/issue.py:189` | Files carry `project_id` but must belong to an item. No screen. | T1: read-only list of the project's files |
| 46 | Bug tracking | partly | `api/app/templates.py:38-47` | `bug` type, template and filter. No tab. | T1: a filter tab |
| 47 | Project dashboard | covered | `api/app/services/reports.py:49-91` | Tiles, by status, by person, overdue. No % complete. | Show; T1 adds phase progress |
| 48 | Custom modules | missing | `api/app/models/__init__.py:18-40` | Nothing. | Cut |
| 49 | Custom status lifecycle | partly | `api/app/routers/issues.py:198-233` | Per-project statuses for items with a settings screen. | Show |
| 50 | Linked records | missing | `api/app/models/__init__.py:18-40` | Nothing. | Cut |
| 51 | Module gallery | missing | `api/app/models/__init__.py:18-40` | Nothing. | Cut |
| 52 | Module permissions | missing | `api/app/models/__init__.py:18-40` | Nothing. | Cut |
| 53 | Workflow rules | missing | `api/app/services/issues.py:510-519` | Notifications are hard-coded. | T3 thin: one trigger, one action |
| 54 | Email templates and alerts | missing | `api/app/services/notifications.py:25-43` | Sentences are hard-coded. | Cut |
| 55 | Custom dashboards | missing | `web/src/app/(app)/p/[key]/dashboard/page.tsx:41-98` | One fixed layout. | Cut |
| 56 | Custom reports | missing | `api/app/services/search.py:149-163` | Private saved filters plus CSV. | Cut |
| 57 | Natural-language search | out of scope | n/a | AI. | Out |
| 58 | Report insights | out of scope | n/a | AI. | Out |
| 59 | Translation | out of scope | n/a | AI. | Out |
| 60 | Description summary | out of scope | n/a | AI. | Out |
| 61 | Sub-task suggestions | out of scope | n/a | AI. | Out |
| 62 | Ask Zia | out of scope | n/a | AI. | Out |
| 63 | Per-user licensing | out of scope | n/a | Excluded by the owner. | Out |
| 64 | Portal settings | partly | `web/src/app/(app)/admin/layout.tsx:12-17` | Admin tabs for people, adoption, status, audit. No settings screen. | Show |

### Proposed build order with cut lines

Rule: dependency order first, visibility as the tie-break, visibility decides the cut. Sizes: S under 1 hour, M 1 to 3 hours, L 3 to 6 hours. One item is one commit with its migration, model, service, routes, policy entries, test, screen and seed rows together.

The reviewers' time budgets differ. One assumed about 14 build hours and placed the line after Tier 1. One assumed about 22 and reached the timesheet. One noted that build phases 0 to 6 appear to have taken about two days, which could not be checked. Tier 1 is sized to fit under the most cautious estimate.

**Step 0. Baseline and decisions (S to M). No feature rows.**
1. Run pytest and the web build once to learn the state.
2. Commit Phase 7 as one checkpoint, even if something is red. Commit `docs/zoho-feature-list.md` separately.
3. Tag it `pre-demo`. Branch `demo-zoho`.
4. Write the walkthrough script, the navigation map and the decisions in this brief into one demo plan document.
5. Write a reset script that removes only the database and attachments volumes, migrates and seeds. Choose the demo stack.

**Tier 1. Committed. Must be done, seeded and green before anything in Tier 2 starts.**

| # | Item | Rows | Size |
| --- | --- | --- | --- |
| 1 | Hierarchy schema and API: `phases`, `task_lists`, all new issue columns in one pass, policy resources, outline endpoint, roll-up on read, a request-free `insert_issue`, the project builder and the flagship seeded project | 18, 20, 21, 22, 10 | L |
| 2 | Module toggles as per-project tab switches, used as the off-switch for every later tab | 11 | S |
| 3 | Tasks tree view grouped by phase and task list, phases screen, sub-task panel on the task page, new form fields, relabels to Task, Phase and Tag | 18, 20, 21, 22, 35, 8 | L |
| 4 | Read-only Gantt in CSS grid and SVG: bars from start to due, grouped by phase, three zooms, colour by status, a today line | 36 | L |
| 5 | Small pack: Bugs tab, Documents tab, phase progress on the project dashboard, % complete and counts on the project list | 46, 45, 47, 2 | S each |

**Cut line 1.** If only Tier 1 lands, about 21 of the 56 non-AI rows can be shown: the ten above, plus rows 13, 24, 43, 44, 33, 37, 49, 29, 12, 14, 28 and 64 as they are.

**Tier 2. Build in this order until the freeze.**

| # | Item | Rows | Size |
| --- | --- | --- | --- |
| 6 | Dependencies: finish-to-start only, set on the task page, drawn as arrows on the Gantt, cycles refused, no auto-reschedule | 31 | S to M |
| 7 | Time logs on the task page: date, hours, note, billable flag; hours roll up | 38, 10 | M |
| 8 | Home dashboard, project groups, and owner and dates on the new project form | 1, 7, 5, 2 | M to L |
| 9 | Weekly timesheet: tasks by seven days, own time only | 39 | L |
| 10 | Template gallery: three templates in code, created through the project builder | 4, 3 | M |

**Tier 3. Stretch. Only if Tier 2 is done before the freeze.**

| # | Item | Rows | Size |
| --- | --- | --- | --- |
| 11 | Timesheet approval with a "My approvals" page; needs a second signed-in user | 40 | M |
| 12 | Teams: a table, and "add team" copies its members into the project once | 16 | M |
| 13 | Pages: Markdown pages per project with the existing editor; print from the browser | 41 | M |
| 14 | Over-allocation flag on the calendar, computed on the client | 27 | S to M |
| 15 | Strict project: reject dates outside the project dates, with a clear message | 6 | S |
| 16 | Follow button on a task | 28 | M |
| 17 | Custom fields: text and single-select, tasks only, shown on the task page only | 25 | M to L |
| 18 | One workflow rule: on status change, notify a person; needs one shared status-change function first | 53 | M |
| 19 | Recurring tasks: completing a task creates the next one, no scheduler | 30 | M |

**Hard stop: 18:00 on 4 Dec.** Anything that fails its done check is hidden by its toggle or reverted with a database reset. After the stop: seed polish on a wiped database, bug fixing, two full click-throughs, a commit and a tag. On 5 Dec: one reset and reseed in the morning, one rehearsal on the real machine, no code.

**Cut (17 rows).**

| Rows | Feature | Reason |
| --- | --- | --- |
| 9 | Budget | Needs rates, currency and billing. |
| 12 (public half) | Public projects | Changes `visible_project_ids` and breaks the tested non-member 404 rule. |
| 14 (profiles half), 52 | Custom profiles, module permissions | Need a second policy path. |
| 15 | Client users | A fourth role through the whole permission matrix. Viewer stands in. |
| 17 | Resources | A second assignable entity with no place in a short walkthrough. |
| 19 | Renamable modules | Fixed relabels do the visible part. |
| 26 | Work hours per day | Needs multiple assignees and a per-day grid. |
| 32 | Import | MPP needs a parser that is not available; XLSX needs a new dependency; the body cap is 1 MB. The seed and templates cover the demo. |
| 34 | Scheduled export | Cannot be shown live; needs SMTP and attachments in mail. |
| 42 | Forums | A second discussion system beside comments. |
| 48, 50, 51 | Custom modules, linked records, module gallery | A generic record engine, not a feature. |
| 54 | Email templates | Invisible without a mail client on screen. |
| 55, 56 | Custom dashboards and reports | A query builder and chart builder; "embed external charts" breaks the CSP. |

Also cut inside kept rows: multiple assignees (22), drag on the Gantt (36), XLS export (33), drag to change assignee (37), business hours and holidays (5, 64), PDF export (41), the internal flag on phases (20).

### Definition of done for one feature

1. It is reachable from the navigation in two clicks or fewer, and the link was added last.
2. After a wipe and reseed, the flagship project shows believable data on it.
3. One create or edit path works through the UI and survives a reload.
4. Every visible button does something. Controls for unbuilt parts are removed, not disabled.
5. A Viewer sees it read-only and a non-member gets 404. Every route has a registry action and the matrix passes.
6. One API test covers the create or edit path, and the suite is green at the commit.

### Rules for the build

**Migrations**
- Never edit `0001` or `0002`. Append `0003` onwards in one linear chain, one revision per feature.
- New columns on existing tables are nullable or have the same server default in the model and the migration.
- Do not change any CHECK-backed list. Add no issue type and no event kind. Record new changes as `field_changed` with a new field name.
- Every new project-scoped table has `project_id NOT NULL` and `UNIQUE(project_id, id)`. References from issues are composite foreign keys.
- Run the single-head and `alembic check` test before each commit. Rebuild the demo database from zero after the last migration.

**Policy and scoping**
- Prefer routes under `/issues/{issue_key}/...` and `/projects/{key}/...`, so the existing lookups authorise them.
- No route on a `user` action returns project data unless the query starts from `visible_project_ids`.
- No `db.get(Model, id)` on a request ID without comparing `project_id`.
- Extend the `World` fixture and the cross-project ID list for each new resource and field.
- Add one canary test: seed a project with a marker title, call every `user` GET as an outsider, and assert the marker is absent.
- Add each new table that `users` and `projects` do not reach to the test clean-up list.

**Seed**
- The seed and the template gallery use one project builder that goes through the service functions.
- Each feature adds its seed rows in the same commit.
- The flagship project has 3 phases, 2 task lists each, 40 to 60 tasks, sub-tasks, dependencies, descriptions, and time logs and history spread over the past four weeks.
- Extend `test_seed_demo_and_e2e_are_repeatable` to count the new tables.

**Tests and CI**
- Hard gates at every commit, run locally: the route walk, the permission matrix, the single-head test.
- One API test per feature. One Playwright spec that follows the walkthrough, written at the end.
- The stack job and the dependency audits are not gates for the demo.

**Demo day**
- Build images once with a fixed version tag. Do not rebuild on the VM on demo day.
- Reset and reseed on the morning of 5 Dec with the stack stopped.
- Show the bell, not email, unless a real SMTP server is supplied and tested the day before.
- Sign in just before the demo. Sign the second user in at the approval step.

### Draft walkthrough the build order serves

| Step | Screen | Rows |
| --- | --- | --- |
| 1 | Home dashboard | 1 |
| 2 | Project list with % complete and groups | 2, 7 |
| 3 | New project from the template gallery | 5, 4 |
| 4 | Tasks tab: phase, task list, task, sub-task with roll-up | 18, 20, 21, 10 |
| 5 | Task page: form, files, comments, history, tags | 22, 24, 43, 44, 8 |
| 6 | Gantt with dependencies | 36, 31 |
| 7 | Board, list, calendar, CSV export | 37, 35, 33 |
| 8 | Log time, weekly timesheet | 38, 39 |
| 9 | Project dashboard, Bugs, Documents | 47, 46, 45 |
| 10 | Admin: people, invite, roles | 13, 14, 64 |
| 11 | Back to Home; the numbers have changed | 1 |

## Goals vs. Non-Goals

* **In-Scope Goals:**
  * A demo on 5 Dec 2026 that follows a written walkthrough script without a broken screen.
  * The Zoho hierarchy Project > Phase > Task list > Task > Sub-task in one seeded project, with roll-up computed on read.
  * Tier 1 in full: hierarchy, task form fields, module toggles, grouped tasks view, read-only Gantt, Bugs tab, Documents tab, phase progress, project list percent.
  * Tier 2 and Tier 3 in the stated order, as far as the freeze at 18:00 on 4 Dec allows.
  * A committed and tagged Phase 7 baseline, a demo branch, and a one-command reset and reseed.
  * A coverage sheet of all 64 rows with honest status, used as the demo script.
  * Epics and sprints keep their schema, API, code and tests unchanged.
  * The stack limits still hold: one Compose stack, one 2 vCPU / 4 GB VM, no third-party service. The central policy registry and the non-member 404 rule still hold.

* **Out-of-Scope Non-Goals:**
  * AI rows 23 and 57 to 62.
  * Per-user licensing (row 63 and the licence half of row 15).
  * Third-party drive pickers (the Google Drive and WorkDrive half of row 24).
  * The 17 cut rows listed above, including custom modules, custom dashboards and reports, budgets, client users, public projects, import and scheduled export.
  * Multiple assignees, drag on the Gantt, XLS export, a Gantt or chart library, an XLSX library.
  * Any change to roles, `visible_project_ids`, `effective_role` or the CHECK-backed lists.
  * Rewriting `docs/requirements.md` or `docs/architecture.md` before the demo.
  * Finishing the rest of Phase 7 (restore drill, vault mirror) before the demo.
  * Merging the demo branch to `main`. That is decided after the demo.

## Alternatives Weighed

**Rejected by the author**

- **Building the AI rows (57 to 62 and row 23).** Rejected by author: not needed for the demo; they would also need a hosted model, which the no-SaaS rule forbids, or more hardware than the 2 vCPU / 4 GB VM.
- **Building only the source list's own "V1 must have" cut of about 20 features.** Rejected by author: the demo should show as many features as possible and sit as close to Zoho Projects as possible.
- **Finishing Phase 7 before adding features.** Rejected by author: the demo date is fixed at 5 Dec 2026 and there is no live data to protect.

**Not recommended by the review**

- **Phases and task lists as rows in `issues` (epic relabelled as Phase, a new `list` type).** Proposed by the inventive-catalyst lens. Not recommended: container rows would need a type filter at seven or more query sites, and `board._visible` has none today. It also changes a CHECK-backed list that `alembic check` does not compare.
- **Sprints relabelled as phases.** Proposed by the design lens; opposed by the zoom-out and inventive-catalyst lenses. Not recommended as the default: the one-active-sprint index, the completed-is-final rule and the board's active-sprint filter carry over, and `delete_sprint` and `complete_sprint` would need changes in code that works today. It remains the cheaper option if the owner accepts those rules.
- **Sub-tasks on the existing `parent_id`.** Backed by three lenses, opposed by three. Not recommended: it needs changes in `_parent()`, `issue_detail`, `EpicSelect`, the CSV and one test. A second nullable column changes none of them.
- **A separate `tasks` table as in the source's data model sketch.** Not recommended: it contradicts "on top of the existing issues table" and would duplicate comments, history, attachments, search and the board.
- **Stored roll-up columns.** Not recommended: they need updates on every task, sub-task and time-log write and on delete and restore. A grouped query on read is enough at this scale.
- **A third-party Gantt or chart library.** Not recommended: it must pass the Linux-lockfile rule, `npm audit`, the CSP and React 19, and licence terms could not be checked. The calendar already does date-grid maths by hand.
- **XLSX import and export.** Not recommended: no library is present on either side, and the existing CSV opens in Excel.
- **Editing migration `0002` in place, or one `0003` file edited in place.** Not recommended: a database already stamped with that revision runs nothing, and the app then fails on missing columns.
- **Custom modules as "a project of kind module", with one generic record mechanism for rows 25 and 48 to 52.** Proposed by the inventive-catalyst lens. Not recommended for two days: it needs cross-project links, which break the composite foreign key rule, and a `projects.kind` filter at several sites.
- **One rule-engine hook for workflow rules, followers, reminders and the activity stream.** Not recommended: only rules need a hook. The activity stream and the reminder already exist, and followers are one edit in `notify()`.
- **Presenting on the release-image path with `PLANWISE_ENV=production`.** Not recommended: `seed-demo` refuses production mode and the release bundle ships neither the dev overlay nor the source.
- **Suspending all CI gates on the demo branch.** Not recommended: the route walk and the permission matrix are the only guard against a new router leaking another project's data.

## Key Decisions & Staging for Next Steps

**Decisions to carry into `/egm-draft`**

1. **Baseline first.** Commit and tag Phase 7 as `pre-demo`, then branch `demo-zoho`. This is a checkpoint, not "finishing Phase 7".
2. **Hierarchy.** New `phases` and `task_lists` tables, `issues.task_list_id`, a new `issues.parent_task_id` one level deep, `issues.start_date` and `issues.estimate_hours`. Epics and sprints are untouched. The demo project seeds no epics and leaves sprints off. This is the recommended default; the owner confirms it or picks option C before the first migration.
3. **Roll-up.** Computed on read. Percent is done leaf tasks over leaf tasks. The same counting rule is used in the project dashboard, the project list and the phase view. Roll-up stays off board cards. The board hides sub-tasks.
4. **Scope.** The three tiers and the cut list above. Dependency order first, visibility as the tie-break.
5. **Freeze.** 18:00 on 4 Dec. 5 Dec is reset, reseed and rehearsal only.
6. **Definition of done.** The six checks above. One feature is one commit.
7. **Off-switch.** Row 11 is built early. A feature that fails its check is hidden by its toggle. A revert needs a database reset.
8. **Migrations.** Append `0003` onwards, one per feature, no CHECK changes, nullable or defaulted columns.
9. **Policy.** No new role, no change to visibility, routes hung off existing parents where possible, a canary test for `user` routes.
10. **Seed.** One project builder shared by the seed and the template gallery. One reset script that keeps the Caddy volume. Demo runs on local Compose with the dev overlay and a fixed image tag.
11. **Libraries.** None added. Gantt is hand-built and read-only. Export stays CSV.
12. **Words.** UI says Task, Sub-task, Phase, Task list and Tag. Code, tables and URLs keep "issue" and "label". The History tab keeps its name. "Phase" with no number means the work item; the old plan is written "build phase N"; new work is called a "slice". E2E text selectors are updated where a relabel breaks them.
13. **Which document wins.** For the demo branch, the demo plan overrides `docs/requirements.md` and `docs/architecture.md` where they differ, except the stack limits, the policy registry and the non-member 404 rule. The existing documents are not edited before the demo.

**Sections the drafted design document needs**

Purpose, date, budget and freeze time; decisions with IDs; glossary; hierarchy mapping table; coverage table; slices in build order, each with the same sub-headings (rows, migration, models, actions, routes, screens, seed, acceptance checks, tests, out of scope, depends on); migration list in order; policy table; navigation map; seed plan and reset command; test bar; cut list; demo script; freeze and fallback; clauses of the existing documents superseded for the demo. The coverage table, cut line, migration order, policy table, navigation map and demo script must be tables, not prose.

**Open questions for the owner**

| # | Question | Default if unanswered |
| --- | --- | --- |
| 1 | Confirm the hierarchy mapping: option A, or sprints as phases (option C)? | Option A |
| 2 | What time is the demo on 5 Dec, and who presents? | Morning; freeze stays at 18:00 on 4 Dec |
| 3 | Where does the demo run: a laptop or the VM? | Local Compose with the dev overlay |
| 4 | Is the walkthrough scripted, or will the audience drive? | Scripted; the draft walkthrough above |
| 5 | Is a mail server available on the day? | No; the bell only |
| 6 | Does the 80 % coverage gate hold on the demo branch? | It holds at the frozen commit only |
| 7 | Do client users or public projects have to appear on screen? | No; the Viewer role stands in |
| 8 | Do the Zoho "(New)" rows (custom modules, rules, dashboards) matter to this audience? | One thin workflow rule in Tier 3; the rest are cut |
| 9 | Is the demo build throwaway, or the product's future? | A branch; what merges is decided after the demo |
