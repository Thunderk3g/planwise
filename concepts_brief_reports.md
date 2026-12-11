# Planwise reports

* **Author:** Diwakar Adhikari
* **Date:** 2026-12-03

## Overview

**Concept under review.** Planwise gets a Reports area, ready for a demo on 5 December 2026, with three reports over a chosen date range: (1) a project status report (completion, phase progress, overdue work, bugs, planned against logged hours), (2) a portfolio report across every project the signed-in person can see, and (3) a time report by person (logged, billable and approved hours). Each report opens as a page laid out for printing, so the browser saves it as a PDF, and each table downloads as CSV. No PDF library is added. A scheduled emailed copy is left out.

**Verdict.** The concept fits the existing stack: it needs no migration, no new service and no new library, and request load is not a concern at 20 to 40 people. It is not ready to build as written. Two decisions block a start: what the date range means for figures that only exist as of today, and who may see other people's hours and download CSV files. As worded, the scope is also larger than two days allow once the two coverage gates and the permission tests are counted, and much of reports 1 and 2 already exists on the project dashboard, the Time tab and the projects list.

**How this brief was made.** Seven reviewers examined the concept against the code in separate contexts, in BRAINSTORM mode. All seven reported on the first attempt; none was retried and none is missing.

| Lens | Status |
| --- | --- |
| `egm-design` | completed |
| `egm-codebase-details` | completed |
| `egm-zoom-out` | completed |
| `egm-comprehension` | completed |
| `egm-implementation-readiness` | completed |
| `egm-structural` | completed |
| `egm-inventive-catalyst` | completed |

**Findings after deduplication:** 2 Blockers, 12 Major, 9 Nits.

**Limits of the review.** The reviewers were read-only. Nothing was run: no tests, no coverage measurement, no print preview, no git commands. "Verified" below means read in source. Three things are inferred and marked as such: browser print behaviour, the query cost of a per-project loop, and the content of the uncommitted changes in the work tree. The four product documents were searched by keyword and read in part, not end to end.

All file paths below are relative to `C:/Users/Diwakar.Adhikari01/Desktop/JIRA-opensource/`.

## Analysis

### Blockers (decide before any code)

#### B1. "Over a chosen date range" has no meaning for most of the figures

*Raised by all seven lenses.*

* Completion, phase progress and planned hours are computed on read and stored nowhere (`api/app/services/planning.py:4-6`, `40-60`). There is no history to slice.
* `project_stats` takes no dates. Overdue is "due before today and not done now"; the only windows are a fixed 7 days (`api/app/services/reports.py:53-121`, `81-87`).
* Only three things carry a date a range can filter: time logs (`log_date`), items created (`created_at`) and items finished (`resolved_at`).
* `resolved_at` is not a reliable history. It is cleared on reopen (`api/app/services/issues.py:684-688`) and bulk-rewritten to "now" when a status changes category (`api/app/services/workflow.py:123-133`). "Finished in the period" can undercount.
* Past state cannot be rebuilt for the demo. Status events store the status id and name, not the done category (`api/app/services/issues.py:674-682`), and the demo seed writes every status event at seed time while back-dating `created_at` and `resolved_at` (`api/app/demo_plan.py:255-268`, `305-311`).
* "Planned against logged hours" is the worst case. `estimate_hours` is one undated number per task (`api/app/models/issue.py:134`). A November page would set the whole-project plan against one month of logged hours.

**Consequence.** A page headed "1 to 30 November" that shows today's completion percentage is wrong on screen, and the first demo question about a past date gets a wrong answer.

**Recommendation.** Split every figure into one of two kinds and label both on the page, the printout and the CSV:

* **Position as of the time the report was generated:** completion, phase progress, overdue work, open bugs, planned hours, logged hours to date.
* **Activity within the chosen period:** hours logged, billable and approved; tasks created and finished; bugs opened and fixed.

The time report is the only one that is fully ranged. Rebuilding past state from `issue_events` goes on the non-goals list.

#### B2. No audience is named for any report or any CSV

*Raised by all seven lenses.*

**Other people's hours.** The existing rules point in different directions, and a cross-project time report fits none of them:

* Any project viewer already sees every person's total and billable hours for that one project (`stats.read` is viewer level, `api/app/authz/registry.py:135`; `api/app/services/timelogs.py:276-297`), and individual logs with approval state (`registry.py:183`).
* Across projects, a person sees only their own timesheet (`timelogs.py:181-192`).
* Approval data across projects is limited to projects the person administers (`timelogs.py:240-258`).
* A cross-project route is a `user` action, which skips the project check (`api/app/authz/policy.py:208-209`). The filter has to live in the service, starting from `visible_project_ids(actor)` (`policy.py:103-107`).
* If the report filters to projects the reader can see, a colleague's row is a partial total that looks like a full one. Totals also differ per reader.

**CSV.** "Each table downloads as CSV" names no role, and conflicts with the documented matrix:

* Project CSV export is project-admin only (`registry.py:136`), full export is global-admin only (`registry.py:107`), and both are stated in `docs/architecture.md:174-175`.
* Every export writes an audit row (`api/app/routers/reports.py:83-92`; `docs/architecture.md:684`).
* The portfolio includes projects where the reader is only a viewer.

**Recommendation.** The owner picks one rule for the time report:

* (a) everyone sees every person's hours, limited to projects they can see, captioned "Hours in projects you can see";
* (b) other people's rows appear only for projects the reader administers, and everyone else sees their own row, which matches the Approvals precedent;
* (c) global admins only.

The owner also sets the minimum role for each report CSV and whether downloads are audited like `export.csv`. A later design needs a permissions table: one row per report and per CSV, with the minimum role, the audit rule and the new registry action name.

### Major

#### M1. The scope does not fit two days, "demo-ready" is undefined and there is no cut order

*Raised by all seven lenses.*

* As written the work is three report endpoints, six to ten CSV downloads, new registry actions, three pages plus an index, a navigation entry, the first print rules in the product, tests and document updates.
* CI has two gates, not one: 80 % on the whole app, then 80 % on `app/services/*` plus `app/authz/*` (`.github/workflows/ci.yml:44-46`), with branch coverage on (`api/pyproject.toml:55-57`). Report code is branch-heavy (empty project, no phases, no logs).
* Every route needs a registered action or the route walk fails (`api/tests/test_authz.py:45-62`).
* The current coverage margin is unknown. No reviewer could measure it.
* The web app has no unit tests; CI runs lint, typecheck and build only (`ci.yml:53-73`). The end-to-end job runs only on pull requests (`ci.yml:93-97`). Print quality is proven by rehearsal alone.
* The concept does not say which browser, which signed-in persona, which project, which date range or which click path counts as ready.

**Recommendation.** Measure coverage headroom in the first hour. Write a demo script (persona, project, range, clicks) and name the one browser print is checked in. Agree a cut order in advance so each evening ends in something that can be shown. Four lenses suggest: project status report first, then time by person, then portfolio. Zoom-out adds a cut order inside that: CSV for reports 1 and 2 goes first, then the date range on report 1, then extra portfolio columns.

#### M2. The base the work lands on is not settled

*Raised by implementation-readiness, design, zoom-out, codebase-details, comprehension and inventive-catalyst. The content of the diff is inferred from the git status snapshot; no reviewer could inspect it.*

* The work tree has about 70 modified files, including `api/alembic/versions/0001_baseline.py`, `0002_core_schema.py` and `0003_demo_features.py`, and renames of `taskhub-backup` and `10-taskhub.sh`. No "taskhub" string remains in the tree, so this looks like a product rename.
* Edited migrations sit awkwardly beside "migrations only ever add". Alembic never re-runs an applied revision, so a database created before the edits will not match. Postgres init scripts run only on an empty data directory.
* `scripts/demo-reset.sh` wipes `pgdata` and `attachments` and derives volume names from the compose project name. If that name changed, the old stack's volumes are orphaned and its ports may still be held (inferred).
* `docs/architecture.md:62` says the time, phase and home features live on a `demo-zoho` branch, and line 50 lists time tracking as a non-goal. The snapshot shows the work on `main`.

**Recommendation.** Commit or park the rename and get CI green before starting. Run `scripts/demo-reset.sh --yes` on the demo machine on day one, not on the morning of the demo. The owner confirms the target branch.

#### M3. Reports 1 and 2 largely duplicate pages that already exist

*Raised by zoom-out, structural, comprehension, inventive-catalyst and implementation-readiness.*

* `GET /projects/{key}/stats` already returns completion, per-phase progress with planned and logged hours, the overdue list and hours by person (`api/app/services/reports.py:92-121`).
* The dashboard and Time tab already render those figures (`web/src/app/(app)/p/[key]/dashboard/page.tsx:62-174`; `web/src/app/(app)/p/[key]/time/page.tsx:22-97`).
* The demo recorder already presents the dashboard under "Reports and content" with the caption "Completion, phase progress, hours by person and overdue work" (`demo-video/feature-tour.cjs:433-437`, `453`). That is nearly the concept's wording for report 1.
* `list_projects` already returns owner, group, dates, task count, done count, percent complete, phase count and open items per visible project (`api/app/services/projects.py:102-134`, `229-257`), shown as cards in `web/src/app/(app)/projects/page.tsx:85-123`.
* The gaps against the concept are a bug count, an overdue count, the date range, the approval split and hours per project.

**Risk.** A second screen for the same figure gives two places that can drift apart, and a new user cannot tell Dashboard from "project status report".

**Recommendation.** The design states, for the dashboard, the Time tab, the projects list, Adoption and the two existing export buttons, whether Reports replaces it, links to it or shares its data function. It also says in one sentence how a report differs from the dashboard (period, print, CSV). Keep the shape of `GET /projects/{key}/stats` unchanged, because two pages consume it.

#### M4. Completion is computed two ways, and the two can disagree

*Raised by design, zoom-out, structural, comprehension, codebase-details and inventive-catalyst.*

* The dashboard uses `rollup()` over `outline()`, which stops at 500 issues (`api/app/services/planning.py:36`, `233-240`). `project_stats` drops the `truncated` flag (`reports.py:91-99`), so a larger project already shows a wrong percentage without warning.
* The project header and projects list use an uncapped SQL count, `project_progress` (`api/app/services/projects.py:76-99`).
* Both appear on one screen today (`web/src/components/project/context.tsx:94-98`; `dashboard/page.tsx:67`). A status report on the first and a portfolio on the second can show different percentages for the same project. No reviewer checked whether any demo project exceeds 500 issues.
* Neither filters on type. Bugs and epics count as tasks, and an epic counts as one leaf because only `parent_task_id` children make a parent (`issues.py:125-135`).
* Phase rows will not add up to the project total. Tasks in a list without a phase, or in no list, are in the project roll-up and in no phase (`planning.py:259-260`).
* "Planned hours" means the sum of task estimates, with a parent counted only when no sub-task has one (`planning.py:45-49`). Tasks with no estimate add zero, so "logged over planned" overstates overrun. The source feature list uses "planned hours" for per-assignee, per-day planning, which does not exist here (`docs/zoho-feature-list.md:32`).

**Recommendation.** One source of truth per figure, called by all three reports, with the definition printed under it ("N of M tasks done"). Add an "Outside any phase" row. Label the hours "Estimated", or define "planned" as that, and show how many tasks have no estimate. Decide whether bugs and epics count towards completion.

**The lenses disagree on which source.** Zoom-out, design and codebase-details recommend `project_progress` (SQL, uncapped) for the headline figure. Implementation-readiness and inventive-catalyst recommend keeping `rollup()` as the single rule and feeding it from a slim loader that selects only the fields it reads, across all visible projects in two or three queries, so the planned-hours rule is not rewritten in SQL. Either works; the design picks one and adds a test that the portfolio row equals the project report for the same project.

#### M5. The portfolio report has no stated content and must not loop per project

*Raised by structural, design, zoom-out, comprehension, codebase-details and inventive-catalyst. Query cost is an estimate, not a measurement.*

* Report 1 lists five figures and report 3 lists three. Report 2 lists none.
* Calling `project_stats` once per project runs `outline()` each time, which loads up to 500 issues with labels, users, sub-task counts and time sums in about a dozen queries (`planning.py:223-276`). Thirty projects is several hundred queries on one connection. The api has 14 pooled connections in total and a 15-second statement timeout (`docs/architecture.md:112`; `deploy/postgres/roles.sql:18`), on a 768 MB container with two workers.
* "Portfolio" is not a term in the product; the grouping term is "project group" (`projects.py:431-442`). A reader may take the report to mean one group.
* A totals row for a member who sees 3 of 12 projects is not a company total.
* Unstated: whether archived projects appear (`list_projects` hides them by default, `projects.py:229`, `250-251`), whether the internal FEED project appears (`reports.py:36`, `259`), and whether a project with Time, Bugs or Dashboard switched off appears (`projects.py:35-50`).

**Recommendation.** List the columns. Start from `list_projects` and add a fixed number of `GROUP BY project_id` queries for overdue count, bug counts and hours. Caption totals "Projects you can see (N)". Consider the name "All projects report".

#### M6. "Logged", "billable" and "approved" are not defined

*Raised by design, zoom-out, structural, comprehension, implementation-readiness, codebase-details and inventive-catalyst.*

* Approval has three states (`api/app/models/planning.py:31`). No existing sum filters on approval, so rejected and pending hours count as logged everywhere (`timelogs.py:279-283`; `issues.py:136-142`).
* Billable is a flag independent of approval (`models/planning.py:114-116`). A reader cannot tell whether "billable" means all billable hours or approved billable hours, which is the figure someone would invoice.
* There are already two meanings of "logged hours" on the same dashboard. `hours_by_person` sums every log in the project, including logs on deleted tasks; the roll-up sums only live tasks within the 500 cap. Two tables on one page will not add up.
* No sum by approval state exists anywhere. `approvals()` lists at most 200 logs of one state for project admins (`timelogs.py:249-264`).
* Hours are summed as floats in Python and rounded differently per screen (`timelogs.py:284-294`; `dashboard/page.tsx:151`).
* The demo seed contains rejected logs, so the question will show on the day.
* There are no rates, so the report shows hours and no money.

**Recommendation.** A definitions table in the design and a legend on the page. One option that adds up: Logged (all), Approved, Pending, Rejected, Billable, Billable and approved. Decide whether hours on deleted items count. Sum as `Numeric` in SQL, round once, and use the same decimals on the page, in print and in CSV.

#### M7. Printing starts from nothing in the web app

*Raised by all seven lenses. The print consequences are inferred from normal browser behaviour and were not tested.*

* There is no print styling anywhere in `web/src`: no `@media print`, no Tailwind `print:` classes, no `@page`, no `window.print`.
* Every signed-in page sits inside a sticky header with navigation and an admin banner (`web/src/components/app-shell.tsx:63`, `117-118`; `web/src/app/(app)/layout.tsx:7-13`). Project pages add the tab bar (`web/src/components/project/context.tsx:107-125`).
* Bars and progress strips are background-coloured spans (`dashboard/page.tsx:39-54`, `71-72`; `web/src/components/project/planning.tsx:55-59`). Browsers leave backgrounds out of print unless told otherwise, so they would print blank.
* Tables sit in `overflow-x-auto` wrappers and names use `truncate` (`dashboard/page.tsx:45`, `118`, `163`), which clip on paper.
* The theme follows the operating system's dark setting (`web/src/app/globals.css:24-42`). A dark-mode laptop may print light text on white.
* Pages load data in the browser after load (`dashboard/page.tsx:1`, `58-60`). Printing too early prints the loading state.
* "Saves as PDF" means the browser's own dialog, with its own margins, headers and footers. An audience hearing "PDF" may expect a download button.
* If the demo is the recorded tour, the Playwright recorder (`demo-video/feature-tour.cjs:14`, `31`) probably cannot operate the native print dialog (inferred).

**Recommendation.** One shared print frame used by every report: hide the shell and tabs, pin the light palette, show numbers as text beside every bar or set `print-color-adjust: exact`, repeat table headers across pages, keep rows whole, and enable the Print button only when data has loaded. Use the wording "print to PDF from the browser". Rehearse in the exact browser on the demo machine. The choice of browser printing over a PDF library is sound: a server-side renderer would not fit the 768 MB api limit.

**The lenses differ on placement.** Zoom-out and structural recommend keeping report pages inside the `(app)` route group, so they keep the session provider, and hiding the shell with print rules. Design and comprehension describe a dedicated bare print layout. The first is less work.

#### M8. "Each table downloads as CSV" is the costliest sentence, and the CSV code has four traps

*Raised by zoom-out, design, structural, comprehension, implementation-readiness, codebase-details and inventive-catalyst.*

* Three reports hold six to ten tables. One route per table multiplies actions and tests.
* `export_rows` holds the byte-order mark, the writer, `safe_cell`, the chunking and the issue query in one function, and the router helper is tied to it (`reports.py:124-201`; `routers/reports.py:83-98`). It emits only the fixed issue column set (`reports.py:38-43`). Nothing writes a CSV of an aggregate table.
* **Leak trap:** `export_rows` applies no visibility filter (`reports.py:157-161`). Reusing it for a portfolio CSV would give every project to a non-admin.
* **Negative-number trap:** `safe_cell` prefixes any cell starting with `-` with an apostrophe, and a test pins that (`reports.py:45-50`; `api/tests/test_sprints_reports.py:113`). A "planned minus logged" figure of -3.5 reaches Excel as text.
* **Truncation trap:** the export reads in its own session while streaming (`reports.py:130`), and the audit row is committed before the first byte. A failure mid-stream arrives as a truncated file with status 200 and an audit entry for a download the person never fully received.
* **Invisible literal:** the byte-order mark is an invisible character in source (`reports.py:128`) and is easy to lose when copied.

**Recommendation.** Each report returns one structure of named tables (columns plus rows); the screen, the print view and the CSV all read it. One generic server-side function turns a table into CSV with the mark (as a named constant `"\ufeff"`) and `safe_cell`. Build these small files in memory and return them whole. Offer one CSV per report at most, through `format=csv` on the report route; for the demo the time report alone is enough. Export planned and logged as two columns with no difference column. Do not change `safe_cell`. Name files `planwise-<name>-<period>.csv`.

#### M9. The demo data will surprise on the day

*Raised by design, structural, comprehension, implementation-readiness and inventive-catalyst. Worked out from the seed logic; the seed was not run.*

* Seeded logs are approved only when older than six days, with about 1 in 14 of those rejected; newer logs are pending (`api/app/demo_plan.py:327-330`). A default range of "this week" or "this month" on 5 December shows an Approved column of zeros.
* 5 December 2026 is a Saturday and the seed skips weekends (`demo_plan.py:319`), so "today" is empty too.
* Only the APP and WEB projects get time logs. MKT, OPS, EVT and FEED will show zero hours in the portfolio.
* Seed dates are relative to the day of seeding (`api/app/demo.py:103`) and hours are hashed from the calendar day (`demo_plan.py:322`). A reseed on the 5th gives different numbers from a rehearsal on the 4th.
* `demo-admin` is a global admin and sees every project (`policy.py:103-107`). Showing "only what the signed-in person can see" needs a second sign-in.

**Recommendation.** Default the range to the last 30 days. Keep specific numbers out of the talk track. Rehearse on data seeded the same day as the demo. Any seed change must keep `api/tests/test_cli.py:35-78` passing.

#### M10. Cross-project report routes get no generated permission test

*Raised by design, structural, comprehension, implementation-readiness, codebase-details and inventive-catalyst.*

* The generated permission matrix walks project-scoped routes only (`api/tests/test_authz.py:149-157`). Portfolio and cross-project time routes are `user` actions and are skipped.
* The cross-project leak test uses a hand-kept list of paths (`api/tests/test_planning.py:458-483`). New routes and their CSV forms are covered only if someone adds them.
* `docs/architecture.md:165` requires every read path to start from `visible_project_ids` and have its own non-member test.

**Recommendation.** A hand-written test per cross-project report proving that a non-member's project and its hours never appear, plus the new paths in the canary list. Budget this inside the two days. Two ideas reduce the cost: put the project report under `/projects/{key}/...` with a viewer-level read action and default parameters, so the generated matrix exercises the whole service for outsider and viewer; and later, generate the leak test's path list from the registry.

#### M11. Where the Reports area lives is undecided

*Raised by structural, comprehension, zoom-out, codebase-details and inventive-catalyst.*

* The top navigation has seven items; Reports would be the eighth (`web/src/components/app-shell.tsx:17-25`).
* A project has up to thirteen tabs, and admins can switch most of them off (`web/src/components/project/context.tsx:41-70`; `projects.py:35-50`). The concept does not say whether a project report is a tab, whether it gets a switch, or how existing switches apply.
* A project-level tab touches the toggle list in three places. Toggles are stored as JSON, so it needs no migration, but it is more work.

**Recommendation.** One top-level `/reports` area with the project chosen inside it, a link from the project Dashboard, no new project tab and no new module switch. Keep the project and range in the URL query string, so nothing is stored, a shared link reproduces the page, and a later emailed summary can link to it.

#### M12. A failing or disputed report cannot be diagnosed

*Raised by codebase-details.*

* The 15-second statement timeout is not mapped to any error code, so a slow report surfaces as a generic `internal_error` (`api/app/core/middleware.py:70-77`). The api runs with no access log (`api/Dockerfile:42`), and Postgres' slow-query log carries no request ID.
* The existing audit row records only action and project (`routers/reports.py:84-91`). It does not record which report, which range, or whether it was a CSV.

**Recommendation.** Each report service writes one log line with report name, project count, date range, row count and duration; the request ID is added automatically (`api/app/logging.py:29-31`). Record report name, range and format in the audit `details`. Decide whether opening the print view is audited, since a printed page is an export in practice. This stays inside JSON logs, request IDs and the audit table, as `docs/architecture.md:53` requires.

### Nits

* **N1. "Today" is computed three ways.** `project_stats` uses the container's local zone (`reports.py:81`); home and time logging use the configured zone (`api/app/services/home.py:22`; `timelogs.py:80`); adoption and the export filename use UTC (`reports.py:206-207`; `routers/reports.py:93`). The api container sets no `TZ`, so overdue counts can differ between pages around midnight and a range boundary can be off by a day. Use one helper based on `settings.tz` for "today" and range edges, with inclusive ends. Do not copy line 81.
* **N2. No bug count exists on the server.** The Bugs tab counts in the browser from a list capped at 200 (`web/src/app/(app)/p/[key]/bugs/page.tsx:18-27`). Add a grouped count (open, high priority, opened and fixed in the period) on the server.
* **N3. The overdue list is capped at 20 with no total** (`reports.py:82-84`). A printed report needs "20 of N", or a count.
* **N4. The stated reason for dropping the emailed copy is inaccurate.** SMTP support, a mail client and a daily digest job exist; SMTP is blank by default (`api/app/config.py:39-45`, `78-79`; `api/app/core/mail.py`; `api/app/jobs/tasks.py:103`; `.env.example:22-29`). Reword to "left out of this round because no SMTP server is configured on the demo host". "Scheduled export" is on the source feature list (`docs/zoho-feature-list.md:40`), so prepare that answer. Leaving it out is right.
* **N5. API naming, defaults and limits are unspecified.** Follow the existing pattern, for example `/projects/{key}/reports/status` and `/reports/time`, with `start_date` and `end_date` as in `api/app/routers/planning.py:135`. Give the dates defaults: a viewer-level project GET called with no parameters must not fail (`test_authz.py:185-190`). Reads have no rate limit (`api/app/core/ratelimit.py:116-117`), so cap the range at about a year. Reuse "The end date must be on or after the start date." (`planning.py:95`) and add an empty-result message.
* **N6. Reuse and tidiness.** Put new report code in its own service module; the reports router already mixes sprints, stats, exports and adoption. Split the audit, filename and headers part out of `_csv`. Reuse `hours`, `dateRange` and `Progress` from `web/src/components/project/planning.tsx:33-64`. The `Stats` type is declared twice on the web side; do not add a third. Do not copy `export_rows` loading lookups for every project (`reports.py:131-147`).
* **N7. A printed report cannot be traced back.** Print a header or footer with the title, project, period, generated time, time zone, who generated it and the definitions used.
* **N8. Documents to update.** `docs/architecture.md` (read-path list at line 165, permission table at 168-175, the demo-branch paragraph at line 62), the README status line and the demo tour script.
* **N9. The grain of the time report is unstated.** Say whether it is one row per person, per person and project, or per person and day, and how deactivated people appear (the UI falls back to "Someone" at `dashboard/page.tsx:151`).

### What holds up

* No schema change is needed. Every column the three reports use already exists (`time_logs.log_date`, `is_billable`, `approval`; `issues.type`, `estimate_hours`, `due_date`, `resolved_at`; phases), and existing indexes are enough at this team size. Rollback is "redeploy the previous images".
* Browser printing in place of a PDF library is the right choice under "no new runtime service" and a 4 GB machine.
* Cross-project access is a solved pattern in the code (`visible_project_ids` plus a `user` action, as on the home page and timesheet).
* Leaving out the scheduled email is the right cut.

## Goals vs. Non-Goals

**Goals (as stated, with the clarifications the review requires)**

* A Reports area that can be shown on 5 December 2026, inside the existing stack.
* A project status report, a report across all projects the signed-in person can see, and a time report by person.
* A chosen date range that applies to activity figures; position figures are labelled "as of" the generated time.
* Each report prints from the browser to PDF through a shared print frame.
* CSV download built on the server with the existing formula-injection guard.
* One definition of each figure, the same on existing screens, the reports, the printout and the CSV.
* No person sees a project they are not a member of, proven by a non-member test per report.

**Non-goals (proposed, for the owner to confirm)**

* Rebuilding completion, phase progress or overdue work as of a past date.
* Any migration: no new table, column or index, and no saved report definitions.
* A PDF library or server-side renderer.
* A scheduled emailed copy in this round.
* CSV built in the browser.
* Money, rates or cost; the time report shows hours only.
* A new project tab or module switch for reports.
* Changing the shape of `GET /projects/{key}/stats` or the behaviour of `safe_cell`.

## Alternatives Weighed

| Option | What it is | For | Against |
| --- | --- | --- | --- |
| A. As written | Three new reports, each with its own endpoint, page, print layout and a CSV per table | Matches the concept; a distinct "Reports" moment | Does not fit two days with the coverage gates; duplicates the dashboard and projects list; six to ten CSV routes |
| B. Thin Reports area | A `/reports` index with three pages; one range parser, one table-shaped response, one CSV function, one print frame; three small row-builders; one CSV per report | Keeps the Reports area; shared parts are tested once; a fourth report later is one row-builder and one registry line | A generic table shape built under pressure; still three pages; the last report in the cut order may not ship |
| C. Print what exists | Print frame, Print button and bug count on the existing dashboard and Time tab; the projects list as a table; one new endpoint and page for time by person, with the only CSV | Least new code; figures match existing screens by construction; largest margin for the gates | No single Reports place to show unless a small index page links the three; screen and print layouts share one page |
| D. Browser-built CSV | Build CSV in TypeScript from the JSON | No new routes or actions | Duplicates the injection guard where no tests run; loses the audit entry. Rejected by every lens that weighed it |
| E. Nightly snapshot table | A worker job writes one summary row per project per day, for true history | Makes "status over a range" real in time | Additive migration and a new job; cannot back-fill, so it would hold two days of history on 5 December. A follow-up, not a demo item |

**Reading of the lenses.** No lens supports A. Zoom-out and structural prefer C; design, codebase-details and inventive-catalyst describe B with C as the fallback; comprehension and implementation-readiness describe a mix (extend existing pages, one new page for the cross-project tables). B and C share most of their parts: the print frame, the time-by-person query, the shared CSV function and the two-kinds-of-figure labelling are the same work in both. Building those first keeps both options open until the evening of the 4th.

## Key Decisions & Staging for Next Steps

### Decisions for the owner before any code

| # | Decision | Suggested default from the review |
| --- | --- | --- |
| 1 | Which figures follow the date range and which are "as of now" (B1) | Activity figures follow the range; position figures are labelled "as of" the generated time; no historical reconstruction |
| 2 | Who sees other people's hours across projects (B2) | Owner's choice between (a) everyone, limited to visible projects and labelled; (b) project admins for their projects, own row for everyone else; (c) global admins only |
| 3 | Minimum role for report CSV, and whether downloads are audited (B2) | Owner's choice; whichever is chosen, built on the server and audited with report name and range |
| 4 | Shape: option B or option C (M3) | Build the shared parts first; decide by the evening of the 4th |
| 5 | Cut order (M1) | Project status, then time by person, then portfolio; CSV for reports 1 and 2 goes before any report does |
| 6 | Definitions of logged, billable and approved; rejected hours; hours on deleted items (M6) | Columns that add up: Logged, Approved, Pending, Rejected, Billable, Billable and approved |
| 7 | One completion source, and whether bugs and epics count (M4) | One function for all reports, with an equality test between portfolio row and project report |
| 8 | Portfolio columns; archived projects, FEED and switched-off modules (M5) | Start from `list_projects`; exclude archived by default |
| 9 | CSV per table, per report, or time report only (M8) | One per report at most; time report only for the demo |
| 10 | Default date range (M9) | Last 30 days |
| 11 | Placement (M11) | Top-level `/reports`, link from the Dashboard, range and project in the URL |
| 12 | Target branch, and committing the rename first (M2) | Commit the rename and get CI green before starting |
| 13 | Live demo or recorded tour, and which browser (M1, M7) | Owner's choice; a recorded tour probably cannot show the print dialog |

### Decisions taken (3 December 2026)

The owner approved these, and the reports were built on them the same day.

| # | Decision taken |
| --- | --- |
| 1 | Hours and task activity follow the chosen period. Completion, phases, overdue work, open bugs and estimates are labelled "As of today". No past day is rebuilt. |
| 2 | Members see reports for their own projects. Hours by person are shown to project admins for their projects and to global admins; everyone else sees only their own hours. |
| 3 | Report CSV is for project admins, built on the server, and audited (`report.csv`) with the report name and period. Cross-project files hold only administered projects. |
| 4, 5 | All three reports were built, in the order project status, time by person, all projects. Each has a CSV file. |
| 6 | Columns: Logged, Approved, Pending, Rejected, Billable, Billable and approved. Hours on deleted tasks stay counted. |
| 7 | One completion rule (a task with sub-tasks is counted through its sub-tasks; bugs and epics count). A test checks that the all-projects row equals the project report. |
| 8 | The all-projects report uses a fixed number of grouped queries, leaves archived projects out, and captions its totals with the number of projects the reader can see. |
| 9 | One CSV per report, with planned and logged hours as separate columns. |
| 10 | Default period: the last 30 days. Longest period: one year. |
| 11 | Top-level `/reports`, a link from the project Dashboard, project and period in the URL. |
| 12 | The rename to Planwise was committed first (`3194703`). |
| 13 | PDF is "print to PDF from the browser"; the recorded tour shows the report page, not the print window. |

### Staging

1. **3 December, first.** Commit or park the uncommitted changes and get CI green. Measure coverage headroom. Run the demo reset on the demo machine. Settle decisions 1, 2, 3, 5, 6 and 12.
2. **3 December.** Shared parts: one date helper on `settings.tz`, range parsing with defaults and validation, the table-shaped response, the generic CSV function, the print frame. Time-by-person query as one grouped SQL statement, with its non-member test.
3. **4 December, morning.** Project status report: bug and overdue counts, period activity figures, position figures labelled. Pages and print rules. Rehearse "print to PDF" in the demo browser, in light and dark mode.
4. **4 December, afternoon.** CSV for the time report. Portfolio report if time remains, with its non-member test and the canary-list entry. Settle decision 4.
5. **4 December, evening.** Freeze. Update `docs/architecture.md`, the README status line and the tour script.
6. **5 December, morning.** Reseed, smoke-test with a non-admin sign-in as well as `demo-admin`, and rehearse on the same day's data.

### Follow-ups after the demo

* A nightly per-project snapshot, if true status history is wanted (option E).
* A scheduled summary email that links to the report URL, once an SMTP server is configured.
* Generating the cross-project leak test's path list from the registry.
* Moving the dashboard onto the same uncapped completion source, so the 500-issue cap no longer produces a wrong figure without warning.
