# Ticketing portal (service desk)

Planwise includes an internal helpdesk. Any employee with a Planwise login raises a ticket with a
service desk team through the portal (`/portal`). The team works each ticket as an ordinary
issue in its service desk project, using the board, list, assignees, statuses and history, plus
a queue view with SLA targets.

## Concepts

| Term | Meaning |
|---|---|
| Service desk | A project with `service_desk_enabled = true`. It appears in the portal for everyone. |
| Request type | The kind of request a desk accepts, for example "Laptop problem" or "New starter". Each type sets a default priority, a default assignee and optional SLA targets in hours. |
| Ticket | An issue in the desk project, plus a `tickets` row that holds the requester, request type, SLA due times, who it is waiting on and the satisfaction rating. |
| Requester | The person who raised the ticket. A requester can be a normal staff account or a **requester account** (`account_type = 'requester'`), which can only use the portal. |
| Agent | A member of the desk project (viewer or higher). Agents see every comment. Members and admins can reply. |
| Internal note | A comment with `is_internal = true`. Requesters never see it, and it notifies no requester. |

### Requester accounts

Admins invite a requester account with `account_type: "requester"` on `POST /admin/invites`.
A requester invite cannot carry a project or admin rights. Requester accounts:

- may use sign-in and session routes, their own preferences, notifications, markdown preview
  and the `/portal` routes;
- get `403 forbidden` on every other route;
- are sent to `/portal` by the web app.

Staff accounts can use the portal as well: they see the same "My tickets" list for the tickets
they raised.

### SLA

SLA targets are calendar hours from the time the ticket was created.

- `first_response_due_at = created_at + first_response_hours`, met by the first **public**
  agent reply.
- `resolution_due_at = created_at + resolution_hours`, met when the issue moves to a `done`
  status.

The state of each target is one of:

| State | Meaning |
|---|---|
| `none` | No target is set. |
| `on_track` | More than 25% of the window is left. |
| `at_risk` | 25% of the window or less is left. |
| `breached` | The target has passed and is not met. |
| `met` | The target was met in time. |
| `missed` | The target was met, but late. |

An hourly worker task (`sla_breach_alerts`) notifies the assignee, or every desk admin when
nobody is assigned, and the desk's escalation contacts, once for each breached target. It uses
the dedupe keys `sla:{issue_id}:first_response` and `sla:{issue_id}:resolution`.

Clients, support levels (L1 to L3) with their own SLA targets, escalation contacts and the
support reports extend this; see [`support-operations.md`](support-operations.md). A ticket's
due times come from its level's targets first, then from the request type's hours.

### How it fits with the rest of Planwise

* **Schema:** migration `0008_ticketing_portal` (`request_types`, `tickets`, and the columns
  `users.account_type`, `invites.account_type`, `projects.service_desk_enabled`,
  `projects.portal_intro` and `comments.is_internal`), then `0009_support_operations`. Both come
  after Planwise's own migrations `0001` to `0007`.
* **Requester accounts** can use only the portal routes, their own sign-in, preferences and
  notifications. Every other route answers 403, including Reports, the calendar and its events,
  meetings, AI drafts, time logs, the activity log and all of Admin. A requester cannot be a
  project member, a Planwise admin, or have access to Meetings and AI; changing a staff account
  to a requester removes all three.
* **Internal notes** are shown only on the issue page, to people in the project. The activity
  log and its CSV and Excel downloads record that a comment was made, never its text. Reports,
  CSV exports, calendar reminders and AI drafts do not read comments at all.
* **Time:** agents log time on a ticket like on any other item, with an optional time of day,
  and it goes through the same approval step. Rejected time is not counted in a ticket's
  logged hours or in the support time report.
* **Web app:** staff get **Support** and **Help portal** in the side menu. A requester sees
  only the portal, which uses the same frame with two places: Get help and My tickets.

### Ticket lifecycle

1. A requester submits the portal form. The API creates an issue in the desk's first `todo`
   status. It takes the request type's priority and assignee, labels the issue with no labels,
   and sets `waiting_on = 'agent'`. The ticket is added to the backlog, not a sprint. The
   requester is the issue's reporter. The default assignee gets a `ticket_created`
   notification, or every desk admin does when the type has no default assignee.
2. An agent's public reply sets `first_responded_at` if it is not set yet. It also sets
   `waiting_on = 'requester'` and notifies the requester (`ticket_reply`).
3. A requester's reply sets `waiting_on = 'agent'` and notifies the assignee and everyone
   who has written on the ticket, in a reply or an internal note, and can still see the desk
   (the normal `commented` kind). People who only follow the ticket are not told: following
   brings status changes. On a ticket with no assignee on which nobody from the desk has
   written yet, the reply notifies no one; the queue shows it as waiting on an agent. If the
   ticket is in a `done` status, the reply reopens it: the issue moves back to the first
   `todo` status.
4. When an agent moves the issue to another status category, the requester gets
   `ticket_status`.
5. The requester can mark the ticket resolved: the issue moves to the first `done` status.
6. Once the ticket is done, the requester can rate it from 1 to 5 with an optional comment.
   They can change the rating later.

## API

All routes are under `/api/v1`. Errors use the normal error envelope.

### Portal (requester side)

`GET /portal/desks` (`portal.desks.list`)

```json
[{ "key": "IT", "name": "IT help", "portal_intro": "markdown", "portal_intro_html": "<p>…</p>",
   "request_types": [{ "id": "uuid", "name": "Laptop problem", "description": "…",
                       "form_hint": "markdown shown above the description field" }] }]
```

Lists every desk that is enabled and not archived, with its active request types in
`position` order. A desk with no active request types is left out.

`POST /portal/desks/{key}/uploads` (`portal.uploads.create`) works exactly like
`POST /projects/{key}/uploads`. The raw file bytes are the request body, and the file name
travels URL-encoded in the `X-Filename` header. It returns the attachment (`id`, `filename`,
`mime_type`, `size_bytes`, `is_image`, `markdown`, …) with `url` pointing at the portal
download route. Use `attachment:{id}` in the description.

`POST /portal/desks/{key}/tickets` (`portal.tickets.create`)

```json
{ "request_type_id": "uuid", "title": "1-200 chars", "description": "markdown, up to 50 000 chars" }
```

Returns `201` with the ticket detail described below. Uploads referenced in the description
are attached to the issue.

The body may carry `request_id`: 8 to 64 letters, digits, `-` or `_`, made up by the client
for one filled-in form. A second request with the same `request_id` from the same person
within 24 hours creates nothing: it answers `200` with the ticket the first one created (no
second notification, no second run of the automation). The portal sends one id for as long
as the form is unchanged, so "Send request" pressed again after a lost answer does not raise
the ticket twice. The id is remembered in Valkey (`once:ticket:{user_id}:{request_id}`), not
in the database; if Valkey cannot be reached the request is handled as if it had no id.

`GET /portal/tickets?state=open|closed|all&limit=&offset=` (`portal.tickets.list`, default
`open`). Lists the signed-in person's tickets: the one with the newest public activity
first, then the newest ticket (and the item id last, so pages never overlap). Internal notes
and agents' edits do not move a ticket. `limit` is 1 to 500 (default 500) and `offset`
(0 to 1000000, default 0) skips that many; a value outside these ranges is a 422. The
`X-Total-Count` header has the number of tickets in that state, so a client can say
"50 of 63" and ask for the next page. `updated_at` is the time of the last public activity.

```json
[{ "key": "IT-12", "title": "…", "desk": { "key": "IT", "name": "IT help" },
   "request_type": { "id": "uuid", "name": "Laptop problem" } | null,
   "status": { "name": "In Progress", "category": "in_progress" },
   "waiting_on": "agent", "created_at": "…", "updated_at": "…", "resolved": false }]
```

`GET /portal/tickets/{issue_key}` (`portal.ticket.read`). Ticket detail:

```json
{ "key": "IT-12", "title": "…", "description": "…", "description_html": "…",
  "desk": { "key": "IT", "name": "IT help" },
  "request_type": { "id": "uuid", "name": "…" } | null,
  "status": { "name": "…", "category": "todo|in_progress|done" },
  "assignee": { "id", "display_name" } | null,
  "requester": { "id", "display_name" },
  "waiting_on": "agent|requester", "resolved": false,
  "created_at": "…", "updated_at": "…", "resolved_at": "…" | null,
  "satisfaction": 1-5 | null, "satisfaction_comment": "",
  "attachments": [attachment, with "url": "/api/v1/portal/attachments/{id}/content"],
  "comments": [{ "id", "author": { "id", "display_name" }, "is_agent": true,
                 "body": "…", "body_html": "…", "created_at": "…" }] }
```

Only public comments are listed, oldest first. HTML links to attachments point at
`/api/v1/portal/attachments/{id}/content`.

`POST /portal/tickets/{issue_key}/comments` (`portal.ticket.comment`), body `{ "body": "…" }`.
Returns `201` with the comment.

`POST /portal/tickets/{issue_key}/resolve` (`portal.ticket.resolve`). Returns the ticket
detail. Gives `409 conflict` if the ticket is already resolved.

`PUT /portal/tickets/{issue_key}/rating` (`portal.ticket.rate`), body
`{ "satisfaction": 1-5, "comment": "optional" }`. Returns the ticket detail. Gives
`409 conflict` while the ticket is open.

`GET /portal/attachments/{id}/content` (`portal.attachment.read`) downloads a file the person
uploaded, or one on their own ticket that is not on an internal note.

### Agent side

`GET /projects/{key}/service-desk` (`service_desk.read`):
`{ "enabled": bool, "portal_intro": "…", "request_types": [request type out, including inactive] }`

`PATCH /projects/{key}/service-desk` (`service_desk.update`):
`{ "enabled"?: bool, "portal_intro"?: "markdown up to 5000 chars" }`

`POST /projects/{key}/request-types` (`request_types.create`),
`PATCH /projects/{key}/request-types/{request_type_id}` (`request_types.update`, which also
accepts `is_active` to reactivate a type) and
`DELETE /projects/{key}/request-types/{request_type_id}` (`request_types.delete`, which sets
`is_active = false` and returns `204`). A request type looks like this:

```json
{ "id", "name": "1-80 chars", "description": "≤ 500", "form_hint": "≤ 2000",
  "default_priority": 1-5, "first_response_hours": int|null, "resolution_hours": int|null,
  "default_assignee": { "id", "display_name" } | null, "position": int, "is_active": bool,
  "open_tickets": int }
```

`default_assignee_id` on input must be a project member who can edit (member or admin).

`GET /projects/{key}/queue?view=open|unassigned|mine|breached|waiting_on_requester|resolved&request_type_id=&cursor=`
(`queue.read`). The list is ordered by most urgent SLA first: the earliest unmet due time,
then priority, then the oldest ticket.

```json
{ "items": [{ "issue": { "id", "key", "title", "priority", "status": {…}, "assignee": {…}|null },
              "ticket": ticket out }],
  "counts": { "open", "unassigned", "mine", "breached", "waiting_on_requester" },
  "next_cursor": "…" | null }
```

A ticket looks like this:

```json
{ "requester": { "id", "display_name", "email" },
  "request_type": { "id", "name" } | null,
  "waiting_on": "agent|requester", "first_responded_at": "…"|null,
  "first_response": { "due_at": "…"|null, "state": "none|on_track|at_risk|breached|met|missed" },
  "resolution": { "due_at": "…"|null, "state": "…" },
  "satisfaction": int|null, "satisfaction_comment": "", "rated_at": "…"|null,
  "created_at": "…" }
```

`GET /issues/{issue_key}` returns `"ticket": ticket out | null`. A comment includes
`is_internal`. `POST /issues/{issue_key}/comments` accepts `"is_internal": true` for internal
notes. Only project members who can edit may post internal notes.

### Notifications

There are four new kinds. Each payload includes `issue_key` and `title`.

| Kind | Sent to | Extra payload |
|---|---|---|
| `ticket_created` | the default assignee, or desk admins when there is none | `requester_name`, `request_type` |
| `ticket_reply` | the requester | `author_name`, `excerpt` |
| `ticket_status` | the requester | `status`, `category` |
| `sla_breached` | the assignee, or desk admins when there is none, and the desk's escalation contacts | `target` (`first_response`/`resolution`), `due_at`, `level`, `client_name` |

A requester's reply is not one of them: it uses the `commented` kind, as any comment does
(lifecycle 3).

For a requester, the notification link points at `/portal/t/{issue_key}`.
