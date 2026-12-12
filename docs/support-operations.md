# Support operations: clients, SLA levels, escalation and support reports

This builds on the ticketing portal ([`ticketing.md`](ticketing.md)). It covers what the support
operator asked for:

| Ask | Where it is met |
|---|---|
| See which tickets came from which client, how many are open and closed, and their status | Clients (1), Support overview (5), queue filters (3) |
| The portal sits in the same platform as the other work | Tickets are issues in the same app; one sign-in, one database |
| Notify senior people, set up through access settings | Escalation contacts per desk (4) |
| SLA per level (L1, L2, L3); tickets that cross it show in a report | Support levels (2), SLA report (6) |
| Staff log the hours they spend on each ticket | Time logs on the ticket's issue (existing `/issues/{issue_key}/time-logs`) |
| Time elapsed and man-hours on each ticket | `elapsed_hours` and `logged_hours` on every ticket (3) |
| Timesheet: time per employee, per client, per date | Time report (7) |
| Daily hours on implementation projects vs support, with a drill-down by client | Time report (7) |

The requester's side (seeing that the desk is working on a reply) is covered by the portal's
"waiting on" state and the reply notifications. The rest of that requirement had not been
described yet when these notes were written.

Every route below is under `/api/v1`. Responses use the API's usual snake_case JSON and error
format. Requesters (account_type `requester`) can reach none of the new routes. The schema is in
migration `0009_support_operations` (SQL file in the .NET build, the same DDL in Alembic revision
`0009` in the Python build). It follows `0008_ticketing_portal`; both come after Planwise's own
migrations `0001` to `0007`.

## 1. Clients

A client is a company the team supports. A requester, a project and a ticket can each belong to
one client.

* `GET /clients`: any staff member. Active clients for pickers: `[{id, name}]`, by name.
* `GET /admin/clients`: global admins. `[{id, name, is_active, user_count, project_count, open_tickets}]`, by name.
* `POST /admin/clients` `{name}` → 201 with the admin row. The name is trimmed, 1 to 120 characters, unique ignoring case (409 `conflict`). Audited as `client.created`.
* `PATCH /admin/clients/{client_id}` `{name?, is_active?}` → the admin row. Same name rules. Audited as `client.updated`.
* Users: `PATCH /admin/users/{user_id}` and `POST /admin/invites` accept `client_id` (uuid or null). An unknown client is a 422 on `client_id`. The admin users list, the invite rows and `/auth/me`'s `user` include `client: {id, name} | null`.
* Projects: `PATCH /projects/{key}` (project admin) accepts `client_id`. Every project output includes `client: {id, name} | null`.
* Ticket client: set when the ticket is raised, from the requester's client, else the desk project's client, else none. Agents can change it (3).

## 2. Support levels and SLA

Each ticket has a level: `L1`, `L2` or `L3`.

* A request type has `default_level` (default `L1`). It is accepted on create and update of request types, and returned in their output and in `GET /portal/desks`.
* Each desk can set SLA targets per level: `support_levels` rows of `{level, first_response_hours, resolution_hours}`. Hours are integers from 1 to 8760, or null.
* **Due times.** When a ticket is raised, each target comes from the level's hours when they are set, otherwise from the request type's hours, otherwise there is no target. The time counts from the ticket's `created_at`.
* When an agent changes a ticket's level, the due times are worked out again from `created_at`, with the same fallback. A target that is already met keeps its due time.
* Desk settings: `GET /projects/{key}/service-desk` adds:
  * `levels`: always three entries, L1 to L3, `{level, first_response_hours, resolution_hours}`, with nulls where nothing is set;
  * `escalation_contacts`: user briefs.
* `PATCH /projects/{key}/service-desk` also accepts `levels` (a list of those objects; each one given replaces that level's row) and `escalation_user_ids` (replaces the list).

## 3. Tickets: client, level, time

`TicketOut` (on `GET /issues/{issue_key}` as `ticket`, and in queue items) adds:

* `client: {id, name} | null`, `level`;
* `elapsed_hours`: hours from `created_at` to the issue's `resolved_at`, or to now if it is still open, to one decimal place;
* `logged_hours`: the sum of the issue's time logs, to two decimal places. Time that was rejected
  in the approval step is left out, as everywhere else in Planwise.

`PATCH /issues/{issue_key}/ticket` `{client_id?, level?}`: action `ticket.update` on the issue, member role or higher, write.

* Returns the new `TicketOut`.
* 404 when the issue is not a ticket.
* 422 on an unknown client or level.
* Changing the level works the due times out again (2).

The queue, `GET /projects/{key}/queue`, also accepts `client_id` (a uuid, or `none` for tickets with no client) and `level`. The portal's ticket output does not show logged hours.

## 4. Escalation contacts

A desk's escalation contacts are senior people who are told when a ticket misses a target.

* They are set in desk settings by a desk (project) admin, with `escalation_user_ids`.
* Each person must be a staff member of the project, or a global admin. Anyone else is a 422 on `escalation_user_ids`.

The hourly `sla_breach_alerts` task sends `sla_breached` to:

* the assignee, or every desk admin when there is no assignee;
* every escalation contact.

It is sent once per person, ticket and target (dedupe key `sla:{issue_id}:{target}`). The payload adds `level` and `client_name`. The bell text is `"{key} ({level}) missed its {target} target: {title}"`, where target reads "first response" or "resolution".

## 5. Support overview

`GET /support/overview?from=&to=`: any staff member. It covers tickets on every service desk the person can see (project member, or global admin). `from` and `to` are optional ISO dates that filter by the ticket's `created_at` date in the app's time zone.

```json
{
  "totals": {"open": 0, "closed": 0, "breached": 0},
  "by_client": [{"client": {"id": "…", "name": "…"} , "open": 0, "closed": 0, "breached": 0,
                 "by_level": {"L1": {"open": 0, "closed": 0, "breached": 0}, "L2": {…}, "L3": {…}}}],
  "by_status": [{"category": "todo", "name": "To Do", "count": 0}],
  "by_desk": [{"project": {"key": "IT", "name": "IT help"}, "open": 0, "closed": 0, "breached": 0}]
}
```

* `open` means the issue is not resolved (`resolved_at` is null). `closed` means it is resolved.
* `breached` counts tickets where at least one target was missed, or is past due and still unmet.
* `by_client` has one entry with `client: null` for tickets without a client, if there are any. It is sorted by open tickets, most first, then by name.
* `by_status` is grouped by status name and category.

`GET /support/desks` (action `support.desks`): any staff member. The service desks the person can see, `[{key, name}]` by name: live projects with the help portal on, and any project that has tickets. These are the desks of the overview's `by_desk`. The support pages use it for the desk picker and for links.

`GET /support/client-tickets?client_id=&limit=` (action `support.client_tickets`): any staff member. One client's open tickets on every desk the person can see, in one answer.

* `client_id` is required: a uuid, or `none` for tickets without a client.
* `limit` is per desk, 1 to 100, default 50.
* The response is `{desks: [{project: {key, name}, items: [{issue, ticket}], more}]}`. Desks come by name; a desk without an open ticket of the client is left out.
* `items` have the shape and the order of the desk's queue (`GET /projects/{key}/queue?view=open&client_id=`). `more` is true when the desk has more than `limit`.

## 6. SLA report

`GET /support/sla-report?level=&client_id=&project_key=&from=&to=&limit=&offset=`: any staff member, on the same desks as the overview.

* It lists every ticket target that crossed its SLA:
  * `missed`: met after its due time;
  * `breached`: past due and still unmet.
* Each item is `{issue: {key, title, status: {name, category}}, project: {key, name}, client, level, target, state, due_at, met_at, overdue_hours}`.
  * `target` is `first_response` or `resolution`.
  * `overdue_hours` is `met_at - due_at` for a missed target, or `now - due_at` for a breached one, to one decimal place.
* Items are sorted by level, then by how long they are overdue, most first (then by desk key, ticket number and target, so the order is fixed).
* The response is `{items, summary: {L1: n, L2: n, L3: n}, total}`.
  * `summary` and `total` count every target that matches the filters, not only the ones in `items`.
  * `items` is one page: at most `limit` targets (1 to 1000, default 500), starting at `offset` in that order (0 to 1000000, default 0). An `offset` at or past `total` gives an empty `items`. A value outside these ranges is a 422 on that parameter.
  * There is more to fetch while `offset` plus the number of items received is less than `total`.
* `from` and `to` filter by `due_at` date, in the app's time zone.
* The tickets are found, filtered, counted, sorted and cut to the page in the database; the overview is counted there too (one row per desk, client, level and status).

## 7. Time report

`GET /support/time-report?from=&to=&user_id=&client_id=&include_rows=` (action `support.time_report`)

This is the support team's report. It used to be at `GET /reports/time`; that address now belongs
to the Reports area's "time by person" report (`reports.time`, with `start_date`, `end_date`,
`project` and `person`), so this one moved under `/support`.

* `from` and `to` are required ISO dates, at most 92 days apart.
* A global admin sees everyone's time logs, and can narrow them with `user_id`.
* Everyone else sees only their own time logs; `user_id` is ignored.
* `client_id` takes a uuid, or `none`.
* **Kind:** a time log is `support` when its issue is a ticket, and `implementation` otherwise.
* Rejected time logs are not counted. Time waiting for approval and approved time both count.
* A time log's optional start and end time of day do not change the report: it adds up `hours` by `log_date`.
* **Client:** the ticket's client for support, or the project's client for implementation.

```json
{
  "rows": [{"date": "2026-12-14", "user": {…}, "client": {…} | null, "kind": "support", "hours": 1.5}],
  "by_user_day": [{"date": "…", "user": {…}, "support_hours": 0, "implementation_hours": 0, "total_hours": 0,
                   "clients": [{"client": {…} | null, "support_hours": 0, "implementation_hours": 0}]}],
  "by_client": [{"client": {…} | null, "support_hours": 0, "implementation_hours": 0, "total_hours": 0}],
  "totals": {"support_hours": 0, "implementation_hours": 0, "total_hours": 0}
}
```

* `rows` has one entry per (date, user, client, kind) with the hours summed. It is sorted by date, then by user's display name. With `include_rows=false` the response has no `rows`; the rest is the same. The support page asks for it that way.
* Hours are rounded to two decimal places.

## Web app

* **Admin → Clients:** list, add, rename, deactivate. Admin → People lets an admin choose a client for each person and for each invite.
* **Project settings:** choose the project's client. The service desk settings add the level SLA table, the escalation contacts, and each request type's default level.
* **Ticket panel on an issue:** client and level pickers, elapsed and logged hours, and a quick time-log form that uses the existing time-log route (hours, or a start and end time that the hours are worked out from).
* **Queue:** client and level filters, with client and level shown on each row.
* **Support** (`/support`, in the main navigation for staff), with three tabs:
  * the overview by client, with a drill-down into that client's open tickets on every desk (`/support/client-tickets`);
  * the SLA report, filtered by level, client and desk. It starts with targets due in the last 30 days and shows 100 rows at a time, up to 500 (`limit=100`, `200`, ... with no `offset`; `total` says how many there are);
  * the time report, by person and day, split into support and implementation, with a drill-down by client.

  The filters of all three tabs are in the address (`/support?tab=sla&level=L1&from=2026-11-01`), so a filtered report can be sent as a link. The SLA report without `from` means the last 30 days and `from=all` means no start date; the time report without dates means the current week.
