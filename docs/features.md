# Planwise feature list

Everything Planwise does, area by area, with the limits that apply and who may use each feature. It is written for three readers: the people deciding which edition to buy, the operators who will run the server, and the staff who will use it every day.

How to read it:

* Sections 1 to 4 say what Planwise is, who it is for and how the three editions differ.
* Sections 5 to 18 list the features a person meets in the application.
* Sections 19 to 23 cover security, running the server, capacity, integrations, languages and accessibility.
* Section 24 lists what Planwise does not do. Section 25 is a glossary.

Every feature table has an **Ed.** column. It says which edition has the feature: **All** (editions 1, 2 and 3), **2, 3** or **3**. The editions are described in section 3.

Other guides, for more depth: [requirements](requirements.md), [architecture](architecture.md), [operations](ops.md), [Meetings and AI](meetings.md), [help desk](ticketing.md), [support operations](support-operations.md), [running for 100 to 200 people](scaling.md), [the interface guide](../web/UI.md), [feature comparison with Zoho Projects](zoho-feature-list.md) and the [README](../README.md).

## Contents

1. [What Planwise is](#1-what-planwise-is)
2. [Who it is for](#2-who-it-is-for)
3. [The three editions](#3-the-three-editions)
4. [Feature areas at a glance](#4-feature-areas-at-a-glance)
5. [Accounts and sign-in](#5-accounts-and-sign-in)
6. [Projects, members, roles and permissions](#6-projects-members-roles-and-permissions)
7. [Work items](#7-work-items)
8. [Planning](#8-planning)
9. [Time](#9-time)
10. [Documents and pages](#10-documents-and-pages)
11. [Search, saved searches and My work](#11-search-saved-searches-and-my-work)
12. [Notifications](#12-notifications)
13. [Home, dashboards and reports](#13-home-dashboards-and-reports)
14. [Automation rules](#14-automation-rules)
15. [Meetings and AI](#15-meetings-and-ai)
16. [The help desk](#16-the-help-desk)
17. [Administration](#17-administration)
18. [The interface](#18-the-interface)
19. [Security and privacy](#19-security-and-privacy)
20. [Operations](#20-operations)
21. [Capacity](#21-capacity)
22. [Integrations and API](#22-integrations-and-api)
23. [Languages and accessibility](#23-languages-and-accessibility)
24. [Known limits and what is not included](#24-known-limits-and-what-is-not-included)
25. [Glossary](#25-glossary)

## 1. What Planwise is

Planwise is a work tracker that an organisation runs on its own server. Teams keep their work in projects: tasks, bugs, stories and epics, arranged in phases and task lists, moved across a board, shown as a list, a Gantt chart and a calendar, with comments, files, time logging and reports. The help desk editions add a portal where colleagues and customers raise requests, and the tools a support team needs to answer them on time. Planwise runs as one Docker Compose stack on a single Linux server, keeps all its data on that server, and by default contacts no outside service. One optional feature, Meetings and AI, sends data to outside services, and only after an admin switches it on.

## 2. Who it is for

| Reader | What Planwise gives them |
|---|---|
| Management | One place to see every project's progress, overdue work, hours logged and (in the help desk editions) tickets by client and missed SLA targets. Reports print or download. |
| Project leads (project admins) | Phases, task lists, sprints, a board, a Gantt chart, time approval, project settings, automation rules and a status report for each project. |
| Staff (members) | Their own work on one page, a weekly timesheet, comments with mentions, files, notifications in the application and by email. |
| Support teams (agents) | A queue of tickets ordered by urgency, SLA targets, internal notes, time per ticket and support reports. Help desk editions only. |
| Requesters | A simple portal to raise a request, follow it, reply, close it and rate it. They never see the projects. Help desk editions only. |
| Operators | An install that needs one server, nightly verified and encrypted backups, a status page, scripted upgrades and restores. |

Planwise ships sized for 20 to 30 people. Section 21 covers larger teams.

## 3. The three editions

| | Edition 1 | Edition 2 | Edition 3 |
|---|---|---|---|
| Name | Planwise (Python) | Planwise Help Desk (.NET) | Planwise Help Desk (Python), new interface |
| Backend | Python, FastAPI | C#, ASP.NET Core on .NET 10 | Python, FastAPI |
| Work tracking (sections 5 to 15, 17) | Yes | Yes | Yes |
| Help desk (section 16) | No | Yes | Yes |
| Interface | Standard | Standard | Rebuilt (section 18) |
| Database | PostgreSQL | PostgreSQL, same tables | PostgreSQL, same tables plus extra indexes |
| Web address and API | `/api/v1` | `/api/v1`, the same routes | `/api/v1`, the same routes |
| Guide for 100 to 200 people | No | No | Yes ([scaling.md](scaling.md)) |
| Source branch | `python-docker` | `dotnet-ticketing` | `python-ticketing` |

What is the same in all three: the feature set of the work tracker, the web application's pages (apart from the help desk pages and the interface differences in section 18), the way it is installed, backed up, restored and upgraded, and the optional Meetings and AI feature.

**How the .NET backend differs from the Python backend.** Edition 2 was built to answer the same requests in the same way as the Python backend. Three differences are deliberate and hold for the whole backend: some validation messages are worded differently, request bodies are checked more strictly for JSON types, and rendered Markdown has no line break at its end. Encrypted keys for Meetings and AI saved by one backend can be read by the other, so a database can move between editions 2 and 3. The command line is called differently: `python -m app.cli …` in editions 1 and 3, `dotnet Planwise.Api.dll cli …` in edition 2.

**What else differs in edition 3.** Besides the help desk and the rebuilt interface, edition 3 carries later server work that editions 1 and 2 do not have:

| Difference | Editions 1 and 2 | Edition 3 |
|---|---|---|
| Many wrong passwords from one network address | After 30 failed sign-ins from one address in 15 minutes, every sign-in from that address is asked to try again later until the count expires | The address is slowed down for 60 seconds (doubling on repeats, up to 15 minutes); accounts that signed in from that address in the last 30 days still get in |
| Guessing the current password on the Change password form | Held back only by the general limit on changes | 10 tries in 15 minutes per person |
| Server too busy to answer | The request fails with a general error after a wait of about 30 seconds | The server answers "busy, try again" with a 5-second hint |
| Email backlog | 50 emails a minute | Up to 500 emails a minute |
| "Overdue" on My work | Compared with the date in UTC | Compared with the date in the server's time zone |
| SLA report (help desk) | Edition 2: one list | Pages of 500 targets |
| Hourly SLA alert (help desk) | Edition 2: any missed target not yet announced | Targets missed in the last 7 days |
| Portal "Your settings" page (help desk) | Edition 2: none | Requesters change their password and email choice in the portal |
| Settings for API processes and database connections (`API_WORKERS`, `DB_POOL_SIZE`, `DB_MAX_OVERFLOW`) | Fixed | Set in `.env` |
| Database indexes for large installs, load test with a mixed workload | No | Yes |

## 4. Feature areas at a glance

| Area | Section | Edition 1 | Edition 2 | Edition 3 |
|---|---|---|---|---|
| Accounts, invites, sign-in protection | 5 | Yes | Yes | Yes |
| Projects, members, roles | 6 | Yes | Yes | Yes |
| Work items: tasks, bugs, stories, epics | 7 | Yes | Yes | Yes |
| Planning: phases, task lists, sprints, board, list, Gantt, calendar | 8 | Yes | Yes | Yes |
| Time logging, timesheet, approvals | 9 | Yes | Yes | Yes |
| Documents and pages | 10 | Yes | Yes | Yes |
| Search, saved searches, My work | 11 | Yes | Yes | Yes |
| Notifications and email | 12 | Yes | Yes | Yes |
| Home, dashboards, reports, exports | 13 | Yes | Yes | Yes |
| Automation rules | 14 | Yes | Yes | Yes |
| Meetings and AI (optional) | 15 | Yes | Yes | Yes |
| Help portal for requesters | 16 | No | Yes | Yes |
| Service desks, request types, queue, SLA, internal notes | 16 | No | Yes | Yes |
| Clients, support levels, escalation contacts, support reports | 16 | No | Yes | Yes |
| Administration: people, teams, status, activity log, audit trail | 17 | Yes | Yes | Yes |
| Rebuilt interface: grouped side menu, dialogs, toasts, phone layouts | 18 | No | No | Yes |
| Backups, restore, upgrades, status page | 20 | Yes | Yes | Yes |
| Guide and settings for 100 to 200 people | 21 | No | No | Yes |

## 5. Accounts and sign-in

What it is for: only invited people get in, each with their own account, and a lost or guessed password does little harm.

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| Invite by link | A Planwise admin invites a person by email address. The invite is a link that works once, for 72 hours. Planwise emails it when email is set up; otherwise the admin copies the link and passes it on. A new invite for the same address cancels the earlier ones. An admin can cancel a pending invite. | Planwise admin | All |
| Invite options | The invite can add the person to one project with a role (Project admin, Member or View only) and can make them a Planwise admin. | Planwise admin | All |
| Account type and client on the invite | The invite can create a Staff account or a "Portal only (requester)" account, and can link the person to a client. A requester invite cannot carry a project or admin rights. | Planwise admin | 2, 3 |
| Accepting an invite | The invited person opens the link, types their name and a password twice, and is signed in. | Invited person | All |
| No public sign-up | There is no registration page. The sign-in page says "Ask a Planwise admin to invite you". | – | All |
| Sign in | Email and password. The password field has a show and hide button. The sign-in page shows a one-line system status. | Everyone | All |
| Password rules | 10 to 200 characters, and not the same as the person's email address. No forced character classes and no forced expiry. | Everyone | All |
| Change password | Under Your settings, with the current password. It signs the person out on their other devices. | Everyone | All |
| Forgot password | "Forgot your password?" sends a reset link when email is set up. The link works once, for 24 hours. At most 3 reset emails an hour per address. The page answers the same whether or not the account exists. Using the link signs the person out everywhere and emails them that the password was changed. | Everyone | All |
| Reset link from an admin | An admin makes a reset link for a person (valid 24 hours) and passes it on. Planwise does not email this link. | Planwise admin | All |
| Session length | A session ends after 30 minutes without activity and after 8 hours in any case. Reading pages does not count as activity; typing, clicking and scrolling are reported at most once a minute. | Everyone | All |
| Session warnings | Two minutes before the idle limit a dialog offers "Stay signed in". Ten minutes before the 8-hour limit a notice says the session will end. When it ends, a sign-in dialog appears on the same page; after signing in, the change that failed is sent again. | Everyone | All |
| Account lockout | 5 wrong passwords in 15 minutes lock the account for 15 minutes. The message says when to try again. | Everyone | All |
| Clear sign-in lock | An admin sees a "Sign-in locked" badge on the People page and can clear the lock. | Planwise admin | All |
| Limit per network address | Many failed sign-ins from one address slow that address down. The exact rule differs by edition (section 3). | – | All |
| Limit on changes | 120 changes a minute per person. Beyond that the server asks the person to wait. | Everyone | All |
| Deactivate an account | An admin deactivates a person. They are signed out at once and can no longer sign in; their work and history stay. An admin can reactivate them. | Planwise admin | All |
| Sign out | From the account menu. Unsaved drafts kept in the browser are cleared on sign-out. | Everyone | All |
| First admin | The operator creates the first admin from the command line (`invite-admin`), which prints an invite link. | Operator | All |

Not included: single sign-on, sign-in with Google or Microsoft, LDAP, two-step verification. See section 24.

## 6. Projects, members, roles and permissions

What it is for: each team works in its own project; people see only the projects they belong to.

### Projects

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| Create a project | Name (up to 80 characters), key (2 to 10 capital letters or digits, starting with a letter; it cannot be changed later), description (up to 2,000 characters), owner, group, start and end dates. The creator and the owner become project admins. | Planwise admin | All |
| Start from a template | Product launch, Software release, Event, New employee onboarding. A template creates phases, task lists and tasks, dated from the project's start date. | Planwise admin | All |
| Project groups | Projects can be put in a group (for example Marketing, Product). The Projects page filters by group. | Planwise admin creates groups; project admin chooses one | All |
| Projects page | Each project shows its key, group, the reader's role, description, percent complete, finished tasks out of all tasks, owner, dates, open items and number of phases. "Show archived" includes archived projects. | Staff | All |
| Strict project | When on, a task's dates must fall between the project's start and end dates. | Project admin | All |
| Choose the tabs | A project admin switches tabs off and on: Dashboard, Tasks, List, Gantt, Calendar, Bugs, Time, Documents, Pages, Meetings. Board, About and Settings always stay. Switching a tab off deletes nothing. | Project admin | All |
| Optional features | Sprints and Story points are switched on per project. | Project admin | All |
| About page | The project's description and its members with their roles. | Project members | All |
| Archive | An archived project stays readable and stops all changes. It can be unarchived. | Project admin | All |
| Link a project to a client | The project's work then counts against that client in the support time report, and tickets from people with no client of their own take the project's client. | Project admin | 2, 3 |
| Feedback project | The first-admin command also creates a "Planwise feedback" project (key FEED) with two extra item templates, "Our use case" and "Something's missing", which feed the Adoption page (section 17). | Operator | All |

### Members and teams

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| Add people | Find a person by name or email (at least two letters) and add them with a role. Only people who already have a staff account can be added. | Project admin | All |
| Change a role, remove a member | Any time. Removing a member keeps their items, comments and logged time. | Project admin | All |
| Add a whole team | Adds everyone in a team at once with one role. People who are already members keep their role; deactivated people and requesters are skipped. | Project admin | All |
| Teams | A team is a named list of up to 200 people with an optional description (up to 500 characters). | Planwise admin | All |

### Roles

| Role | What it means |
|---|---|
| Planwise admin | Sees and administers every project, and manages people, teams, clients and the server's settings. Called "Admin" on the People page. |
| Project admin | Runs one project: its settings, members, sprints, phases, time approval and exports. |
| Member | Does the work: creates and changes items, comments, attaches files, logs time. |
| View only | Reads everything in the project and changes nothing. |
| Requester (portal only) | An account type, not a project role. Uses only the help portal. Editions 2 and 3. |

A person who is not a member of a project is told it does not exist. A member whose role is too low is told they are not allowed. Both rules are checked on the server for every request.

### Permissions matrix

"Yes" for Project admin, Member and View only means "in the projects where the person has that role". A Planwise admin has the Project admin column in every project.

| Action | Planwise admin | Project admin | Member | View only | Requester |
|---|---|---|---|---|---|
| Open the project: board, lists, Gantt, calendar, dashboard, documents, pages, items, comments, history | Yes | Yes | Yes | Yes | No |
| Create and change items, move cards, add sub-tasks and links | Yes | Yes | Yes | No | No |
| Comment, mention, attach files, follow an item | Yes | Yes | Yes | No | No |
| Edit own comment; delete own comment or own file | Yes | Yes | Yes | No | No |
| Delete anyone's comment or file | Yes | Yes | No | No | No |
| Delete and restore items | Yes | Yes | No | No | No |
| Log time; change own time until it is approved | Yes | Yes | Yes | No | No |
| Approve, reject or change anyone's time | Yes | Yes | No | No | No |
| Create and rename task lists; create and edit pages; add calendar events and reminders | Yes | Yes | Yes | No | No |
| Create, change and delete phases; delete task lists and pages | Yes | Yes | No | No | No |
| Create, start, complete and delete sprints | Yes | Yes | No | No | No |
| Project settings: name, plan, tabs, statuses, labels, custom fields, rules, archive | Yes | Yes | No | No | No |
| Add, change and remove members; add a team | Yes | Yes | No | No | No |
| Read the project's status report | Yes | Yes | Yes | Yes | No |
| Download CSV files (project items, reports) | Yes | Yes | No | No | No |
| Use Meetings and AI in the project | Yes | If allowed by an admin | If allowed by an admin | No | No |
| Home, My work, Search, Timesheet, Calendar, Reports | Yes | Yes | Yes | Yes | No |
| Own settings, own notifications | Yes | Yes | Yes | Yes | Yes |
| Create projects, project groups and teams | Yes | No | No | No | No |
| People, invites, reset links, status page, activity log, audit trail, Adoption, export of all items | Yes | No | No | No | No |
| Meetings and AI keys and limits | Yes | No | No | No | No |
| **Help desk (editions 2 and 3)** | | | | | |
| Raise and follow own requests in the help portal | Yes | Yes | Yes | Yes | Yes |
| Open the queue and tickets of a desk; read internal notes | Yes | Yes | Yes | Yes | No |
| Reply to a requester, write an internal note, change a ticket's client and level, log time on it | Yes | Yes | Yes | No | No |
| Service desk settings: portal on or off, introduction, request types, support levels, escalation contacts | Yes | Yes | No | No | No |
| Support page: overview and SLA report for the desks the person can see | Yes | Yes | Yes | Yes | No |
| Support time report | Everyone's time | Own time | Own time | Own time | No |
| Manage clients | Yes | No | No | No | No |

## 7. Work items

What it is for: every piece of work is one item with a key such as `MKT-12`, a status, an owner and a history.

### Types, templates and fields

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| Item types | Task, Bug, Story, Epic. An epic groups other items, one level deep. | Members | All |
| Create | The Create button (or the C key, when not typing in a field) opens a dialog: choose the project, then a starting point: Request, Bug, Content task or Blank. Each template fills the description with headings to complete. | Members | All |
| Title and description | Title up to 255 characters. Description in Markdown, up to 100 KB, with a Write and Preview switch and buttons for bold, italic, bulleted list, numbered list and link. | Members | All |
| Status | Each project has its own statuses, in three categories: To do, In progress, Done. A new project starts with To Do, In Progress and Done. | Members change an item's status; project admin manages the list | All |
| Manage statuses | Add (name up to 40 characters), rename, change category, reorder, delete. Deleting a status asks where its items go. A project always keeps at least one To do and one Done status. | Project admin | All |
| Assignee and reporter | One assignee, who must be a member of the project. The reporter is the person who created the item. | Members | All |
| Priority | Highest, High, Medium (the default), Low, Lowest. | Members | All |
| Dates | Start date and due date. An item past its due date and not finished is marked "Overdue" in lists and on the board. | Members | All |
| Labels | Up to 20 labels per item. A label has a name (up to 40 characters) and one of 9 colours. | Members apply labels; project admin manages them | All |
| Story points | 0 to 999, when the project has story points switched on. | Members | All |
| Estimate | Estimated hours, 0 to 9,999. The item shows hours logged against the estimate and warns when it is over. | Members | All |
| Custom fields | Up to 20 fields per project, shown on every item. Kinds: text (up to 500 characters), number, date, choice (up to 30 choices of up to 80 characters). | Project admin defines; members fill in | All |
| Percent complete | A task with sub-tasks shows the share of its sub-tasks that are done. A task without sub-tasks is 0 % or 100 % by its status. The figures roll up to task list, phase and project. | – | All |

### Structure

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| Sub-tasks | Break a task into steps, one level deep. A sub-task belongs to its parent's task list. Type a title and press Enter to add one. | Members | All |
| Dependencies | Say that a task "waits for" another task in the same project. Circles are refused. The item shows what it waits for and what waits for it; the Gantt chart draws the links. | Members | All |
| Epic | Put an item under an epic. The epic's page lists its items. An epic can be created from the Epic picker. | Members | All |
| Repeating tasks | Set a task to repeat every day, every week or every month. Finishing the task creates the next one with its dates moved on, carrying the assignee, labels, estimate and custom fields. (The API also accepts longer intervals, 1 to 365 days, weeks or months, and an end after 1 to 999 further times; the item page does not offer these.) | Members | All |
| Follow | Follow an item to be told when its status changes. The item shows who follows it. | Members | All |

### Comments, files and history

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| Comments | Markdown, up to 100 KB, with preview. The author can edit a comment. The author or a project admin can delete it; a "deleted" marker stays and its files are removed. | Members | All |
| Mentions | Type `@` to pick a project member. The person is notified. Only members of the project can be mentioned. | Members | All |
| Attach files | Drop files on the item, use "Attach files", or paste or drop them into a description or comment. Up to 25 MB per file. A progress bar shows the upload. | Members | All |
| Allowed file types | PNG, JPEG, GIF, WebP, PDF, TXT, CSV, DOCX, XLSX, PPTX, ODT, ODS. The type is checked from the file's content, not its name. Other types are refused. | – | All |
| Upload limits | 1 GB per person per day. Uploads are refused when the server's disk has less than 5 GB or 10 % free. A file that is uploaded but never attached is removed after 24 hours. | – | All |
| Images inline | An attached image can be shown inside a description or comment. Other files are links that download. | Members | All |
| Remove a file | The person who uploaded it, or a project admin. | Members | All |
| History | Every item keeps a list of what happened: created, each field change with old and new value, comments, files, deletion and restoring, sprint carry-over. It cannot be edited. | Project members | All |
| Edit conflicts | If two people edit the same title or description, the second is shown both versions and chooses "Save mine anyway" or "Use theirs". Other fields take the last change. | Members | All |
| Delete and restore | Deleting hides the item from boards and lists and keeps its history. A project admin can restore it. | Project admin | All |
| Drafts | A half-written new item, title, description or comment is kept in the browser and offered again after a reload, an expired session or an upgrade. | Members | All |
| Draft with AI, Suggest with AI | Optional, see section 15. | People allowed to use Meetings and AI | All |

## 8. Planning

What it is for: lay the work out in time and see it from several sides. All views show the same items.

### Phases, task lists and the Tasks tab

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| Phases | A phase is a stage of the project with a name (up to 120 characters), an owner and dates. | Project admin | All |
| Task lists | A task list groups related tasks, inside a phase or outside the phases. | Members create and rename; project admin deletes (its tasks stay) | All |
| Tasks tab | The whole project as a tree: phase, task list, task, sub-task. Each level shows percent complete, tasks done, hours logged against hours planned, and dates. "Hide done" hides finished tasks. A task is added by typing a title in a list and pressing Enter. | Project members | All |
| Roll-up | Progress, estimates, logged hours and dates are summed from tasks up to task list, phase and project. | – | All |
| Size limit | The Tasks tab and the Gantt chart show the first 500 tasks of a project and say so when there are more. | – | All |

### Board

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| Columns | One column per status, in the project's order, with a count. | Project members | All |
| Move cards | Drag a card to another column or position with a mouse, a finger or the keyboard. Each card also has a "Move to…" menu, for phones and for people who do not drag. | Members | All |
| Done column | Finished items stay on the board for a number of days set per project (1 to 365, 14 by default). | Project admin sets it | All |
| Large columns | A column shows up to 200 cards at first, with "Load more". | – | All |
| Stays current | The board refreshes every 20 seconds while its tab is in view. | – | All |
| With sprints | When sprints are on, the board shows the active sprint; a switch shows items outside it. | Project members | All |

### List, Bugs, Gantt, Calendar

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| List tab | A table of the project's items with key, title, status, assignee, priority, due date and last update. Sort by a column. Filter by status, assignee (anyone, me, unassigned or a person), label, type and priority, and hide done items. 50 rows at a time, then "Load more". | Project members | All |
| Bugs tab | The project's bugs with counts of open bugs, high-priority open bugs and fixed bugs, and a switch for open bugs only. | Project members | All |
| Gantt tab | A read-only chart: one row per phase, task list, task and sub-task, a bar from start date to due date coloured by status, a line for today, arrows for "waits for" links (red when the waiting task starts before the other ends). Zoom by days, weeks or months. Dates are changed on the item. | Project members | All |
| Project calendar | A month grid of the project's tasks by due date, with its events and reminders. Switches for tasks, events, reminders, "Only my tasks" and "Hide done". | Project members | All |
| Calendar (all projects) | The same month grid across every project the person is in, with a project filter. | Staff | All |
| Too much on one day | A day is marked when one person has three or more open items, or more than 8 planned hours, due on it. The mark names the people. A day with many entries shows a few and "+N more". | Project members | All |
| Events and reminders | Add an event or a reminder to a project's calendar: title (up to 200 characters), note (up to 2,000), date, optional start and end time. Entries do not repeat. Only the project's members see them. | Members add; the author or a project admin changes and deletes | All |
| Reminder notifications | At a reminder's time (09:00 when it has no time) every member of the project gets a notification. | – | All |
| Alerts in the browser | While Planwise is open, a pop-up with a chime announces a reminder at its time and an event ten minutes before it starts. A person can turn the sound off and can allow desktop notifications. Dismissed alerts stay dismissed in that browser. | Project members | All |

### Sprints

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| Switch on | Sprints are off until a project admin switches them on. Switching them off hides them and keeps their data; it is refused while a sprint is running. | Project admin | All |
| Plan | Create a sprint with a name, a goal and dates. It starts as Planned. Items are put in a sprint from their Sprint field; items with no sprint are the backlog. | Project admin creates; members assign items | All |
| Run | Start a sprint (one active sprint per project) and complete it. On completion the unfinished items move to a planned sprint or back to the backlog, as the admin chooses, and the move is written in each item's history. | Project admin | All |
| Delete | Only a planned sprint can be deleted. | Project admin | All |

## 9. Time

What it is for: people record the hours they spend on tasks; project admins approve them; reports add them up.

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| Log time on an item | On the item's Time tab: hours, or a start and end time of day from which Planwise works out the hours; the day; a note (up to 500 characters); billable or not (billable by default). Up to 24 hours per entry. The day cannot be later than tomorrow. | Members | All |
| Timesheet | A week (Monday to Sunday) as a grid: one row per task, one cell per day. The rows are the tasks the person logged time on that week and up to 40 open tasks assigned to them. Typing a number in a cell logs time; clearing it removes the entry. Day totals and a week total; a day over 8 hours is shown in red. | Staff | All |
| Change own time | A person changes or deletes their own entries until they are approved. | Members | All |
| Approvals | A page listing time in the projects a person administers, in three tabs: Waiting, Approved, Rejected. Approve or reject one entry, or approve all. | Project admin | All |
| After approval | Approved time is locked for the person who logged it. A project admin can still change any entry. | – | All |
| After rejection | Rejected time is left out of every total. When the person changes it, it goes back to Waiting. | – | All |
| Billable hours | Each entry is billable or not. The project's Time tab and the time report show billable totals. | Members | All |
| Project Time tab | Hours planned, hours logged, billable hours, hours by person, and planned against logged by phase. | Project members | All |
| Hours in reports | The Home page shows the person's hours for the week; the project dashboard shows hours by person and per week; the reports show hours by person and project (section 13). | – | All |
| Time on tickets | Hours logged on tickets count as support in the support time report (section 16). | Members | 2, 3 |

## 10. Documents and pages

What it is for: keep the project's files and written notes with the work.

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| Documents tab | Every file attached to an item or comment in the project, newest first (up to 500), with the item it belongs to, who added it, when and its size. | Project members | All |
| Pages tab | Simple written pages for the project, such as meeting notes or a checklist. Title up to 200 characters, body in Markdown up to 200,000 characters. Each page shows who changed it last and when. | Members create and edit; project admin deletes | All |
| Safe downloads | Files are always sent as downloads with a restricted content policy, so a file cannot run in the Planwise page. | – | All |

There are no folders, no file versions and no editing of office documents inside Planwise.

## 11. Search, saved searches and My work

What it is for: find an item quickly, and see what needs you.

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| Quick search | A search box at the top of every page. Typing an item key (`MKT-12`, in any letter case, also with Devanagari digits) opens that item. | Staff | All |
| Search page | Searches keys, titles and descriptions of every project the person is in. It finds whole words, parts of words and titles with small typing mistakes. It shows the 50 best matches. Comments and the contents of files are not searched. | Staff | All |
| Filters | Project, assignee (anyone, me, unassigned), type, priority, due from, due to, hide done. Filters work with or without words. | Staff | All |
| Nepali text | Text is found in Devanagari and in Nepali written with Latin letters, each as typed. A search in one script does not find text in the other. | Staff | All |
| Saved searches | Save the current words and filters under a name (up to 80 characters), run them again from "Saved searches", delete them. Only the person who saved them sees them. | Staff | All |
| My work | Four lists: Overdue, Due in the next 7 days, Assigned to me (no due date, or due later), and "I asked for" (items the person reported that are assigned to someone else). Up to 100 items in each of the first three and 50 in the last. The page refreshes every minute. | Staff | All |

## 12. Notifications

What it is for: people learn about what concerns them without watching every project.

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| What is announced | Being assigned an item; being mentioned; a comment on an item the person is assigned to, reported or commented on; a status change on an item the person follows, is assigned to or reported; an item due within 2 days (sent at 07:00); a calendar reminder; a server problem (admins only). A person is never notified about their own action. | Staff | All |
| Help desk notifications | A new ticket (to the default assignee, or to the desk's project admins); a reply from the requester; for the requester, a reply from the team and a change of status; a missed SLA target (section 16). | Staff and requesters | 2, 3 |
| The bell | A bell at the top of every page shows the number unread and the latest notifications. It checks for new ones every minute. | Everyone | All |
| Notifications page | Everything Planwise has told the person, newest first, with "Only unread" and "Mark all as read". | Everyone | All |
| Email | Each person chooses: no email, an email right away for each notification (the default), or one daily summary at 08:00. With the daily summary, mentions can still come right away. Email is sent only when the operator has set up an SMTP server. | Everyone | All |
| What an email contains | The item's key and title, who did what, and a link. Never the description or the text of a comment. | – | All |
| Delivery | A failed email is tried again after 1 minute, 5 minutes, 30 minutes, 2 hours and 12 hours. The status page shows when email is not going out. | – | All |
| Lost access | A person who leaves a project or is deactivated stops seeing and receiving notifications about it. | – | All |
| Clean-up | Read notifications are deleted after 180 days. | – | All |

## 13. Home, dashboards and reports

What it is for: answer "where do we stand?" for a person, a project and the whole organisation.

### Home and project dashboard

| Feature | What a person sees | Who | Ed. |
|---|---|---|---|
| Home | Counts: my open tasks, overdue, due in the next 7 days, projects, time to approve. My tasks (soonest first). Work across projects by status. Items created and finished per week for 8 weeks. The person's projects with owner, open items and percent complete. My hours this week by day. Team hours per week. Phases ending in the next three weeks. Recent activity in the person's projects. | Staff | All |
| Project dashboard | Percent complete, tasks done, hours logged against planned, open items, items created and finished in the last 7 days, created and finished per week for 8 weeks, hours logged per week, items by status, open items by person, overdue items, phases with owner, dates and progress, hours by person. | Project members | All |

### Reports

The Reports area has three reports. Each has a period (Last 7 days, Last 30 days, This month, Last month, or any dates up to one year; 30 days by default), says who made it and when, and explains how its figures are worked out. Figures that describe the position today are kept apart from figures for the period.

| Report | What it shows | Who | Ed. |
|---|---|---|---|
| Project status | One project: percent complete, overdue tasks, open bugs, estimated hours, hours logged to date and in the period, tasks created and finished, bugs opened and fixed; tables of phases, overdue tasks (up to 50) and hours by person. | Any member of the project | All |
| All projects | Every project the reader can see on one page, with totals: group, owner, dates, tasks done, percent complete, overdue, open bugs, estimated hours, hours logged to date, in the period and approved in the period. Archived projects are left out. | Staff | All |
| Time by person | Hours by person, by person and project, and every time entry (up to 2,000): logged, approved, waiting, rejected, billable. A reader sees everyone's hours in the projects they administer and their own hours elsewhere. | Staff | All |

### Exports and printing

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| Print or save as PDF | Every report has "Print or save as PDF". It opens the browser's print window with a layout made for paper: no menus or filters, always light colours. Saving as PDF is done by the browser. | Anyone who can read the report | All |
| Report CSV | "Download CSV" on each report. The cross-project reports' CSV holds the projects the reader administers. | Project admin | All |
| Project items CSV | Every item of a project as a CSV file with 24 columns (key, type, title, status, priority, assignee, reporter, labels, dates, estimate, logged hours, phase, task list, parent task and more). | Project admin | All |
| All items CSV | Every item in every project as one file, from Admin → Adoption. | Planwise admin | All |
| Activity log CSV and Excel | See section 17. | Planwise admin | All |
| CSV format | UTF-8 with a marker so Excel opens Nepali text correctly. Cells that begin like a spreadsheet formula are made harmless. Every download is written in the audit trail. | – | All |

## 14. Automation rules

What it is for: let the project do one small thing by itself when a task is created or changes status.

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| When | "A task is created", or "A task changes status" (optionally: to a chosen status). | Project admin | All |
| Then | Notify a person, assign a person, or set the priority. | Project admin | All |
| Limits | Up to 20 rules per project. A rule can be switched off without deleting it. Rules run at the moment of the change; there are no timed rules. | Project admin | All |

## 15. Meetings and AI

What it is for: record a meeting, get written minutes and a list of proposed tasks, and get help drafting task descriptions. It is optional and off until a Planwise admin enters keys. It is the only part of Planwise that sends data to outside services. The full guide is [meetings.md](meetings.md).

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| Switch on | In Admin → Meetings and AI the admin chooses a speech-to-text service (Sarvam, OpenAI or Groq) and an AI writing service (Anthropic, OpenAI, Google, xAI or Sarvam), optionally names a model, and enters an API key for each. "Test" checks a key. "Remove key" switches the part off. | Planwise admin | All |
| Keys | Keys are stored encrypted and are never shown again; only the last four characters are displayed. The services bill the organisation directly. | Planwise admin | All |
| Who may use it | Planwise admins, and the people an admin marks with "Allow Meetings and AI" on the People page. They must also be a member (not view only) of the project. Everyone else sees neither the Meetings tab nor the AI buttons. | Planwise admin decides | All |
| Record a meeting | From a project's Meetings tab: record the microphone, or a browser tab together with the microphone, or upload a recording. The person names the meeting, chooses the language spoken (Nepali, Hindi, English, or mixed) and the language of the minutes (English or Nepali). | Allowed members | All |
| Consent | Recording starts only after the person ticks that everyone in the meeting knows it is being recorded and agrees. The tick is kept in the audit trail. | Allowed members | All |
| Reliable upload | The recording is sent in small parts while it runs. If the connection drops, Planwise keeps trying; nothing is lost while the tab stays open. | – | All |
| Minutes | A summary, decisions and the full text of what was said, shown as corrected by AI or as first heard. The minutes are marked "Written by AI". The recording can be played back while it is kept. | Allowed members | All |
| Proposed tasks | Up to 40 proposed tasks per meeting, each with title, description, owner, due date, task list and priority. A person checks each one, changes what is wrong, then creates it or drops it. Nothing becomes a task by itself; a task is created in the name of the person who accepts it. | Allowed members | All |
| Failures | A meeting that could not be processed says why and offers "Try again", which carries on from where it stopped. | Allowed members | All |
| Delete a meeting | Removes the recording, the text, the minutes and the proposals from the server. Tasks already created stay. | Allowed members | All |
| Draft with AI | On an item, writes a description from the title and what is already there. The person reads it and saves or cancels. | Allowed members | All |
| Suggest with AI | On an item, proposes sub-tasks to add. | Allowed members | All |
| Limits | A meeting can be up to 3 hours and an uploaded file up to 600 MB. Audio per month: 40 hours by default (0 to 2,000; 0 means no limit). AI drafts per person per day: 30 by default (0 to 500). Recordings are kept 14 days by default (0 to 90), then deleted; minutes and text stay. An unfinished recording is removed after 7 days. | Planwise admin sets the last three | All |
| Usage | The admin page shows this month's minutes of audio, calls to outside services and tokens sent and received, to compare with the services' invoices. | Planwise admin | All |
| What leaves the server | The recording goes to the speech-to-text service. The text of the meeting, with the names of the project's members and task lists, goes to the AI service. For a draft, the item's title and description go to the AI service. Nothing else is sent, and nothing is sent while the feature is off. | – | All |
| Recordings and backups | Recordings are never part of the backups. | – | All |
| Needs HTTPS | Browsers allow recording only on HTTPS. In plain HTTP mode (section 20) meetings can be uploaded but not recorded. | – | All |

Not built: telling speakers apart, live captions, video, joining an online meeting by itself, creating tasks without a person's approval.

## 16. The help desk

Editions 2 and 3 only. What it is for: colleagues and customers ask a team for help in one place, and the team answers on time and can show it. A ticket is an ordinary item in a project, so everything in sections 7 to 14 applies to it: assignee, status, comments, files, time, history, board, reports. The guides are [ticketing.md](ticketing.md) and [support-operations.md](support-operations.md).

### What the client asked for, and where it is met

| Ask | Where it is met |
|---|---|
| See which tickets came from which client, how many are open and closed, and their status | Clients, the Support overview, the queue's client filter |
| The portal sits in the same platform as the other work | Tickets are items in the same application: one sign-in, one database |
| Notify senior people, set up through access settings | Escalation contacts per desk |
| An SLA per level (L1, L2, L3); tickets that cross it show in a report | Support levels and the SLA report |
| Staff log the hours they spend on each ticket | Time logging on the ticket, including a quick "Log time" in the ticket panel |
| Time elapsed and hours worked on each ticket | "Open for" and "Time logged" on every ticket |
| A timesheet: time per employee, per client, per date | The support time report |
| Daily hours on implementation projects against support, by client | The support time report, with a break-down by client for each day |

### The help portal (for requesters)

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| Who can use it | Everyone with a Planwise sign-in. Staff reach it from "Help portal" in the menu. A requester account sees only the portal and lands there after signing in. | Everyone | 2, 3 |
| Get help | The portal lists every desk that takes requests, with its introduction and its request types (name and a line of explanation). | Everyone | 2, 3 |
| Raise a request | Choose a request type, read its guidance, write a summary (up to 200 characters) and details (Markdown), attach files (the same types as in section 7; see the size note under "Other limits to know" in section 24). A half-written request is kept as a draft in the browser. | Everyone | 2, 3 |
| My tickets | The person's own requests, newest activity first, in three tabs: Open, Resolved, All. Each shows whether it is "With the support team" or "Waiting for your reply". | Everyone | 2, 3 |
| Follow a request | The ticket page shows the request, its status, who handles it, when it was raised and last updated, and the conversation. Team members' replies appear; internal notes never do. | The person who raised it | 2, 3 |
| Reply | Write a reply with attachments. A reply to a resolved request opens it again. | The person who raised it | 2, 3 |
| Mark as resolved | The requester can close their own request. | The person who raised it | 2, 3 |
| Rate | After a request is resolved the requester gives 1 to 5 stars and an optional comment (up to 1,000 characters), and can change the rating later. Agents see it in the ticket panel as "Satisfaction". | The person who raised it | 2, 3 |
| Notifications | The portal has its own bell and Notifications page: replies from the team and changes of status. Email follows the person's choice. | Everyone | 2, 3 |
| Your settings in the portal | A requester chooses whether updates are also emailed and changes their password. | Requesters | 3 |
| Privacy | A person sees only the tickets they raised. A requester account cannot open any project, search or report; the server refuses those requests. | – | 2, 3 |

### Service desks, request types and the queue (for the team)

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| Turn a project into a service desk | Project Settings → Service desk: "Take requests through the help portal". The desk appears in the portal once it has at least one active request type. Turning it off hides the desk; existing tickets stay and requesters can still follow them. | Project admin | 2, 3 |
| Portal introduction | A text in Markdown (up to 5,000 characters) shown above the desk's request types. | Project admin | 2, 3 |
| Request types | Each has a name (up to 80 characters), a short description (up to 500), guidance shown on the form (up to 2,000), the priority and support level a new ticket starts with, who gets new tickets (a person, or nobody: the queue), and optional targets in hours for first response and resolution. A request type can be deactivated and brought back. | Project admin | 2, 3 |
| Queue tab | The desk's tickets, most urgent first, in six views with counts: All open, Unassigned, Assigned to me, SLA breached, Waiting on requester, Resolved. Filters: request type, client (or no client), level. Each row shows the request, requester and client, level, assignee, status, who the ticket is waiting on, and both SLA targets with time left or overdue. The queue refreshes every minute. | Project members | 2, 3 |
| Ticket panel | On a ticket's item page: requester and their email, request type, client, level, first response and resolution targets, "Open for" (hours since it was raised), time logged, the rating, and a quick "Log time" form. | Project members | 2, 3 |
| Reply to requester | A comment marked "Reply to requester" is shown in the portal and notifies the requester. The first such reply meets the first response target. | Members | 2, 3 |
| Internal notes | A comment marked "Internal note" is seen only by the project's members. It never appears in the portal, the requester's notifications, the activity log, reports, exports or AI drafts. | Members | 2, 3 |
| Waiting on | A ticket is waiting on the team after the requester writes, and on the requester after the team replies. | – | 2, 3 |
| Status updates | When a ticket moves to another status category (for example to Done), the requester is notified. | – | 2, 3 |

### SLA, support levels and escalation

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| Two targets | First response and resolution, each a number of hours (1 to 8,760) counted from the moment the ticket was raised. | Project admin | 2, 3 |
| Calendar hours | Targets count every hour of every day. There are no working-hours calendars or holidays. | – | 2, 3 |
| Support levels | Every ticket has a level: L1, L2 or L3. A desk can set its own target hours per level. A level's hours, when set, take the place of the request type's hours. Changing a ticket's level works out its unmet targets again. | Project admin sets hours; members change a ticket's level | 2, 3 |
| SLA states | Each target shows On track, At risk (a quarter of the time or less is left), Breached, Met or Met late, with its due time. | Project members | 2, 3 |
| Escalation contacts | Senior people chosen per desk from its members. They are told when a ticket misses a target, together with the assignee (or the project admins when nobody is assigned). | Project admin | 2, 3 |
| SLA alerts | Every hour Planwise checks for missed targets and sends each person one notification per ticket and target. | – | 2, 3 |

### Clients and support reports

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| Clients | A client is a company the team supports. Add, rename and deactivate clients under Admin → Clients (name up to 120 characters, no duplicates). The page shows each client's people, projects and open tickets. A deactivated client is no longer offered in pickers; existing links stay. | Planwise admin | 2, 3 |
| Link to a client | A person (on invite or on the People page), a project (in its settings) and a ticket can each belong to one client. A new ticket takes its requester's client, or else the desk project's client. An agent can change a ticket's client. | Planwise admin, project admin, members | 2, 3 |
| Support overview | Support page, first tab: tickets open, closed and with a missed target; tickets by client with a break-down by level; by status; by desk. A date filter on when tickets were raised. Choosing a client shows its open tickets. | Staff, for the desks they can see | 2, 3 |
| SLA report | Every first response and resolution target that was met late, or is past due and not met, most overdue first within each level: ticket, desk, client, level, target, state, due and met times, and how long overdue. Filters: level, client, desk, due dates. | Staff, for the desks they can see | 2, 3 |
| Time report | Hours by person and day, split into Support (time on tickets) and Implementation (time on other items), with totals and, for each day, a break-down by client. Filters: period (up to 92 days), person, client. | Planwise admins see everyone; others see their own time | 2, 3 |

Not included in the help desk: creating tickets from incoming email, a public portal without an account, canned replies, a knowledge base, merging tickets, working-hours SLA calendars. See section 24.

## 17. Administration

What it is for: a Planwise admin manages who has access and sees whether the server is healthy. All of it is under Admin in the menu.

| Feature | What a person can do, and the limits | Who | Ed. |
|---|---|---|---|
| People | Everyone with an account: name, email, last sign-in, number of projects, and badges for Admin, Deactivated and Sign-in locked. Row actions: Make admin or Remove admin, Deactivate or Reactivate, Password reset link, Clear sign-in lock, Allow or Remove Meetings and AI. An admin cannot remove their own admin rights or deactivate themselves. | Planwise admin | All |
| People, help desk additions | A client column, the "Change client" action and a "Portal only" badge for requester accounts. | Planwise admin | 2, 3 |
| Invites not yet accepted | The pending invites (up to 200), with a mark for expired ones, and a way to cancel each. | Planwise admin | All |
| Teams | Create, change and delete teams (section 6). | Planwise admin | All |
| Clients | Section 16. | Planwise admin | 2, 3 |
| Meetings and AI | Section 15. | Planwise admin | All |
| Adoption | For each project: how many members changed something in the last 7 days, and items created and finished in each of the last 4 weeks. Counts of use cases in the feedback project that work and that are still open, and of open "Something's missing" requests. Nothing here leaves the server. | Planwise admin | All |
| Status | Five checks, refreshed every minute, each saying what to do when it needs attention: Backups (warns when the last verified backup is older than 26 hours), Background worker, Disk space (warns at 80 % used), Email, HTTPS certificate (warns 14 days before it expires). A button sends a test email to the admin. | Planwise admin | All |
| Status banner and alert | When a check needs attention, every admin sees a banner on every page and gets a notification, checked hourly. | Planwise admin | All |
| Activity log | Who did what, newest first: item changes, status moves, comments, files, time entries and admin actions. Filters: person, project, from and to dates. The page shows up to 500 rows. | Planwise admin | All |
| Activity log downloads | "Download CSV" and "Download Excel" with the same filters, up to 50,000 rows. | Planwise admin | All |
| Audit trail | The latest 200 security-relevant actions: invites, role changes, deactivations, resets, exports, setting changes. | Planwise admin | All |
| Export everything | Every item in every project as one CSV file. | Planwise admin | All |

## 18. The interface

What it is for: the same features in all editions, presented in two ways. Editions 1 and 2 have the standard interface. Edition 3 has a rebuilt interface on a shared component library (shadcn/ui).

### In every edition

| Feature | What a person gets | Ed. |
|---|---|---|
| Runs in a browser | Nothing to install. Works in current desktop and phone browsers. | All |
| Side menu | Home, My work, Projects, Search, Timesheet, Calendar, Reports and (for admins) Admin, and a list of the person's projects. The help desk editions add Support and Help portal. On a phone the menu opens from a Menu button. | All |
| Top bar | Quick search, Create, the bell, calendar alerts and the account menu (Your settings, Sign out). | All |
| Keyboard shortcut | The C key opens Create. It is ignored while the person types in a field. | All |
| Dark mode | Follows the device's light or dark setting. There is no switch in Planwise. Printing is always light. | All |
| Drafts | Unsent text is kept in the browser (section 7). | All |
| Plain words | The interface uses everyday language, and errors say what to do next. An error carries a reference that the operator can find in the logs. | All |
| Dates and times | Shown in the server's time zone and in one format (for example 12 Dec 2026). | All |
| "Planwise was updated" | After an upgrade, a banner asks the person to reload; unsaved text is kept. | All |
| Restart page | While the server restarts, a page says so instead of a browser error. | All |

### What edition 3 changes for the user

| Feature | Standard interface (editions 1 and 2) | Rebuilt interface (edition 3) |
|---|---|---|
| Side menu | One flat list of places | Grouped: Time and reports, Help desk, Administration, and "Your projects" (up to 8, then a link to all) |
| Menu on a wide screen | Always open | Folds to a strip of icons with the Menu button or Ctrl+B (Cmd+B on a Mac); the choice is remembered |
| Menu on a phone or tablet | A panel that opens under the top bar | A sheet that slides in, below 1,024 pixels of width |
| Answer to an action | The page shows the result; there are no toasts | A short toast for each save, add, delete or copy (for example "Comment saved."); errors stay next to the field |
| Before deleting | Differs by page: a question in the page, the browser's own prompt, or none | The same confirmation dialog across the application: it names the thing, says what will happen and repeats the verb on its button |
| While loading | A "Loading…" line | Grey shapes of what is coming, so the page does not jump |
| Item page on a phone | All details are always shown | The four main details first, the rest behind "Show all details" |
| Help portal (edition 2 against 3) | Lists of request types and tickets | Request types as cards, a guided request form, clearer ticket states, and a Your settings page |

Edition 3 also has, throughout:

* a breadcrumb and a "View only" badge at the top of each project, and a tab bar that scrolls sideways on a phone;
* one menu of actions at the end of each table row (People, Clients, request types and others);
* wide tables that scroll inside their own frame, so a page never scrolls sideways on a phone (checked at widths of 390 and 360 pixels);
* dialogs that are nearly as wide as a phone's screen and scroll inside;
* empty states that say what is missing, what to do and who can help;
* dialogs, menus, selects, tabs and popovers that work with Tab, Enter, Space, the arrow keys and Escape;
* touch targets at least 36 pixels high, 44 pixels in the side menu;
* a rule for developers ([UI.md](../web/UI.md)) so that new pages look and behave the same.

## 19. Security and privacy

| Area | What Planwise does | Ed. |
|---|---|---|
| Where data lives | Everything is stored on the organisation's own server. No analytics, tracking or usage reports are sent anywhere. Fonts and scripts are served from the server itself. | All |
| Outside services | None by default. Optional: an SMTP server for email, Let's Encrypt for a certificate, GitHub for off-site backups, and the speech and AI services of Meetings and AI. Each is used only when the operator or an admin sets it up. | All |
| Passwords | Stored only as argon2id hashes. Reset and invite links are stored only as hashes and work once. | All |
| Sessions | The session cookie cannot be read by scripts, is sent only to Planwise and (on HTTPS) only over HTTPS. Sessions end after 30 minutes idle and 8 hours in total. Deactivating a person ends their sessions at once; changing a password ends the person's sessions on other devices; a password reset ends them all. | All |
| Forged requests | Every change needs a token tied to the session and must come from Planwise's own address. | All |
| Access rules | One table on the server lists every action and the role it needs. Every request is checked against it. Non-members are told the project does not exist. | All |
| Brute force | Account lockout, a limit per network address, a limit on changes per person and on reset emails (section 5). | All |
| Uploads | Only the listed file types, checked by content; a size limit; a daily limit per person; files are always served as downloads from a restricted context. | All |
| Markdown | Raw HTML is not allowed. Rendered text is cleaned against a short list of allowed elements. | All |
| Browser protections | HTTPS with strict transport security, a content security policy with a fresh nonce per page, no framing by other sites, no content-type guessing, a referrer policy, a permissions policy, and a "do not index" instruction for search engines. | All |
| Audit trail | Invites, role changes, deactivations, resets, exports and setting changes are recorded with who and when. | All |
| Email content | Emails carry the item's key, title and a link, never descriptions or comments. | All |
| Backups | Encrypted before they leave the server, with keys only the key holders have (section 20). | All |
| Containers | Every service runs without root rights, with all extra privileges dropped; the application containers have read-only file systems. Memory limits are set for each. | All |
| Internal notes | Never shown to requesters, in any place (section 16). | 2, 3 |
| Plain HTTP mode | Available for a trusted network only. Passwords then cross the network unencrypted. | All |

## 20. Operations

What it is for: one person can install Planwise, keep it backed up and upgrade it. The full guide is [ops.md](ops.md).

### Install and settings

| Feature | What the operator does or gets | Ed. |
|---|---|---|
| Requirements | One Linux server (amd64) with 2 vCPU, 4 GB of memory, 2 GB of swap and 20 GB or more of disk; Docker 20.10.10 or later with Compose 2.7 or later. | All |
| Install | `scripts/init-env.sh` writes the settings file with generated secrets; `scripts/preflight.sh` checks the server; `docker compose up -d --wait` starts everything; `invite-admin` prints the first admin's link. | All |
| Services | Web server and TLS (Caddy), web application, API, background worker, database migration step, PostgreSQL, Valkey (sessions and limits), backup. | All |
| HTTPS with Planwise's own certificate authority | `CADDY_TLS=internal`, the default. Needs no public DNS name. Each device trusts the root certificate once from the `/trust` page. | All |
| HTTPS with Let's Encrypt | `CADDY_TLS=` an email address. Needs a public DNS name. | All |
| HTTPS with the organisation's own certificate | `CADDY_TLS=` the paths of a certificate and key placed in `./certs`. | All |
| Plain HTTP | `CADDY_TLS=off` and a port in `PLANWISE_HTTP_PORT`. For trusted networks only: passwords are not encrypted, and browsers block meeting recording and the Copy link button. | All |
| Settings | Site name (`PLANWISE_DOMAIN`), time zone (`PLANWISE_TZ`, Asia/Kathmandu by default), ports, email (`SMTP_*`), an outgoing proxy (`HTTPS_PROXY`), backup time and keys, network range. | All |
| Email | Optional. Without it Planwise sends no email and admins pass on invite and reset links themselves. STARTTLS, TLS or no encryption. | All |

### Backup and restore

| Feature | What the operator does or gets | Ed. |
|---|---|---|
| Nightly backup | At `BACKUP_TIME` (02:00 by default): a database dump and the attachments (a full set on the first of each month). | All |
| Verified | Each night's dump is restored into a scratch database and its row counts are compared before the backup counts as good. | All |
| Encrypted | With `age`, to the public keys of the key holders and an offline key. Backups are refused until at least one key is set. | All |
| Off-site copy | Optional upload to a private GitHub repository as a release. Kept: 7 daily and 4 weekly copies off-site, the last 2 on the server. | All |
| Second copy | An optional workflow mirrors the backups into a second repository (kept 120 days), and another raises an alarm when the newest backup is older than 26 hours. | All |
| Not in backups | Meeting recordings. | All |
| Restore | `scripts/restore.sh` restores from a release or a local file with a key holder's key. `scripts/test-backup-roundtrip.sh` rehearses a backup and restore. | All |
| Backup commands | `planwise-backup list`, `run` and `healthcheck` inside the backup container. | All |

### Upgrades, health and logs

| Feature | What the operator does or gets | Ed. |
|---|---|---|
| Upgrade | `scripts/upgrade.sh <version>`: checks the server, requires a backup newer than 26 hours, takes a safety dump (the last 3 are kept), runs the database migrations and starts the new version. If a step fails, the old version keeps running. | All |
| Migrations | Database changes are additive, so the previous version still works on the new schema. Going back means upgrading to the previous version. | All |
| Health | `GET /api/v1/health` answers 200 or 503. The sign-in page shows a status line. Admins have the Status page (section 17). | All |
| Background worker | Sends email, creates due-soon reminders (07:00), the daily summary (08:00), calendar reminders (every 5 minutes), hourly status and SLA alerts, and cleans up at night: expired sessions, invites and resets, unattached uploads, old recordings, job history older than 90 days. A failed job is tried again up to 3 times. | All |
| Logs | Each service writes structured logs, kept to 5 files of 20 MB. Every request has an id, shown to the person as "Reference" on an error. | All |
| Request size | The web server accepts 1 MB per request, and 26 MB for file uploads inside a project (a 25 MB file plus overhead). | All |
| Memory check | `scripts/check-memory.sh` compares the services' memory with their limits. | All |

### Command line, demo and test data

| Command | What it does | Ed. |
|---|---|---|
| `invite-admin EMAIL` | Prints an invite link for an admin and creates the feedback project. | All |
| `create-user EMAIL NAME [--admin]` | Creates an account with a password taken from the environment. | All |
| `create-user … --requester` | Creates a portal-only account. | 2, 3 |
| `seed-demo` | Demo people (one admin, six staff), project groups, teams, six projects including a flagship "Mobile app launch" with phases, task lists, sub-tasks, links, time entries, pages and a meeting; items in English, Nepali and Nepali in Latin letters. Refused in production. | All |
| `seed-demo`, help desk part | Also a service desk on the Operations project with three request types, two portal-only requesters, three clients, tickets at different SLA states, an escalation contact and time on tickets. | 2, 3 |
| `seed-e2e`, `seed-load [people]` | Accounts for the end-to-end tests and the load test. Development only. | All |
| `scripts/demo-reset.sh --yes` | Empties the database and loads the demo again. | All |
| `scripts/e2e.sh`, `scripts/load-test.sh`, `scripts/web-check.sh` | Run the browser tests, the load test and the web application's checks. | All |

## 21. Capacity

| Topic | What applies | Ed. |
|---|---|---|
| As shipped | Sized for 20 to 30 people on one server with 2 vCPU and 4 GB of memory. | All |
| 100 to 200 people | [scaling.md](scaling.md) gives the settings to change, what to watch and how to check a server with the load test. Its recommendations cover both the Python and the .NET backend. The measured response times and resource figures are in that guide. | 3 |
| Recommended server | 100 people: 4 vCPU and 8 GB of memory, 100 GB or more of disk. 200 people: 4 vCPU and 16 GB, 200 GB or more of disk. | 3 |
| Recommended settings | More memory for PostgreSQL (2 GB for 100 people, 4 GB for 200) and the API (1.5 GB, 2 GB), larger database buffers and connection limits, a larger connection pool, and for 200 people 4 API processes on the Python backend. They go in an override file, `compose.scale.yml`, so that upgrades do not overwrite them. | 3 |
| Many people behind one office address | Ordinary requests are not limited per address. Limits that count per person are not affected by a shared address. | All |
| Load test | `scripts/load-test.sh` drives the stack with simulated people. In editions 1 and 2 it runs 30 people for 60 seconds; in edition 3 it models a working day with a chosen number of people (`LOAD_USERS`) and a mix of reading, writing and help desk work. | All |
| One server | Planwise runs on a single server with no standby and no clustering. Protection against the loss of the server is the nightly backup and a rehearsed restore. | All |

## 22. Integrations and API

| Integration | What it is | Ed. |
|---|---|---|
| REST API | Everything the web application does goes through a JSON API under `/api/v1`, with one error format. It uses the same session sign-in as the browser; there are no API keys or tokens for other programs. | All |
| API description | An OpenAPI description (`/api/v1/openapi.json`) is served in development mode only, not in production. The Python backend also serves interactive pages at `/api/v1/docs` in that mode. | All |
| Email out | Any SMTP server. Planwise does not read incoming email. | All |
| Speech-to-text services | Sarvam, OpenAI or Groq, for Meetings and AI only. | All |
| AI writing services | Anthropic, OpenAI, Google, xAI or Sarvam, for Meetings and AI only. The service addresses are fixed; an admin cannot enter another address. | All |
| Outgoing proxy | `HTTPS_PROXY` for servers that reach the internet through a proxy. | All |
| GitHub | Optional, for off-site backups. | All |
| Let's Encrypt | Optional, for the HTTPS certificate. | All |
| Files in and out | CSV downloads of items and reports, Excel and CSV downloads of the activity log, printing to PDF through the browser. There is no import. | All |

## 23. Languages and accessibility

| Feature | What applies | Ed. |
|---|---|---|
| Interface language | English only. | All |
| Content in Nepali | Titles, descriptions, comments, pages and file names can be written in Nepali (Devanagari) or any other language. A Devanagari font is served by Planwise itself, so text looks right on every device. | All |
| Nepali in search | Section 11. | All |
| Nepali in exports | CSV files open in Excel with Nepali text intact. | All |
| Nepali in meetings | Speech in Nepali, Hindi, English or a mix; minutes in English or Nepali (section 15). | All |
| Keyboard | Every function can be reached with the keyboard, including moving cards on the board. A "Skip to content" link starts each page. The focus position is always visible. | All |
| Screen readers | Icons that carry meaning have names, and loading states are announced. In edition 3 every table also has a caption that says what it lists. | All |
| Colour | Colour is never the only sign: a status has words, an error has text. | All |
| Phones | Pages are laid out for phone screens; the board's "Move to…" menu replaces dragging where dragging is awkward. Edition 3 improves phone layouts further (section 18). | All |
| Time zone | One time zone for the whole server, set by the operator. | All |

## 24. Known limits and what is not included

Each line was checked against the code of the three editions.

| Not included | What Planwise does instead |
|---|---|
| Single sign-on (SAML, OpenID Connect), sign-in with Google or Microsoft, LDAP or Active Directory | Email and password accounts created by invite |
| Two-step verification | Account lockout, short sessions, strong password hashing |
| Public sign-up | Invites from a Planwise admin |
| A public help portal without an account | Every requester has an account, created by an admin's invite or the `create-user --requester` command |
| Tickets from incoming email, replies by email | Requests and replies are written in the portal; email only announces them |
| Working-hours calendars and holidays for SLA | Targets in calendar hours |
| Canned replies, a knowledge base, merging tickets, chat | – |
| A mobile app | The web application on a phone browser |
| Offline use | – |
| A second server on standby, clustering, more than one server | One server, verified nightly backups, a scripted restore |
| Import from Jira, Zoho or CSV | – |
| Webhooks, API keys or tokens for other programs, chat integrations | The REST API with a signed-in session |
| Live updates pushed to the browser | The board checks every 20 seconds; the bell, My work and the queue every minute |
| A translated interface | English interface; content in any language |
| A per-person time zone | One time zone for the server |
| A PDF generator | The browser's "Save as PDF" from print layouts |
| Charts to design, custom report builder | Three fixed reports, the dashboards, CSV downloads |
| Custom roles or per-field permissions | Four fixed roles and the requester account type |
| Custom item types | Task, Bug, Story, Epic |
| Sub-tasks under sub-tasks, epics under epics | One level of each |
| Dependencies between projects, other link kinds | "Waits for" links inside one project |
| Dragging bars on the Gantt chart, critical path, baselines | A read-only chart; dates are set on the item |
| Repeating calendar events | Repeating tasks |
| Timed automation rules, rules with several steps | One action per rule, run when a task is created or changes status |
| Folders, file versions, editing office files in the browser | Files attached to items, listed on the Documents tab |
| Search inside comments and files | Search in keys, titles and descriptions |
| Search across scripts (Nepali typed in Latin letters finding Devanagari) | Each script is searched as typed |
| Invoicing, rates, budgets in money | Billable and non-billable hours |
| Resource planning, workload charts | Open items by person, hours by person, and the calendar's mark for too much due on one day |
| A switch for dark mode | Follows the device |
| Speaker names in minutes, live captions, video, joining online meetings | Section 15 |
| A measured guarantee above 30 people in editions 1 and 2 | Edition 3's scaling guide |

Other limits to know:

* An item belongs to one project and cannot be moved to another.
* A project's key cannot be changed.
* The search page shows the 50 best matches and has no further pages.
* The Tasks tab and the Gantt chart show the first 500 tasks of a project.
* The activity log page shows 500 rows; the downloads hold up to 50,000.
* Meeting recordings are not in the backups, by design.
* In plain HTTP mode there is no meeting recording and no Copy link button.
* Files attached through the help portal: the application accepts up to 25 MB, but the web server's shipped settings allow the larger request size only for uploads inside a project, so a file sent from the portal is limited to 1 MB until that setting is changed (`deploy/caddy/common.caddy`).

## 25. Glossary

| Word | Meaning |
|---|---|
| Item | A task, bug, story or epic. Every item has a key such as `MKT-12`. |
| Key | The short code of a project (`MKT`) and, with a number, of an item (`MKT-12`). |
| Epic | A big goal that groups other items. |
| Sub-task | A step of a task. |
| Phase | A stage of a project with its own dates and owner. |
| Task list | A group of related tasks, usually inside a phase. |
| Sprint | A fixed period in which a team plans to finish a chosen set of items. |
| Backlog | Items that are in no sprint. |
| Status category | To do, In progress or Done. Every status of a project belongs to one. |
| Planwise admin | A person who administers the whole server and every project. |
| Project admin | A person who administers one project. |
| Member | A person who works in a project. |
| View only | A person who can read a project and change nothing. |
| Staff account | An ordinary account that can be a member of projects. |
| Requester | A person who raises a request in the help portal. A "portal only" account is a requester who can use nothing else. |
| Help portal | The pages where requests are raised and followed (`/portal`). |
| Service desk (desk) | A project that takes requests through the help portal. |
| Request type | A kind of request offered by a desk, such as "IT problem". |
| Ticket | A request raised through the portal. It is an item in the desk's project. |
| Queue | The list of a desk's tickets, most urgent first. |
| Agent | A member of a desk's project who answers tickets. |
| Internal note | A comment on a ticket that only the project's members see. |
| SLA | The promise to respond to and resolve a ticket within a number of hours. |
| First response | The team's first reply to the requester. |
| Resolution | The ticket reaching a Done status. |
| Breached | A target whose time has passed without being met. |
| Support level | L1, L2 or L3: how specialised the help is that a ticket needs. Each level can have its own SLA hours. |
| Escalation contact | A senior person told when a ticket misses a target. |
| Client | A company the team supports. People, projects and tickets can be linked to one. |
| Billable | Time that can be charged to a client. |
| Approval | A project admin's confirmation of logged time. |
| Digest (daily summary) | One email a day with the person's notifications. |
| Markdown | A simple way to format text with signs such as `**bold**` and `- list`. |
| Operator | The person who installs and runs the Planwise server. |
| Edition | One of the three packages in section 3. |
