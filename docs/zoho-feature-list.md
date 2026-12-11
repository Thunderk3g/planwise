# Zoho Projects demo: feature list

Source: the owner's notes on a 62-minute Zoho Projects demo, copied on 2026-12-03. Each row is one feature and what it does in Zoho. Rows marked (New) belong to Zoho's "Infinity" release. This file is the input list for the Planwise demo build; it is not a commitment to build every row.

| # | Area | Feature | What it does in Zoho |
|---|---|---|---|
| 1 | Home | Home dashboard | Summary across all projects: open/closed tasks, projects by owner and by group, completed projects |
| 2 | Projects | Project list views | Active, templates, groups and public projects; list grouped by project group; ID, % complete, task and phase counts |
| 3 | Projects | Project templates | Save any project (users, tasks, documents) as a template; reuse when creating a project |
| 4 | Projects | Template gallery | Prebuilt templates by industry (software/IT, construction, pharma, marketing) creating a full structure in under a minute |
| 5 | Projects | New project form | Title, owner, start and end dates, description, tags, business hours, task layout |
| 6 | Projects | Strict project | Tasks cannot be scheduled outside the project start/end dates |
| 7 | Projects | Project groups | Classify projects by client, region or department; filter and view by group |
| 8 | Projects | Tags | Labels on projects and tasks for search and filtering |
| 9 | Projects | Budget tracking | Currency, budget type (by project, milestone, task or user), billing method (staff hours), allocation % |
| 10 | Projects | Roll-up | Sub-task hours, dates and % complete roll up to task, phase and project; average for % complete; cannot be turned off |
| 11 | Projects | Module toggles per project | Switch tabs on or off per project (e.g. hide expenses, finance, bugs) |
| 12 | Projects | Project access | Private (members only) or public (other portal users read-only) |
| 13 | Users | Invite by email | Invite portal users with a role and profile; default or custom invite email |
| 14 | Users | Roles and custom profiles | Default manager, employee, contractor, admin; custom profiles with per-module permissions |
| 15 | Users | Client users | External users who see limited items and progress; billed as a licence |
| 16 | Users | Teams | Group users by department (dev, sales, customer success) and add a whole team to a project |
| 17 | Users | Resources | Track equipment, materials and tools as assignable resources |
| 18 | Work items | Hierarchy | Project, phase (milestone), task list, task, sub-task |
| 19 | Work items | Renamable modules | Rename "Phases" to deliverables, sprints, versions, targets |
| 20 | Work items | Phases | Name, owner, dates, internal/external flag (hide from clients) |
| 21 | Work items | Task lists | Group tasks inside a phase (e.g. "Month 1") |
| 22 | Work items | Task form | Description with rich text, attachments, multiple assignees, dates, priority, tags, custom fields |
| 23 | Work items | AI description | Generate the task description with AI |
| 24 | Work items | File attachments | Upload from desktop, Google Drive or WorkDrive |
| 25 | Work items | Custom fields and layouts | Every form (project, phase, task) can be customised with your own fields |
| 26 | Work items | Work hours per day | Planned hours per assignee per day, can vary day to day |
| 27 | Work items | Over-allocation warning | Calendar flags a user with too many tasks on the same date |
| 28 | Work items | Followers and notifications | Notify other users on task updates; custom email template |
| 29 | Work items | Reminders | Daily, on, before or after the due date |
| 30 | Work items | Recurring tasks | Repeat daily/weekly/monthly, every N periods, end after N times |
| 31 | Work items | Dependencies | Set task order (finish before start) from the Gantt |
| 32 | Data | Import | Import tasks from MPP, XLS/XLSX, JSON, CSV with a sample file |
| 33 | Data | Export | Export any list to XLS or CSV, choose columns and filters |
| 34 | Data | Scheduled export | Auto-send a report weekly to chosen people, with holiday handling |
| 35 | Views | List view | Sortable list with grouping, filters, column choice |
| 36 | Views | Gantt chart | Timeline with dependencies; day/week/month/quarter zoom; colour-coded bars (New) |
| 37 | Views | Kanban board | Drag cards to change status or assignee |
| 38 | Time | Time logs | Log actual hours per task; billable vs non-billable; cost per hour |
| 39 | Time | Weekly timesheet | Enter a whole week of time in one page; import time logs |
| 40 | Time | Timesheet approval | Approvals area in the sidebar ("My Approvals") |
| 41 | Collaboration | Pages (wiki) | Project articles; export as PDF or document |
| 42 | Collaboration | Forums | Discussions, Q&A, sticky posts, announcements |
| 43 | Collaboration | Comments | Comments on tasks and custom records |
| 44 | Collaboration | Activity stream | Per-record history of who changed what; acts as a mini audit log |
| 45 | Collaboration | Documents | Project document store |
| 46 | Tracking | Bug tracking | Separate bug module per project |
| 47 | Tracking | Project dashboard | Progress card per project for leadership |
| 48 | Custom modules | Custom modules (New) | Build your own record types (risk register, OKRs, change orders, hardware assets, legal cases) with sections and field types |
| 49 | Custom modules | Custom status lifecycle (New) | Define your own statuses per module |
| 50 | Custom modules | Linked records (New) | Link a custom record to tasks; shows as a related list on the task |
| 51 | Custom modules | Module gallery (New) | Ready-made modules: risk, programmes, strategies, OKRs |
| 52 | Custom modules | Module permissions (New) | Who can view or edit each custom module, including client profiles |
| 53 | Automation | Workflow rules (New) | Trigger on record create/update; criteria; send email alert, notify, update fields |
| 54 | Automation | Email templates and alerts | Central place for templates and alert rules |
| 55 | Reports | Custom dashboards (New) | Widget gallery; drag to arrange; choose X/Y axis, grouping, chart type; KPI tiles; embed external charts; share |
| 56 | Reports | Custom reports (New) | Build reports without an analytics add-on, also on custom modules |
| 57 | AI | Natural-language search (New) | "Show my tasks" style search |
| 58 | AI | Report insights (New) | AI summary of what a report or project shows, for people joining late |
| 59 | AI | Translation (New) | Translate content into 70 languages |
| 60 | AI | Description summary (New) | Summarise long descriptions; draft comments |
| 61 | AI | Sub-task suggestions (New) | Suggests sub-tasks for a task; add with one click |
| 62 | AI | Ask Zia (New) | Chat that lists your items and lets you change them, e.g. status, without leaving the chat |
| 63 | Admin | Per-user licensing | Each portal and client user needs a paid licence |
| 64 | Admin | Portal settings | Org-level configuration, business hours, holidays, AI hub |

## The source's own data model sketch

Work items follow Project → Phase → Task list → Task → Sub-task. Sub-tasks are tasks with a `parent_task_id`, which keeps roll-up a recursive sum.

| Entity | Key fields |
|---|---|
| Team | id, name |
| Project | id, key, name, description, owner_id, group_id, start_date, end_date, is_strict, visibility (private/public), template_id, enabled_modules[] |
| Phase | id, project_id, name, owner_id, start_date, end_date, is_internal |
| TaskList | id, project_id, phase_id, name |
| Task | id, project_id, task_list_id, parent_task_id, title, description, status, priority, start_date, due_date, estimate_hours, percent_complete, tags[], recurrence_rule, custom_fields (JSON) |
| TaskAssignee / TaskDependency | task_id, user_id, planned_hours_per_day / predecessor_id, successor_id, type |
| TimeLog | id, task_id, user_id, date, hours, is_billable, note |
| Rule (workflow rules) | module, trigger, criteria JSON, actions JSON |
