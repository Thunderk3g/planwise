# Concept brief: Meetings and AI assistant for Planwise

**Date:** 2026-12-04. **Mode:** BRAINSTORM (read-only review; no file in either folder was changed).

**Concept reviewed:** an optional "Meetings" feature and an optional AI assistant, both off until a global admin enters a speech-to-text key (Sarvam first, replaceable) and one AI key (Anthropic, OpenAI, Google Gemini or xAI). Named people record in the browser or upload a file; the server extracts audio, cuts it into pieces under 30 seconds, transcribes, has the AI correct the Nepali transcript, write minutes and decisions, and propose tasks that a person accepts, edits or drops. The same AI setting drafts task descriptions and sub-tasks on request. The documents stop claiming "no outside services at run time".

**Paths.** PW = `C:\Users\Diwakar.Adhikari01\Desktop\JIRA-opensource`. MD = `C:\Users\Diwakar.Adhikari01\Desktop\BUYBOT MEETINGS\meeting-desk`. `ARCH` = `PW\docs\architecture.md`. Line numbers are as the reviewers reported them.

Finding IDs in this brief carry the prefix `MT-` so they do not clash with the IDs in `concepts_brief.md`.

## Reviewer status

| Reviewer | Lens | Status |
| --- | --- | --- |
| `egm-design` | Architecture and design | completed |
| `egm-codebase-details` | Facts of the two codebases, reuse | completed |
| `egm-zoom-out` | Simplicity and scope | completed |
| `egm-comprehension` | What each person sees | completed |
| `egm-implementation-readiness` | Numbers and open decisions | completed |
| `egm-structural` | Split into parts, document changes | completed |
| `egm-inventive-catalyst` | Contradictions and resolutions | completed |

No reviewer failed or was retried. None read anything under MD `data`, any `.env`, or `.env.example`. Two reviewers saw file names under `data` in a directory listing; no contents were opened.

Severity counts after deduplication: 13 Blocker, 20 Major, 6 Nit.

## 1. Bottom line

1. The concept is buildable on the 2 vCPU / 4 GB stack, but not as a port of meet-desk. All seven reviewers reached this independently. About 60 lines of meet-desk carry over (the ffmpeg arguments, the Sarvam call with its retry list, the numbered-piece upload rule). The AI step, the key storage, the job handling and the prompt do not.
2. The assumption the feature rests on is untested. meet-desk's prompt describes the speech as "mostly Hinglish" and it sends `language_code=unknown`. Nothing in either codebase shows it has processed Nepali. Two reviewers recall, without verifying, that the Sarvam model's language list may not include Nepali. This must be tested on real recordings before any Planwise code is written.
3. Six existing rules are broken by a direct port: the single worker with a 5-minute heartbeat, the 1 MB / 26 MB request limits, the `microphone=()` header, the worker's 384 MB limit with memory-backed `/tmp`, the backup that archives every file on the attachments volume, and the linear role ladder.
4. The concept is silent on four things a company deployment cannot skip: consent, who may read transcripts, retention and real deletion, and a cost ceiling.
5. The reviewers disagree on seven design choices. They are listed in section 2 with a recommendation each. The owner should settle them before a design is drafted.

## 2. Where the reviewers disagreed

| # | Question | Positions | Recommendation in this brief |
| --- | --- | --- | --- |
| D1 | Keys in the database or in `.env` | Zoom-out: `.env` first, like SMTP; encryption adds little because the key and the dump travel in the same backup. Six others: encrypted in the database with a dedicated environment key, because the concept requires an admin screen. | Database, encrypted, with the limits of that protection written down (MT-2.1). `.env` is the fallback if the person who rotates keys has shell access and accepts a restart. |
| D2 | Second worker or short steps on the existing worker | Second worker: structural, implementation-readiness, codebase-details. Short steps on the one worker: design, zoom-out, inventive-catalyst (memory limits already total about 3.3 GB of 4 GB). | Build the resumable short-step state machine in Postgres either way. Run it on a second worker with its own queue if the memory gate passes when measured; fall back to the existing worker if it does not (MT-4.1). |
| D3 | Shape of "people who may record" | Per-person global flag: design, comprehension. Per-project, per-person grant: structural, inventive-catalyst, implementation-readiness, codebase-details. Project admins of a switched-on project: zoom-out. | Per-project, per-person grant, given only by a global admin, plus a per-project Meetings switch that defaults to off (MT-10.1). |
| D4 | Admin-entered provider address | Inventive-catalyst and zoom-out (later): a base URL setting makes a new or local provider a row of settings. Design, structural, implementation-readiness, codebase-details: fixed hosts in code, because a typed URL reopens server-side request forgery and makes the "what leaves" statement unprovable. | Fixed hosts in code for the first release. A local or self-hosted provider is a later, separate owner decision (MT-3.1). |
| D5 | How long audio is kept | Delete on successful transcription (zoom-out); until minutes are approved or 7 days (inventive-catalyst); 14 days after approval (design, implementation-readiness); 30 days (comprehension). | Keep a compact audio master only for the review window: deleted a set number of days after the minutes are approved, default 7 to 14, admin may choose 0. Never backed up (MT-6.1, MT-6.2). |
| D6 | Browser recorder in the first release | Zoom-out: upload-only first; the owner keeps meet-desk as the recorder. Others: build it on the numbered-piece protocol. | One piece protocol for both. Ship file upload first and the recorder second; the recorder is then only another producer (MT-5.1). |
| D7 | Drafting assistant: order and path | Structural: ship it before Meetings, because it proves keys, the AI layer, the cost record and the statement with no audio. Zoom-out: ship it after, separately. Path: through the worker with polling (design, structural) or in the API with the database session released first (implementation-readiness). | It is a separate part with its own role, cap and statement line. Build the key store and AI layer first; the assistant is their cheapest first user. Never hold a database transaction across the call (MT-11.3). |

Smaller differences: proposals per meeting capped at 30 or 40; minutes readable by all project members, by members but not viewers, or by an audience the recorder picks; ffmpeg in the shared image, in a separate image stage, or as a small audio-only build; minutes stored as project Pages (zoom-out) or in their own tables under a Meetings tab (design, comprehension). This brief recommends own tables: Pages can be edited by any member (`registry.py:158-160`) and text fields are limited to 100 KB (ARCH 216).

## 3. Findings by theme

Each finding gives severity, the lenses that raised it, the risk, the evidence and the recommended decision.

### Theme 1. Go or no-go: is Nepali output usable

**MT-1.1 Nepali quality is unproven and "good enough" is undefined. Blocker.** (zoom-out, design, implementation-readiness, structural, inventive-catalyst, codebase-details)
- Risk: the whole pipeline is built and the minutes are wrong for the meetings that matter. The AI pass cannot restore words the recogniser never captured; it can write fluent text in their place. People act on a decision or date nobody said.
- Evidence: `MD\prompt.md:1` ("mostly Hinglish", one named programme and person); `MD\pipeline.py:124` (`language_code: unknown`). The concept itself expects poor output.
- Decision: before any Planwise code, run real Nepali recordings through the existing meet-desk and at least one alternative. Fix a test set (suggested: 10 or more excerpts, 60 minutes in total, three or more speakers, code-switching, about 20 minutes of human reference transcript). Judge minutes and tasks, not transcript perfection. Suggested measures: action-item recall of at least 80 % against a human list; at most one invented item per meeting; owner and due-date accuracy; cleaned-to-raw length ratio per window between 0.7 and 1.3 as an invention alarm. The same run answers three design questions: does the second (translate) call help; is a separate clean-up pass needed; does an audio-capable AI model fed the file directly do as well. Treat the result as a hard gate for everything audio-related.

### Theme 2. API keys and secrets

**MT-2.1 "Encrypted in the database" protects less than it sounds. Blocker.** (design, codebase-details, structural, implementation-readiness, inventive-catalyst, zoom-out)
- Risk: the owner believes a stolen backup is useless. It is not: the nightly bundle holds the database dump and `.env` together, so anyone who can decrypt the backup gets the encryption key and the ciphertext. Root on the VM reads everything. Encryption protects only copies that hold the dump alone: safety dumps, the `planwise_backup` role, a dump handed over for debugging, direct SQL reads.
- Evidence: ARCH 602, `config.py:1`, `README.md:142` ("secrets exist only in `.env`"); `planwise-backup:289-295` (dump and `.env` in one release), `337-356` (safety dumps hold the dump only); `roles.sql:22` (`pg_read_all_data`); no settings table; no encryption library in `pyproject.toml:6-20`; settings cached per process (`config.py:106-108`).
- Decision:
  - A settings table read at use time, holding ciphertext, last four characters, who set it and when.
  - Authenticated encryption with the setting name and provider bound in as associated data.
  - A dedicated environment key added by `init-env.sh --add-missing` (already run by `upgrade.sh:27`). Do not derive it from `PLANWISE_SECRET_KEY`, which signs CSRF tokens and can be rotated freely today.
  - Write-only API: set, replace, remove, test. Read returns only "set", the last four characters, who and when.
  - One module that alone can decrypt.
  - State in the documents exactly what the encryption covers and what it does not.
  - Use vendor keys made only for Planwise, with a vendor-side spending limit where the vendor offers one (owner to check).

**MT-2.2 A rebuild or restore leaves keys unreadable, or leaves a drill copy able to spend money. Blocker.** (design, structural, comprehension)
- Risk: after a rebuild on a fresh VM, `init-env.sh` generates new secrets and the stored keys cannot be decrypted. If that shows as a 500 or a silently failing job, the admin has nothing to act on. In the opposite case, the quarterly restore drill on a spare machine comes up with live paid keys and can send data out.
- Evidence: `restore.sh` never puts `.env` back; `ops.md:13` (install runs `init-env.sh`), `ops.md:52` (drill on a spare machine); ARCH 674 (`planwise_post_restore()` revokes sessions only).
- Decision: a decrypt failure is a normal state. The feature turns off, the admin screen and status page say "enter the keys again", and jobs wait instead of failing. The post-restore step switches outside services off until an admin turns them on. Document that a rebuild means re-entering keys.

**MT-2.3 "Never shown again" leaves the admin unable to test, rotate or remove a key. Major.** (comprehension, design, codebase-details)
- Risk: the admin pastes a key with a typo and sees "Saved". A recorder then loses a 90-minute meeting, and the message points at a settings screen the recorder cannot open.
- Evidence: MD shows only a Saved / Not set pill (`MD\static\index.html:208-210`); an empty field silently keeps the old key (`MD\server.py:1391`); a bad key is found only after every piece has failed (`MD\pipeline.py:135-136`). The existing "Send test email" action is the pattern to copy (`routers\admin.py:147-163`).
- Decision: each key card shows provider, last four characters, who set it and when, last successful call and last error class. Actions: Test (sends a short built-in sample and says it costs a little), Replace (tests the new key before dropping the old), Remove (switches the feature off; queued jobs wait). Test reports four outcomes in plain words: provider not reachable; certificate not trusted; key rejected; key accepted but no credit or no access to the model.

**MT-2.4 Key events and vendor error text can leak the key. Major.** (comprehension, design, codebase-details)
- Risk: the audit page prints every detail field as written; MD stores the first 200 characters of vendor error bodies.
- Evidence: `PW\web\src\app\(app)\admin\audit\page.tsx:38-41`; `MD\pipeline.py:107`; ARCH 129 and 697 (bodies and tokens are never logged).
- Decision: audit set, replace, remove, test and on/off with provider and last four characters only. Sanitise vendor error text before storing it. Log only sizes, durations, counts, status codes and error classes; never prompts, transcripts or keys. Check whether `admin.export` (`registry.py:111`) would include the settings table and exclude it explicitly (not verified by any reviewer).

### Theme 3. AI and speech-to-text provider layers

**MT-3.1 Four AI vendors: two wire formats, not four integrations. Major.** (all seven)
- Risk: four SDKs put four dependency trees into an image that is audited on every push and shared by api, worker and migrate. Model names go stale between releases, and the admin finds out when a meeting fails. Users see a broken option in a list.
- Evidence: no HTTP client in the runtime dependencies (`pyproject.toml:6-20`; `httpx2` is dev-only, line 26); ARCH 735 (`pip-audit` gate); ARCH 241 ("the server never fetches URLs").
- Decision:
  - One internal interface: system text, user text and an output schema in; parsed object, token counts and stop reason out. No tools, no streaming, no vision.
  - Two hand-written wire formats over one plain HTTPS client: the OpenAI-style chat format for OpenAI, xAI and Gemini, and Anthropic's own. The compatibility of the xAI and Gemini endpoints is from the reviewers' memory and must be verified.
  - Do not depend on any vendor's structured-output feature. Ask for JSON, validate with Pydantic, allow one repair retry.
  - Provider hosts are a closed list in code. Model ID, context window, output cap and prices are admin-editable data with a suggested default per provider.
  - Contract tests against recorded replies per provider. Name one provider "tested" (the one used in the MT-1.1 run) and the others "best effort".
  - CI cannot call vendors, so the Test button and a status-page check are the only detectors of vendor change. Say so in the documents.

**MT-3.2 The AI step in meet-desk cannot run on a server. Blocker.** (codebase-details, zoom-out, structural, implementation-readiness)
- Risk: the central step has nothing to port.
- Evidence: `MD\pipeline.py:147-156` runs `claude -p` as a subprocess with a desktop sign-in, a file-reading tool and a 1,500-second timeout. Replies are split on marker lines and tasks are read from a Markdown table by regular expression (`pipeline.py:159-161`, `210-253`).
- Decision: treat the AI half as a rewrite against the interface in MT-3.1.

**MT-3.3 The speech-to-text layer is shaped around Sarvam. Major.** (design, zoom-out, structural, implementation-readiness)
- Risk: a "replaceable" interface built around the only provider's limits is not replaceable. Fixed 29-second cuts split words at piece boundaries.
- Evidence: the 30-second limit is a Sarvam endpoint limit (`MD\pipeline.py:20`); cuts are fixed and timestamps are computed as index times 29 (`pipeline.py:48-49`, `139`).
- Decision: one function from audio file and language hints to timed segments and usage. Cutting lives inside the Sarvam adapter, with the adapter declaring its limits (maximum seconds, formats, requests per minute). Store start and end offsets per piece, and the provider and model per piece, so a later provider can re-run a meeting. No provider registry or dropdown until a second provider exists. Decide after MT-1.1 whether to cut at silences or overlap by one to two seconds. Check during MT-1.1 whether Sarvam offers a batch endpoint for long files (two reviewers recall one; not verified); if it does, the cutting step may be unnecessary.

**MT-3.4 Two speech-to-text calls per piece double the bill. Major.** (zoom-out, design, codebase-details, structural, comprehension)
- Risk: every piece is sent to both `saarika:v2.5` and `saaras:v2.5`, about 250 requests per meeting-hour, for a translation the concept does not mention.
- Evidence: `MD\pipeline.py:124-125`.
- Decision: one call per piece by default. Keep the translate call as a switch only if MT-1.1 shows it changes the minutes. If kept, use the two outputs as two witnesses and mark passages where they disagree.

**MT-3.5 Outbound calls may fail on the company network. Blocker.** (design, implementation-readiness, comprehension, codebase-details)
- Risk: every vendor call from the container fails certificate checks, and a TLS-inspecting proxy sees audio and transcripts in clear.
- Evidence: MD injects the Windows trust store "for the corporate TLS proxy" (`MD\pipeline.py:15-17`). The API image has no such store. Whether the VM sits behind the same proxy is an assumption.
- Decision: add proxy and extra-CA settings. Test from the VM during MT-1.1. Document the exact host names for a host firewall rule. The Test action reports a trust failure distinctly.

### Theme 4. The job pipeline

**MT-4.1 The pipeline cannot be one long job on the existing worker. Blocker.** (all seven)
- Risk: a one-hour meeting stops email and reminders for the length of the job. The heartbeat goes stale, the status page shows "worker critical" and tells the admin to restart the worker, which kills the job. A database transaction held across a vendor call is cut by Postgres. A run still marked "running" after 30 minutes is claimed again and billed twice. An upgrade or a Valkey restart loses the job with nothing to resume from.
- Evidence: one `SimpleWorker`, one queue, tick `job_timeout=600` (`worker.py:26`, `43`, `78`); heartbeat written only at the end of a tick (`runner.py:148-149`); unhealthy after 300 s (`healthcheck.py:9`); warn at 5 minutes, critical at 15, with the fix "restart worker" (`services\admin.py:222-232`); one transaction per periodic task (`runner.py:105-106`); `statement_timeout=15s` and `idle_in_transaction_session_timeout=60s` (`roles.sql:18-19`); stale after 1,800 s (`runner.py:22-40`); `upgrade.sh:46` stops the worker; Valkey has no persistence (`docker-compose.yml:74-75`); `job_runs` rows are deleted after 90 days and have no stage or progress field (`tasks.py:40-45`, `models\job_run.py:28-47`).
- Decision:
  - A state machine in new Postgres tables, not in `job_runs`, Valkey or memory. Stages: uploaded, audio prepared, transcribing (one row per piece, unique on meeting, piece and pass, with attempts and error), correcting (per window), minutes and proposals, ready for review.
  - Each step is short, commits, and re-queues. No database transaction is open during any vendor call or ffmpeg run.
  - Each piece's text is saved as it arrives, so a retry never pays twice. Each stage's output is stored so a later stage can be retried without repeating an earlier paid one.
  - A heartbeat time on the meeting row, updated per piece, and a sweep that marks a silent job as stopped with a plain message.
  - One meeting processed at a time. Each AI call has a hard timeout under two minutes, achieved by windowing.
  - `upgrade.sh` warns when a meeting is being recorded or processed, and stops and restarts every worker.
  - Process placement: see D2.

**MT-4.2 Recording state held in process memory breaks with two API processes. Blocker.** (codebase-details, design, structural, implementation-readiness, inventive-catalyst)
- Risk: piece 7 reaches a process that has never seen the recording, and the recording breaks.
- Evidence: MD keeps open recordings in a module-level dictionary (`MD\server.py:52`, `841-870`); the API runs two uvicorn processes (`api\Dockerfile:41-42`).
- Decision: the next expected sequence number lives in the meeting row under a row lock; bytes go to disk with fsync. Keep MD's numbering rule: a duplicate is acknowledged, a gap returns 409 (`MD\server.py:855-859`).

**MT-4.3 Long transcripts force chunking of the correction pass. Major.** (implementation-readiness, design, zoom-out)
- Risk: a corrected two-hour transcript is an estimated 45,000 to 90,000 output tokens, at or over the per-call output cap of many models. A truncated reply silently loses the end of the meeting.
- Evidence: estimates only (section 6). Model limits were not verified.
- Decision: correct in windows of about 10 minutes of audio with one read-only piece of context on each side. If a reply stops at the output limit, halve the window and retry. Write minutes from the corrected text; use map-then-merge when the estimated input passes about 60 % of the model's window. Decide after MT-1.1 whether a corrected transcript is stored at all: writing minutes straight from the raw transcript cuts AI output tokens about eightfold.

### Theme 5. Recording, upload and server limits

**MT-5.1 Neither recording nor upload passes the request limits. Blocker.** (all seven)
- Risk: a normal meeting file is refused or cut off mid-upload. Every existing error message would mislead ("Files can be up to 25 MB", a list of office file types, "Try again tomorrow").
- Evidence: 26 MB on one path and 1 MB elsewhere, in two places that must change together (`Caddyfile:68-83`; `middleware.py:27`, `95-98`; `config.py:13-14`; `attachments.py:37`); `read_body 2m` (`Caddyfile:8`), so a 254 MB file needs about 17 Mbit/s sustained; only 12 document and image types pass the byte check (`filetypes.py:88-105`); MP4 refused by owner decision O6 (ARCH 222, 824); 1 GiB per person per day counted from attachment rows (`config.py:48`); 120 writes per person per minute (`ratelimit.py:23`); error texts at `errors.py:75-105`.
- Decision:
  - One resumable protocol for the recorder and for file upload: start, numbered pieces, finish. State in Postgres.
  - A dedicated route with its own piece size limit (a few MB), set in the Caddyfile and the middleware together, its own rate budget, its own daily cap and its own error texts.
  - A maximum duration and size per meeting, checked on the server (suggested: 3 hours, 500 MB to 1 GB).
  - Byte signatures for the allowed audio and video containers. Media types are allowed on this route only, never as attachments, so O6 stands with a recorded carve-out.
  - Show the limits before the person picks a file.

**MT-5.2 The microphone is blocked by Planwise's own header. Blocker.** (codebase-details, design, comprehension, implementation-readiness, structural, inventive-catalyst, zoom-out)
- Risk: the recorder's own voice is missing from every recording and the only sign is a small warning that blames the user.
- Evidence: `Permissions-Policy: camera=(), microphone=(), geolocation=()` on every response (`Caddyfile:20`; ARCH 236); MD swallows the microphone error (`MD\static\index.html:343`, `355`); the page policy has no `media-src` (`csp.ts:7`), so playback from a blob URL is blocked.
- Decision: allow `microphone=(self)` and `display-capture=(self)`, ideally scoped to the recorder page; decide `media-src`; update ARCH 4.6. A missing microphone is a blocking choice in the UI that tells three cases apart: the person declined, no microphone exists, the browser cannot do it.

**MT-5.3 Temporary audio in `/tmp` kills the worker. Blocker.** (all seven)
- Risk: the worker is killed for memory on any meeting over about an hour, with no error recorded.
- Evidence: worker root is read-only with `/tmp` as tmpfs under a 384 MB limit (`docker-compose.yml:147-149`); MD writes a 16 kHz WAV (about 115 MB an hour) and then copies it into pieces (another 115 MB) (`MD\pipeline.py:40-49`). That tmpfs counts against the container limit is standard Docker behaviour and was not tested here.
- Decision: never write audio to `/tmp`. Work on a real volume (MT-6.1). Transcode once to a compact mono master, cut pieces in small batches, delete each batch once its text is stored. Estimated peak temporary disk for a two-hour audio-only meeting then falls from about 518 MB to about 90 MB.

**MT-5.4 Record audio only. Major.** (all seven)
- Risk: MD records the screen at 500 kbit/s plus audio at 64 kbit/s (about 254 MB an hour, nine times the audio) and sends six screenshots to the AI so it can read name tiles. Screen contents would go to an outside vendor, and Chrome's "share your entire screen" prompt will alarm people.
- Evidence: `MD\static\index.html:340`, `364`; `MD\pipeline.py:79-88`; `MD\prompt.md:8`.
- Decision: keep audio only and drop the video track in the browser. Audio at 24 to 64 kbit/s is 11 to 29 MB an hour, and a five-second piece fits under the existing 1 MB limit. Replace screenshots with an attendee picker and a glossary (MT-8.3). Say next to Start: "Chrome will ask to share your screen. Planwise keeps only the sound." That the browser requires a video track to grant system audio is an assumption.

**MT-5.5 The session, the reload banner and the disk guard can end a recording mid-meeting. Major.** (comprehension, design, implementation-readiness, inventive-catalyst, codebase-details)
- Risk: someone who signed in at 09:00 and records from 16:30 is signed out at 17:00, on a tab they are not looking at. "Sign in as someone else" navigates away and destroys the recording. "Planwise was updated. Reload" kills it. The disk guard can refuse a piece halfway through.
- Evidence: 8-hour absolute limit (`session.py:39`); sign-in dialog (`session.tsx:184-186`, `292-296`, `319-322`); reload banner (`session.tsx:115-121`); disk guard (`attachments.py:46-53`); a 401 changes the CSRF token (`security.py:91-92`).
- Decision: before Start, check the absolute session deadline and free disk for a full-length recording, and ask the person to sign in again first if needed. Keep unsent pieces in IndexedDB so a sign-in prompt or tab crash loses nothing. While recording: change the tab title and play a sound on any save failure, hide "Sign in as someone else", suppress the reload banner, never refuse a piece of a recording already in progress.
- Owner decision needed: piece uploads are write requests, so a recording tab on an unattended laptop keeps the session alive up to the 8-hour limit. That is a deliberate exception to the idle rule (ARCH 194).

**MT-5.6 Browsers that cannot capture system audio have no defined path. Major.** (comprehension, zoom-out, design, implementation-readiness, codebase-details)
- Risk: on a phone, or in Firefox or Safari, the person either cannot start or records only themselves. MD lets the recording continue with only a red note. Goal G1 includes phone users (ARCH 37).
- Evidence: `MD\static\index.html:352-353`. That system audio capture works only in desktop Chromium is an assumption no reviewer verified.
- Decision: check capability before Start and offer three named modes: "Online meeting (this computer's sound and my microphone)"; "Everyone is in the room (microphone only)" as a proper mode; "Upload a recording". Refuse to start the first mode if no system audio track arrives. State the supported browsers.

**MT-5.7 An interrupted recording has no screen. Major.** (comprehension, inventive-catalyst)
- Risk: tab closed, laptop slept or server restarted, and the meeting is gone as far as the recorder can tell.
- Evidence: MD recovers through "Recordings waiting in the folder" and answers "was it restarted?" otherwise (`MD\static\index.html:119-123`; `MD\server.py:849`).
- Decision: a recording whose pieces stop arriving is closed after a quiet period (suggested 15 minutes) and shown to the recorder and admins as "Unfinished recording from 14:02, 47 minutes saved" with Create minutes or Discard.

**MT-5.8 ffmpeg is not installed, and uploaded files reach it unchecked in the tool being ported. Major.** (design, codebase-details, implementation-readiness, inventive-catalyst)
- Risk: the pipeline cannot run. Once ffmpeg is added, a crafted file (for example a playlist-style input) can make it read local files or fetch addresses, inside a container that holds the database password and the vendor keys.
- Evidence: no ffmpeg in `api\Dockerfile`; MD takes the type from the file extension (`MD\server.py:38`) and passes `-i` with no restriction (`MD\pipeline.py:40`); ARCH 57 lists "no server-side image processing" as a non-goal.
- Decision: pin the ffmpeg version; prefer a small audio-only build; run it with `-nostdin -vn -threads 1`, a forced input format, local-file-only protocols, a timeout and a memory limit. Sniff the container by byte signature before ffmpeg sees it. Drop frame grabbing and clip cutting. Amend the non-goal. ffmpeg is outside `pip-audit`, so say how it is kept current. Where it is installed (shared image or a stage used only by the meeting worker) follows from D2.

### Theme 6. Audio storage, retention and backup

**MT-6.1 Audio on the attachments volume is shipped to GitHub and survives deletion. Blocker.** (all seven)
- Risk: recorded speech leaves the server in the nightly backup without anyone deciding it should, stays off-site for up to about two months after the UI says it is gone, and comes back on disk after a restore with no database row. The monthly full archive is written, then encrypted to a second file, on the same disk; the backup's free-space check counts only the database. The backup can fill the disk and fail, which also stops Postgres.
- Evidence: `planwise-backup:165-169` (every file under `/data/attachments`, including `tmp/`, no exclusions), `150-161`, `187-200`, `280-283`, `425-431`; ARCH 659-664 (this month's and last month's chains kept); `ops.md:42` (vault keeps 120 days); the worker's only writable volume is attachments (`docker-compose.yml:134-135`).
- Decision: a separate volume for meeting media and scratch, mounted in the API and the meeting worker and never in the backup container. A volume that is not mounted cannot be included by mistake; an exclusion rule can be forgotten. The Dockerfile must create and chown the mount point as it does for attachments (`api\Dockerfile:31-34`). State in the documents: recordings are never backed up; transcripts and minutes are, because they are database rows; a restore loses the audio of in-flight meetings, which are marked "upload again".

**MT-6.2 The 20 GB disk leaves little room, and retention is undecided. Blocker.** (implementation-readiness, design, zoom-out, comprehension, inventive-catalyst)
- Risk: recordings fill the disk within weeks, and the disk guard then refuses ordinary attachments for everyone.
- Evidence: uploads stop under 5 GiB or 10 % free (`config.py:49-50`); attachments are already forecast at 15 GB a year (ARCH 714). Estimated fixed use is 13 to 15 GB (operating system, swap, two image versions, logs, guard reserve), leaving about 5 to 7 GB; those sizes are assumptions. Kept recordings at 10 meeting-hours a week: video 132 GB a year, audio at 64 kbit/s 15 GB, audio at 24 kbit/s 5.6 GB.
- Decision: delete the original upload as soon as the compact master exists. Keep the master only for the review window (D5), then hard-delete it, and show "Audio is deleted on <date>" on the meeting. Split "re-process" in two: re-running the AI needs only the stored raw transcript; only re-transcribing needs audio, and for that the recorder may download the audio and keep it. Count meeting media in the disk guard and in the status page's disk breakdown (`services\admin.py:238-264` counts only attachment rows). Raise the documented minimum disk for installs that turn Meetings on (suggested 40 GB).

**MT-6.3 "Deleted" is not true while backups hold the text. Major.** (design, comprehension, structural, implementation-readiness, inventive-catalyst)
- Risk: a deleted transcript lives on in database dumps for about four weeks, against a UI that says it is gone.
- Evidence: A6, nothing is hard-deleted (ARCH 755); dumps kept 7 daily plus 4 weekly (ARCH 663).
- Decision: meeting data is an exception to A6. Deleting a meeting really removes audio, transcript and minutes; accepted tasks remain as ordinary tasks. Any Delete button states exactly what it removes and that backups keep the text for the backup retention period. Suggested defaults: per-piece raw text kept 90 days; corrected transcript and minutes kept until the recorder or a project admin deletes them.

### Theme 7. Prompt injection and proposed tasks

**MT-7.1 The model must have no tools, and its output must never be trusted as identifiers. Blocker.** (all seven)
- Risk: anything said in a meeting, played into it, or planted in an uploaded file is attacker-controlled text. With no tools the worst case is misleading minutes and proposals. With a tool or a vendor-side search or fetch enabled, it becomes a way to send transcript content elsewhere. MD gives the model a file-reading tool in the same prompt as the transcript.
- Evidence: `MD\pipeline.py:149-150`, `181-182`.
- Decision:
  - Plain text in, JSON out. No tool use and no vendor-hosted search or fetch, for any provider. The output is never fed to anything that has tools.
  - A versioned proposal schema: title (1 to 255), description (suggested limit 4,000 characters), owner as a short reference from a list the server supplied, the spoken owner name, due date, the spoken date phrase, task list as a reference from a supplied list, one level of sub-task, priority, and one to three time ranges of evidence (required).
  - The model never sees or emits user IDs or email addresses. The server accepts only references it supplied; anything else becomes "unassigned" with the spoken name shown.
  - Type, status, labels, sprint and custom fields are never taken from the model.
  - A cap on proposals per meeting (30 to 40).

**MT-7.2 Accepting a proposal triggers side effects driven by model text. Major.** (design, codebase-details, comprehension, structural, inventive-catalyst, implementation-readiness)
- Risk: `create_issue` notifies the assignee, notifies anyone mentioned in the description (with immediate email carrying the task title in the subject), claims attachment tokens found in the text and runs the project's workflow rules. Speech can therefore cause notifications, links and rule actions.
- Evidence: `services\issues.py:626-658` (notably `531-539`, `635-656`); `jobs\email.py:80-84`; `automation.py:26-115`; mention and attachment tokens are plain text patterns (`core\markdown.py:22-23`). Markdown is already rendered with HTML off and remote images refused (ARCH 228-230), which closes image exfiltration.
- Decision: proposals are rows in their own table, never tasks, so nothing notifies, no rule fires and nothing is indexed until a person accepts. Accepting calls the normal `create_issue` path under the accepting person's own permissions, with the proposal row locked so a double click creates one task. Strip mention tokens, attachment tokens and links from model text before review. No "Accept all". Record on the proposal row which meeting a task came from and who accepted it; do not add a new value to the fixed `issue_events.kind` list (`models\issue.py:50-61`, `172`).

**MT-7.3 "A person accepts" does not say which person. Major.** (comprehension, structural, implementation-readiness)
- Risk: two people review at once and create duplicates, or nobody reviews and proposals sit forever.
- Decision: name the reviewers (suggested: the recorder and project admins). Unaccepted proposals are visible only to them. The meeting list shows "9 proposals waiting since 3 Dec". Say who may re-run a paid stage and who may delete.

**MT-7.4 Owner names and dates will often not resolve. Major.** (comprehension, design, implementation-readiness, inventive-catalyst)
- Risk: "Ramesh ji" or a Devanagari name does not match a Latin display name; "next Friday", "भोलि" or a Bikram Sambat date is turned into a confident calendar date. MD takes the meeting date from the file's modified time, which is wrong for an uploaded copy. Strict projects reject dates outside their range.
- Evidence: `services\issues.py:295-298`, `385-397`; `MD\server.py:781`; Bikram Sambat is a non-goal (ARCH 54).
- Decision: ask for the meeting date at upload. Show the spoken name beside a person picker, pre-filled only on exactly one match; never add a member automatically. Show the spoken phrase beside the proposed date ("Said: 'अर्को शुक्रबार'. Proposed: Fri 11 Dec 2026, counted from the meeting date"); leave the date empty when none was said; flag past dates. Show save errors per row so one bad row does not block the others. The AI may choose only from the project's existing task lists, default "No task list".

**MT-7.5 Recurring meetings will propose the same task every week. Nit.** (comprehension)
- Decision: either show "Similar existing tasks" on each proposal or state that the first version does not detect repeats.

### Theme 8. Trust in the transcript and minutes

**MT-8.1 A reader cannot tell AI text from what was said. Blocker.** (comprehension, design, inventive-catalyst, zoom-out)
- Risk: where speech-to-text is poor, the correction pass is guessing words. Readers quote the minutes as fact. There is no speaker separation, so "who said it" is inferred.
- Evidence: MD keeps the original and the translation side by side and asks the AI to mark doubt with "(as transcribed)" (`MD\pipeline.py:139-141`; `MD\prompt.md:12`).
- Decision: store three layers separately: raw output (never changed), corrected transcript, minutes. Show the corrected one under a fixed label, "Corrected by AI from an automatic transcript. It may differ from what was said", with a toggle to the raw text. Every decision and proposed task cites the pieces it came from; the server drops or flags items with no valid citation; the review screen shows the raw text and plays the audio while it is held. Minutes do not attribute a statement to a person unless marked as a guess. Minutes stay "Draft, not reviewed" until the recorder approves them.

**MT-8.2 Partial transcription failure is silent. Major.** (all seven)
- Risk: minutes are written from a transcript with holes and nobody is told.
- Evidence: MD writes "[failed: ...]" into the transcript, passes it to the AI and reports success unless every call failed (`MD\pipeline.py:134-141`).
- Decision: store ok or failed per piece. A stage fails if more than a set share of pieces fail (suggested: 5 %, or three in a row). Otherwise gaps are shown by time ("02:54 to 03:23 could not be transcribed", "7 of 125 pieces failed, about 3 minutes missing") with "Retry missing parts" that reuses saved pieces.

**MT-8.3 Names should come from Planwise, not from screenshots. Major.** (inventive-catalyst, implementation-readiness, comprehension)
- Decision: build a glossary automatically from member display names, project name, task list and phase names and labels, plus an admin word list, and feed it to the correction pass. This sends member display names to the AI vendor and must appear in the "what leaves" statement.

**MT-8.4 The language of the minutes is not stated. Major.** (comprehension, structural)
- Evidence: MD writes "Plain, simple English" (`MD\prompt.md:16`); the Planwise UI is English only (ARCH 751).
- Decision: choose per meeting or per project: English, Nepali, or as spoken.

**MT-8.5 The prompt cannot be reused. Major.** (codebase-details, structural, zoom-out, implementation-readiness)
- Evidence: `MD\prompt.md:1`, `13-14`, `19` (one company programme, two-team action tables, a covering mail, no due date, no task list, no structured output).
- Decision: write a new generic prompt and minutes layout with the schema in MT-7.1. Store the prompt version on every output.

**MT-8.6 People will expect to search what was said. Nit.** (comprehension, inventive-catalyst)
- Evidence: content search is a non-goal (ARCH 55, 556).
- Decision: state that minutes and transcripts are not searched in the first version. If that changes, search must follow the reading tiers in MT-9.2.

### Theme 9. Consent and who may read

**MT-9.1 The concept has no consent signal. Blocker.** (comprehension, zoom-out, design, inventive-catalyst, implementation-readiness, structural)
- Risk: capturing system audio on one person's computer bypasses the meeting app's own "recording" notice. Remote attendees do not know they are recorded or that their voice goes to two outside companies. External attendees have no Planwise account. This is a personnel and possibly a legal problem for the owner.
- Decision: Start is disabled until the recorder ticks "I have told everyone here that this meeting is recorded and sent to [speech-to-text provider] and [AI provider]", with the real names filled in. The tick is stored with the meeting and audited. The recorder picks attendees from the project's members; each gets a bell notification naming the recorder, the project and who can read the result, with a way to object. A visible recording indicator. A documented deletion route. No reviewer checked what Nepali law or company policy requires; the owner must confirm before real use. Software cannot obtain consent from people who are not Planwise users; write that down as a limit.

**MT-9.2 Who may read transcripts is undecided, and today's defaults are too wide. Blocker.** (all seven)
- Risk: under today's rules every project viewer and every global admin reads everything in a project. People who only file requests join as members. A verbatim transcript with frank remarks about named colleagues would be open to all of them.
- Evidence: every project read action is viewer-level (`registry.py:57-58`; ARCH 179); global admins are admins of every project (`policy.py:110-112`; ARCH 59); A21 says "The data isn't confidential" (ARCH 767).
- Decision, before the data model:
  - Minutes and decisions: project members, once the recorder publishes them. Decide whether viewers are included and whether the recorder may narrow the audience per meeting.
  - Transcript: the recorder, named attendees and project admins.
  - Audio: the recorder and project admins.
  - Each tier is its own registry action. Attendee access is a service-level rule like staged attachments (`attachments.py:164-171`) and needs its own tests and list filters.
  - State on the record screen that Planwise admins can read every meeting. Write an audit event on each transcript or audio read by a global admin.
  - Notification emails never carry minutes or transcript text (A13, ARCH 761).
  - Rewrite A21. Update the invite form's line that an admin "can see every project and manage people" (`PW\web\src\app\(app)\admin\page.tsx:112`).

### Theme 10. The permission for "a few senior members"

**MT-10.1 The role ladder cannot express it. Blocker.** (all seven)
- Risk: `min_role="admin"` admits every project admin, which the concept forbids. A new rank between member and admin has the same effect; above admin it is meaningless. A check written only in a service stays outside the generated permission tests that goal G3 relies on.
- Evidence: `Action(name, resource, min_role, write, allow_archived)` with a linear rank (`registry.py:30-31`, `40-46`); one rank comparison (`policy.py:204-228`); tests generated from `write` and `min_role` only (`tests\test_authz.py:165-190`; ARCH 170-173); membership is `project_members(project_id, user_id, role)` and nothing else (`models\project.py:82-91`).
- Decision: an optional `capability` field on `Action`, enforced in `authorize()`. Global admins pass. The grant is stored per project and per person (a flag on `project_members` or a small grants table), default off, given only by a global admin because it spends company money, and audited on grant and removal. Project admins do not get it automatically. Extend the generated matrix: member without the grant gets 403; project admin without the grant gets 403. In the document, add a second small "Capabilities" table instead of a fifth role column. Never use the word "senior" in the UI; call it "People who can record meetings".
- Owner questions: is the grant per project (as the concept's "in a project" suggests) or company-wide; may a project admin hand it out.

### Theme 11. Scope, switches and the assistant

**MT-11.1 "Off until keys are entered" hides a state table. Blocker.** (comprehension, structural, implementation-readiness, codebase-details)
- Risk: saving or testing a key turns the feature on for everyone; pausing the feature means deleting the key. With two independent keys there are four combinations and none is defined. Adding "meetings" to the existing per-project modules list turns it on in every project, because a missing key counts as on.
- Evidence: `services\projects.py:35-50`.
- Decision: four separate levels: key set; feature enabled (a separate explicit switch per feature); project switch (default off for this module); person grant. Saving a key never switches a feature on.

| Speech-to-text key | AI key | Meetings | AI drafting |
| --- | --- | --- | --- |
| none | none | off | off |
| none | set | off | available |
| set | none | off (no transcript-only mode; the raw transcript is declared poor) | off |
| set | set | available | available |

  Store provider and model on every output. A provider switch applies to new jobs only.

**MT-11.2 The concept bundles nine or ten separable parts. Major.** (structural, zoom-out)
- Risk: the three riskiest parts for infrastructure (browser recorder, key screen, four providers) are built before the one question that decides the feature's value is answered.
- Decision: split and order as in section 4.

**MT-11.3 The drafting assistant is a different trust and cost flow. Major.** (zoom-out, structural, comprehension, design, implementation-readiness, codebase-details)
- Risk: "AI assistant" suggests a chat window; the concept describes two buttons. Any member could send task text outside and spend money, where Meetings is limited to a few named people. A slow AI call made inside an API request holds the request's database transaction; past 60 seconds Postgres cuts it and the request fails. Seven concurrent drafts exhaust one process's connection pool.
- Evidence: one transaction per request (`policy.py:48-59`); 60-second idle limit (`roles.sql:19`); pool of 5 plus 2 per process (`config.py:55-56`).
- Decision: name the buttons "Draft description with AI" and "Suggest sub-tasks with AI". State the minimum role and a per-person daily limit. Print under each button what is sent ("this task's title and description"). Output goes into the editor as a draft the person saves; the server never saves it. No database transaction is held across the call; hard timeout (suggested 45 seconds) and a concurrency limit. Path: see D7.

**MT-11.4 "Port" overstates reuse, and meet-desk has features the concept does not mention. Nit.** (zoom-out, structural, codebase-details)
- Evidence: mail drafting (`MD\server.py:952`), PDF, an Excel tracker (`1375`), work items merged across meetings (`411`), transcript search (`1211`), clip cutting (`1239`), Windows DPAPI key protection (`84-95`), thread-per-job, JSON state files, a localhost-only guard.
- Decision: list these as out of scope. Mail drafting conflicts with A13.

**MT-11.5 Terms in the concept that mislead. Nit.** (comprehension)

| Term in the concept | Problem | Suggested wording |
| --- | --- | --- |
| AI assistant | Implies chat | "Draft with AI" buttons |
| A few senior members | An HR word, not a permission | "People who can record meetings" |
| Task list | Reads as "the list of tasks"; it is a Planwise object | "Task list (the named group under a phase)" |
| Owner | Planwise says Assignee; Owner is a phase field | Assignee |
| Cleans the transcript | Hides rewriting | "AI-corrected transcript" |
| Meeting | The event, the audio file, or the record | One meaning; call the file "recording" |
| Optional, off until keys are entered | Blurs having a key with being on | See MT-11.1 |

### Theme 12. Cost

**MT-12.1 Cost has no meter, no cap and no owner. Blocker.** (all seven)
- Risk: the bill grows from retries, "Rewrite minutes", drafting by every member and doubled speech-to-text calls. The admin sees none of it in Planwise and learns from the invoice. A cap hit after a 90-minute recording wastes the meeting. In MD a retry after a mid-way failure pays for all speech-to-text again, and one call can be retried up to six times.
- Evidence: no usage is stored anywhere in either codebase; `MD\pipeline.py:96-112`, `124-125`; `MD\server.py:726-738`; ARCH 784 ("The software is all free").
- Decision:
  - One usage record written by the provider layer: one row per vendor call with meeting, stage, person, project, provider, model, audio seconds, tokens in and out, and a price snapshot.
  - Caps in units, not currency: maximum minutes per meeting, audio-hours per month (suggested default 20), drafting calls per person per day. Ship no price table; prices for five vendors go stale.
  - Reserve each stage's upper bound against the monthly budget before the stage runs, and settle with the usage the vendor reports. The upper bound is known in advance: audio seconds before speech-to-text, input size plus a capped output before the AI.
  - Show a pre-flight line before Start and before processing an upload: "This 92-minute file uses 92 of your 1,200 minutes".
  - A meeting that would exceed the cap waits as "Monthly limit reached", with "Run anyway" for the admin. It is not "failed".
  - Money is shown only as an estimate from rates the admin types in, with a "last checked" date.
  - Admin page: usage by month, project, person and meeting; warning at 80 % through the existing banner. When Valkey is down, AI limits fail closed.
- Cost per meeting-hour is given as a formula in section 6. No reviewer verified any vendor price.

### Theme 13. Failure visibility and operations

**MT-13.1 No failure states are defined for the user or the admin. Blocker.** (all seven)
- Risk: users see a spinner forever. The admin cannot tell a bad key from a rate limit from an outage. MD shows raw exception text and names a specific vendor product in messages; Planwise requires every error to be plain English with a next step.
- Evidence: `MD\server.py:762`; `MD\pipeline.py:155`, `184`; `PW\api\app\core\errors.py:1-6`; the status page has exactly five checks (`services\admin.py:339-347`).
- Decision:
  - Fixed stages shown as ticks: Saved, Audio prepared, Transcribing (n of N), Correcting, Writing minutes, Proposing tasks, Ready to review.
  - A text and a screen for each of: some parts failed; transcript done but minutes failed (retry does not pay for speech-to-text again); key rejected; limit or credit used up; provider unreachable; reply not usable (retried once automatically); interrupted by a restart; cancelled; waiting for budget.
  - The recorder sees "Ask <admin name>" with a reference number. The admin sees the sanitised provider reply.
  - A key rejection (401 or 403) pauses the whole queue with one alert, as SMTP login errors do (ARCH 533).
  - A sixth status-page check, "Meetings and AI": key state, last success, last error class, queue length, oldest job, stuck jobs, usage against the cap. The existing hourly alert picks up a new check automatically (`jobs\email.py:262-290`).
  - An admin list of all meeting jobs with Retry, Cancel and Delete audio.
  - A retry never overwrites human-edited minutes or accepted proposals.
  - New notification kinds "meeting ready" and "meeting failed" for the recorder; `notify()` accepts only six kinds today (`services\notify.py:22`, `80`).

**MT-13.2 Nothing links an upload, its job and its vendor calls. Major.** (codebase-details)
- Risk: request IDs exist only per HTTP request; worker log lines have none. A worker killed for memory leaves the row "running" and the cause visible only through `docker inspect`. Logs rotate at 20 MB times 5 per service.
- Evidence: `core\middleware.py:43-79`; `docker-compose.yml:6-10`.
- Decision: every log line for a meeting carries meeting ID, stage, attempt and piece number. Store the vendor's request ID and HTTP status per call. The meeting row, not the log, is the record an admin reads later.

**MT-13.3 Egress is an unenforced claim today. Major.** (design, structural, inventive-catalyst, codebase-details)
- Risk: goal G10 promises a short outbound list, but all containers share one bridge network with outbound access. After this feature the statement is both broader and still unenforced.
- Evidence: `docker-compose.yml:281-285`; ARCH 46.
- Decision: vendor calls leave from the worker tier only (subject to D7). The HTTP client talks only to the configured hosts, HTTPS only, no redirects. Add a test that with the feature off no outbound call is possible, and a test that every provider host in code appears in the document's table.

### Theme 14. Documents, migration and tests

**MT-14.1 The documents state the opposite of this feature in many places. Blocker.** (all seven)
- Risk: the build proceeds against rules that still read as binding, and the published claims become false.
- Evidence and decision: see section 7. Record each reversal as an owner decision before coding. `docs\requirements.md:7` ("no third-party SaaS") is the owner's brief kept word for word; do not edit it, add a dated amendment.

**MT-14.2 `architecture.md` is already out of step with `main`, and its section numbers are cited from code. Major.** (structural, design, codebase-details, comprehension, inventive-catalyst, implementation-readiness)
- Risk: meeting tables and permissions get documented on a stale base. Renumbering breaks comments in code.
- Evidence of drift: ARCH 98 says Postgres 16.16 and `docker-compose.yml:33` runs `postgres:19.0-trixie` (raised by five reviewers); ARCH 50 and 756 say there are no sub-tasks, while `models\issue.py:129-132` and `registry.py:149-174` have them; the data-model diagram (ARCH 259-482) lacks about ten tables; ARCH 161-162 show `lookup=` and `owner_rule=` that `registry.py:40-46` does not have; the task table (ARCH 520-526) lacks the hourly `status_alerts` task; ARCH 751 cites A22, which does not exist. Section numbers are cited at `registry.py:1`, `attachments.py:1`, `Caddyfile:1`, `docker-compose.yml:1` and `106`, `csp.ts:2`.
- Decision: reconcile first. Never renumber; add sub-sections at the end of each section only (4.7, 4.8, 6.3, 9.8) and continue the A, O and risk rows in place. Put the feature design in its own `docs\meetings.md`; keep `architecture.md` for cross-cutting rules with pointers.

**MT-14.3 Migration and rollout. Major.** (implementation-readiness, codebase-details)
- Risk: an older release running against the new schema, and upgrades arriving mid-job.
- Evidence: migrations are additive-only and rollback means running the old code (ARCH 634-640); current head is `0003`; `notifications.kind` is free text (`models\notification.py:44`).
- Decision: one additive migration with new tables and defaulted columns only; no new values in existing CHECK lists; a `feature_disabled` entry in the error catalogue; job state in Postgres so a rollback leaves meetings paused, not lost. Check that the old web code tolerates unknown notification kinds (not verified).

**MT-14.4 Tests without live keys. Major.** (implementation-readiness, design, inventive-catalyst)
- Decision: fake speech and AI providers selectable only in the test environment, able to simulate 429, 500, timeout, bad JSON, truncation and a bad key. Recorded request and response fixtures per provider. A generated 65-second tone that must yield three pieces. Browser tests with fake media devices. The memory gate (`scripts\check-memory.sh`, 2,200 MB) measured while a 60-minute sample is processed with vendors stubbed. A manual live smoke script run by the owner before release.

### Nits found in passing

- **MT-N1.** Caddy's `26MB` is probably 26,000,000 bytes while the API allows 27,262,976 and the service 26,214,400, so a file between 24.8 and 25 MiB would be refused by Caddy with its own error page. Inferred from Caddy's size syntax, not tested. Write `26MiB`. (codebase-details)
- **MT-N2.** Temporary `tmp/*.part` upload files are included in backups today (`planwise-backup:165-169`). (codebase-details)
- **MT-N3.** `job_runs` rows that never finish are never pruned (`jobs\tasks.py:40-45`). (codebase-details)
- **MT-N4.** A7 still says there are no sub-tasks (ARCH 756) while the UI has them (`planning-panels.tsx:54-92`). (comprehension)
- **MT-N5.** Inferred, not tested: the existing attachment upload route holds its database transaction while the body streams (`collab.py:87-97`), the same exposure as MT-11.3. (design)
- **MT-N6.** Reports and the demo branch sit inside "Goals and non-goals" (ARCH 62-70); do not add a third block there. (structural)

## 4. Recommended split and order

| Part | Content | Depends on | Sends data out |
| --- | --- | --- | --- |
| P0 | Run real Nepali recordings through the existing meet-desk unchanged; measure quality, call latency, cost inputs and the proxy path from the VM (MT-1.1). Reconcile `architecture.md` with `main` (MT-14.2). Record the owner decisions in sections 2 and 9. | none | no (meet-desk already does) |
| P1 | Outside-services settings: encrypted key store, enabled switches, admin screen, audit, status check, post-restore switch-off, first version of the outbound table | P0 | only "Test" |
| P2 | AI provider layer, usage record and caps, fake providers | P1 | yes |
| P3 | Drafting buttons (description, sub-tasks) | P2 | yes |
| P4 | Recorder grant and per-project switch | P1 | no |
| P5 | Media intake: resumable pieces, meeting record, media volume, retention sweep, consent tick. File upload first; browser recorder second | P4 | no |
| P6 | Speech-to-text layer and the transcription job: ffmpeg, job state, worker placement | P1, P5, usage record from P2 | yes |
| P7 | Corrected transcript (if kept), minutes and decisions, proposals | P2, P6 | yes |
| P8 | Proposal review and task creation | P7 | no |

P0 is a go or no-go gate: if Nepali minutes are not usable, P4 to P8 are not built. Documentation and operations are not a final part; each part delivers its own rows of the outbound table and its own backup and status-page changes.

Zoom-out proposed a smaller first release that is a strict subset of the above: a named person pastes or uploads a transcript; one AI call returns minutes, decisions and proposals; the same review screen accepts, edits or drops each. It needs no ffmpeg, speech-to-text or audio, and nothing in it is thrown away later. It does not by itself serve Nepali meetings unless someone transcribes them, so it is a stepping stone, not the goal.

## 5. Outline of the "what leaves the server" statement

Keep one master copy in a new ARCH section 4.7; G10 and the README point to it. The admin screen shows a live version generated from the provider settings, so it cannot drift. Show it in three places: the admin enable screen (ticked to enable), the record screen (short form), and an "About meetings and AI" page linked from each project where the feature is on. Each meeting page shows which companies processed that meeting.

Vendor retention and training use are not asserted here. For each vendor the owner must read the terms and record the answer, a link and the date checked.

| Data item | Destination | When | Who triggers it | Kept by the vendor | Kept on the Planwise server |
| --- | --- | --- | --- | --- | --- |
| Meeting audio, the whole meeting in short pieces | Speech-to-text vendor (Sarvam first) | Transcription stage | The named recorder or global admin who starts processing | Owner must verify | For the review window only; never backed up |
| Language hint and model name | Speech-to-text vendor | Same | Same | Owner must verify | n/a |
| Raw transcript: everything said, including names | Chosen AI vendor | Correction stage, automatic | The same recorder, indirectly | Owner must verify | To decide (suggested 90 days) |
| Corrected transcript | Chosen AI vendor | Minutes and proposals stage | Same | Owner must verify | Until deleted |
| Context sent with the prompt: meeting title, date, attendee names, recorder's notes, project name, member display names, task-list names, glossary | Chosen AI vendor | Same stages | Same | Owner must verify | Already in the database |
| Task title, description and the person's instruction | Chosen AI vendor | When someone presses a Draft button | That person | Owner must verify | Draft kept only if saved |
| API key | The vendor it belongs to | Every call; "Test" | The job, or a global admin | n/a | Encrypted in the database |
| Server address, time and size of each call | Both vendors | Every call | Unavoidable | Owner must verify | Usage record |
| Screen video or screenshots | Not sent | | | | Not stored |
| Emails, password hashes, attachments, comments, other projects | Not sent | | | | |
| Anything from the browser to a vendor | Not sent (CSP `connect-src 'self'`) | | | | |
| Encrypted backup, now holding transcripts, minutes and encrypted keys but not audio | GitHub (existing) | Nightly | Automatic | Per backup retention | Last 2 |
| Notification email, never minutes or transcript text | SMTP (existing) | On events | Automatic | n/a | n/a |

Each row of context is a design choice; sending less context means fewer rows. A plain-language version for a manager, avoiding the words API, model and token:

> **When Meetings is on**, and only when someone presses Record or uploads a recording:
> - The **sound of that meeting**, cut into short pieces, is sent to **[Sarvam AI]** to be turned into text.
> - That **text**, the meeting name, the notes the recorder typed and **[the names of this project's members]** are sent to **[AI company]** to correct the text, write minutes and suggest tasks.
>
> **When someone presses "Draft with AI"** on a task, that task's title and description are sent to **[AI company]**.
>
> **Nothing else leaves:** no other tasks, comments, files, email addresses or passwords.
>
> These companies keep and use what they receive under their own terms **[links]**. Planwise cannot delete it from their systems.
>
> On our server the recording is deleted after **[N days]** and is not included in backups. Minutes and transcripts are kept and backed up.
>
> Switched on by **[name]** on **[date]**. A Planwise admin can switch it off at any time.

## 6. Numbers

Bit rates and piece length come from meet-desk's own settings. Everything marked (est.) is an estimate to be measured in P0.

| Item | 1 hour | 2 hours |
| --- | --- | --- |
| Browser recording as meet-desk makes it (video 500 + audio 64 kbit/s) | 253.8 MB | 507.6 MB |
| Audio-only Opus at 64 kbit/s | 28.8 MB | 57.6 MB |
| Audio-only Opus at 24 kbit/s | 10.8 MB | 21.6 MB |
| Extracted WAV, 16 kHz mono 16-bit | 115.2 MB | 230.4 MB |
| 29-second pieces | 125 | 249 |
| Speech-to-text calls, one pass / two passes | 125 / 250 | 249 / 498 |
| Peak temporary disk, ported as is (video) | 484 MB | 968 MB |
| Peak temporary disk, compact master and batched pieces (est.) | | about 90 MB |
| Raw transcript, original only (est.) | 24k to 46k tokens | 48k to 92k tokens |
| Speech-to-text wall-clock, 4 in parallel, 3 to 8 s per call (est.) | 1.6 to 8.3 min | 3.1 to 16.6 min |
| Total processing time (est.) | | 15 to 50 min |

Limits these must fit: worker 384 MB with memory-backed `/tmp`; container limits total 3,296 MB on a 4 GB VM (postgres 1 g, valkey 96 m, api 768 m, worker 384 m, web 384 m, caddy 128 m, backup 512 m); request body 1 MB (26 MB on one path); body read within 2 minutes; 120 writes per person per minute; uploads refused under 5 GiB or 10 % free; 20 GB disk shared with PostgreSQL, attachments, images, swap and local backups.

Whether one AI call holds a two-hour meeting: estimated input 51k to 126k tokens with member list, task lists and open task titles; output 3k to 6k. That fits a 200k-token window, not reliably a 128k one. The correction pass is the part forced into windows by output limits (MT-4.3). Model window sizes and output caps were not verified.

Cost per meeting-hour, as a formula. No price was verified; the owner must check current prices and the product stores them as admin-entered numbers.

- Speech-to-text: price per audio hour for the transcribe endpoint, plus the translate endpoint's price if the second pass is kept. Check whether the vendor rounds each request up to a billing unit.
- AI with a corrected transcript: about (0.055 to 0.120) x input price per million tokens + (0.026 to 0.051) x output price per million tokens (est.).
- AI without a corrected transcript: input 27k to 68k tokens, output 3k to 6k (est.).
- Total: (speech-to-text + correction + minutes) x (1 + retry share).

## 7. Document statements that must change

`PW\docs\architecture.md`:

| Lines | What it says | Change |
| --- | --- | --- |
| 15 | "fully self-contained and free" | Qualify |
| 29, 851 | No telemetry leaves the VM | Still true; place beside the new statement so the two are not confused |
| 39-46 (G3, G4, G5, G8, G10) | Rules on every route and job; fits 4 GB; 24-hour loss limit; admin learns within a day; outbound list | Include the new routes and job; re-measure; say audio is not covered; add failed jobs, bad key, cap reached; rewrite G10 and keep it testable for the default install |
| 50, 55, 57, 59 | Non-goals: sub-tasks, content search, no server-side file processing, admin limits | Correct or add an exception |
| 76-120 | Runtime diagram, images, memory table, connection count | Add vendors, the media volume, any new worker; fix the Postgres version; new totals |
| 127, 129, 602-610 | Secrets only from the environment; never-logged list; key table | Rewrite; add the encryption key; extend the list |
| 146 | Browser calls only `/api/v1` | Add: the browser never calls a vendor |
| 156-186 | Roles, action example, tests, permission table | Capability table; new read paths |
| 194-197, 209-224 | Session rules; write limit; body limits; file types; disk guard | Recording across timeouts; piece uploads; meeting route and caps; O6 carve-out |
| 228-241 | Markdown; `microphone=()`; "the server never fetches URLs" | AI text goes through the same sanitiser; rewrite 236 and 241; keep `connect-src 'self'` as a tested rule |
| 251-504 | Database roles, diagram, constraints, indexes | New tables |
| 512-536 | Worker, periodic tasks, notifications | New 6.3; retention and stuck-job sweeps; new notification kinds; never minutes text in email |
| 659-676 | Backup contents, retention, restore steps | Audio excluded; keys and transcripts in the dump; restore switches outside services off |
| 692-714 | Logged and never-logged lists; "five checks"; disk formula | Extend; sixth check; add media |
| 735, 743 | Audits; 2.2 GB memory gate | ffmpeg is outside `pip-audit`; re-measure |
| 751-767 | A2, A3, A4, A6, A7, A12, A13, A14, A21; dangling A22 | Exceptions and fixes; new A-numbers |
| 771-788 | Risk register; "The software is all free" | New rows: vendor change, vendor retention, cost, Nepali quality, spoken-text injection, disk, consent, key in backups; rewrite the cost line |
| 792-835 | Phases, open items (O6), glossary | New phases, O-numbers and terms |

`PW\README.md`: line 3 (no outside services at run time; make it conditional on the feature being off), 12-20 (user guide), 29-31 (worker; "PostgreSQL 16"), 37 (20 GB disk), 66 (memory figure), 79-85 (`.env` settings), 94-123 (what is backed up; what a restore does), 141 (no outside contact; replace with the short table and a link), 142 (secrets live only in `.env`).

Others: `PW\docs\requirements.md:7` (dated amendment, not an edit); `PW\docs\ops.md` lines 7, 11, 31, 42, 52, 56, 72-77 plus a new section the status page can link to; `PW\deploy\caddy\Caddyfile:20`; `PW\docker-compose.yml` (volume, limits); `PW\scripts\upgrade.sh:37`, `46`.

Where new topics belong: outbound data flows in a new 4.7; spoken text as untrusted input in a new 4.8 (there is no threat list today; add a short one there); key storage in 9.1 and section 5; the permission in 4.1; the job in a new 6.3; retention in 6.3, 9.4 and 9.7; cost in section 13 and the 9.6 check. Consent has no home in the existing structure; put it in the feature document with an assumption row and an open item for the owner's legal check.

## 8. Alternatives weighed and rejected

| Alternative | Why rejected | Lenses |
| --- | --- | --- |
| Port meet-desk as it is | Process-local state, a command-line AI with a desktop sign-in, Windows-only key protection, temporary files that exceed worker memory | all |
| Run the pipeline as one long job, or as a periodic task inside `tick` | 600 s timeout, 60 s transaction limit, heartbeat stall, the 1,800 s re-claim that pays twice, dies on upgrade | all |
| A thread inside the existing worker | Shares the 384 MB limit; one failure takes both down | structural |
| A compose profile started only when the feature is on | Needs a server edit, against "admin turns it on in a screen" | structural, codebase-details |
| Reuse `job_runs` for meeting stages | Keyed for once-per-period tasks, three attempts, one transaction, rows pruned after 90 days | design, structural |
| Raise the attachment upload limit and send the file in one request | 2-minute body timeout, no resume, the 12-type file check, a second copy of the 26 MB special case | codebase-details, implementation-readiness, structural, inventive-catalyst |
| Store audio as ordinary attachments | Backed up to GitHub, viewer-downloadable, swept after 24 hours while staged, counted against a tight disk, 25 MiB cap | all |
| Audio on the attachments volume with a backup exclusion rule | One missed pattern puts audio off-site; an unmounted volume cannot be included by mistake | structural, inventive-catalyst |
| Keep audio on the server indefinitely, as meet-desk does | Largest privacy exposure and disk cost, for a re-transcription that may never happen | zoom-out, comprehension, inventive-catalyst |
| Delete audio the moment transcription succeeds | Nobody could check a doubtful AI-corrected line during review (zoom-out argued for this; see D5) | comprehension |
| Keep video and send frames to the AI for names | 9 to 18 times the storage, screen contents leave the server, needs image input from every vendor; the member list is a better name source | design, comprehension, structural, inventive-catalyst, codebase-details |
| Extract audio in the browser from an uploaded video | Decoding an hour in memory needs over 1 GB; a WebAssembly ffmpeg is a large download and likely conflicts with the script policy (assumption) | inventive-catalyst |
| Plain-text keys in the database, relying on backup encryption | Exposed in safety dumps, to the backup role and to any SQL read or export | design, inventive-catalyst |
| Derive the encryption key from `PLANWISE_SECRET_KEY` | Rotating that secret costs nothing today; afterwards it would destroy the stored keys | design, codebase-details, inventive-catalyst |
| An external secrets manager | Memory budget and operating burden for a part-time admin | design |
| Four vendor SDKs, or one multi-provider library or proxy | Dependency weight and churn in an audited image shared by three services; an extra container does not fit the memory budget | all |
| Vendor-native structured output or tool calling | Differs per vendor and changes; tool calling is the path MT-7.1 closes | inventive-catalyst, design |
| Calling vendors from the browser | Exposes the keys and breaks `connect-src 'self'` | design |
| A fourth project role ("recorder", "lead", "senior member") | Roles are one linear rank; recording is not a level between member and admin; it would change the role CHECK and every matrix test | all |
| Tie recording to Project admin | Lets every project admin record, which the concept forbids (zoom-out proposed it as the simplest first step; see D3) | comprehension, structural |
| Enforce the grant only in a service | Stays outside the generated tests that G3 relies on; acceptable only with a hand-written test if the owner wants no registry change | codebase-details |
| Create proposals as real tasks in a "Proposed" status | They would appear on the board and in My Work, send notifications, fire rules and be visible to all roles | comprehension, inventive-catalyst |
| An "Accept all" button | Removes the human check the concept relies on; turns one injected instruction into many tasks | all |
| Let the model emit user IDs | Injection and privacy | implementation-readiness |
| One AI call for the whole corrected transcript | Output caps and truncation | implementation-readiness |
| Show only the corrected transcript, or only the raw one | The first hides AI rewriting; the second is expected to be unreadable for Nepali | comprehension |
| Minutes stored as Pages, recordings as Documents | Any member can edit Pages; both lose the link to transcript, proposals and reading tiers; transcripts exceed the 100 KB text limit | comprehension, design |
| Consent shown only as a banner inside Planwise | Remote attendees are not looking at Planwise | comprehension |
| A built-in price table, or caps in currency | Stale within months across five vendors | comprehension, inventive-catalyst, zoom-out |
| A long-lived recording token that outlives the session | Weakens the session rules; IndexedDB buffering loses nothing without it | inventive-catalyst |
| Run a speech model on this VM | 2 vCPU and 4 GB will not do it in useful time (assumption, not measured) | inventive-catalyst |
| Add a "Meetings" section in the middle of `architecture.md` | Renumbers sections that code comments cite | structural |
| Do not build it; leave meet-desk as the only tool | It is single-user and depends on a desktop sign-in on the owner's PC, so other people cannot use it | zoom-out |
| Vendor batch transcription for whole files | Not rejected on merit; could not be verified. Check in P0 | implementation-readiness, zoom-out |

## 9. Not verified: the owner must check

- Whether Sarvam's `saarika:v2.5` recognises Nepali at all, which language code to send, its rate limits, billing units, accepted audio formats and whether it has a batch endpoint.
- Every vendor price, and so the cost per meeting-hour.
- Each vendor's retention, training-use and data-location terms, and whether each serves the company's country.
- That OpenAI, xAI and Gemini accept one chat request format, and the context windows and output caps of the models considered.
- What Nepali law and company policy require for recording staff and for sending recordings to outside vendors. One reviewer notes the existing prompt suggests a regulated business, so this likely needs security or compliance sign-off.
- Whether the VM sits behind the same TLS-inspecting proxy as the owner's desktop.
- Which browsers the company uses; system audio capture is believed to work only in desktop Chromium.
- That tmpfs counts against the container memory limit; ffmpeg's size, speed and memory on long files; the memory of a second idle worker; free disk actually available on the VM.
- Whether `admin.export` would include a new settings table.
- Whether the old web code tolerates unknown notification kinds.
- Tokens per Devanagari word, words per hour, call latency and processing time.

## 10. Decisions needed from the owner before a design is drafted

1. Is the P0 Nepali quality test a hard gate, and what counts as "good enough" (MT-1.1).
2. Keys in the database with the conditions in MT-2.1 and MT-2.2, or in `.env` (D1).
3. Second worker or one worker, decided by a measured memory figure (D2).
4. The recorder grant: per project or company-wide; who hands it out; whether project admins have it by default (D3, MT-10.1).
5. Fixed provider hosts only, or an admin-entered address later for a local provider (D4).
6. Audio only, with no video or screenshots (MT-5.4).
7. Audio retention on the server; whether deleting text is real deletion; acceptance that deleted text stays in backups for the backup retention period (D5, MT-6.2, MT-6.3).
8. Who may read minutes, transcript and audio; whether viewers read minutes; who may accept proposals, re-run a paid stage and delete a meeting (MT-9.2, MT-7.3).
9. The consent rule and who confirms it per meeting (MT-9.1).
10. One or two speech-to-text calls per piece; whether a corrected transcript is stored (MT-3.4, MT-4.3).
11. Language of the minutes (MT-8.4).
12. Whether Meetings requires both keys; the four switch levels (MT-11.1).
13. The drafting assistant: minimum role, daily limit, order of delivery and call path (D7, MT-11.3).
14. Monthly cap and what happens when it is reached (MT-12.1).
15. Browser recorder in the first release or after file upload (D6); maximum duration and file size (MT-5.1).
16. Whether a recording tab may keep a session alive up to the 8-hour limit (MT-5.5).
17. Minimum disk size for installs that turn Meetings on (MT-6.2).
18. The reversals of G10, A6, A21, O6, the "secrets only in `.env`" rule and `requirements.md:7`, each recorded as an owner decision (MT-14.1).

## 11. Decisions taken (2026-12-04)

The owner answered the first questions and then asked for the rest to be decided during the build ("don't ask anymore questions do what is relevant"). The numbers match section 10. What was built is described in `docs/meetings.md` and `docs/architecture.md` section 18.

1. **Not a gate.** The owner asked for the feature to be built for company use. Nepali goes through Sarvam (`ne-IN`) plus an AI correction pass. Accuracy on real recordings is still unmeasured and is stated as such in `docs/meetings.md`.
2. **Keys in the database**, encrypted under a key derived from `PLANWISE_SECRET_KEY`, never returned, entered by a Planwise admin. A key that cannot be decrypted switches the feature off.
3. **One worker.** Meeting work runs in slices of at most 150 seconds on the existing worker, so other jobs are not starved. No memory figure was measured on a 4 GB VM.
4. **Company-wide grant**, handed out by Planwise admins on the People screen. Planwise admins always have it; project admins do not get it by default. Project membership (member role) is also required.
5. **Fixed hosts only.** No admin-entered address.
6. **Audio only.**
7. **Audio kept 14 days** by default (admin sets 0 to 90). Deleting a meeting is real deletion; the text stays in database backups until they are replaced, and the delete dialog says so. Recordings are never in backups.
8. **Everything about a meeting needs the grant plus the member role:** reading, accepting, re-running and deleting. Viewers and people without the grant see nothing.
9. **Consent:** the person who starts the recording ticks a box naming the two services; who and when is stored and audited. The legal check is the owner's.
10. **One speech-to-text call per piece.** The corrected text is stored beside the text as first heard, and both are shown.
11. **Minutes in English or Nepali**, chosen per meeting.
12. **Meetings needs both keys; AI drafting needs only the AI key.** Switch levels: keys (server), grant (person), Meetings tab (project).
13. **Drafting assistant:** member role plus the grant, 30 drafts per person per day by default, delivered together with Meetings, through the same provider layer.
14. **Monthly cap of 40 audio hours** by default; new recordings are refused when it is reached.
15. **Browser recorder and file upload both in the first release.** At most 3 hours and 600 MB per meeting.
16. **Yes.** While a recording runs, the tab reports activity every few minutes, so the 30-minute idle limit does not end it. The 8-hour limit still applies.
17. **No minimum disk size was set.** The existing free-space rule (5 GB or 10 %) refuses new recordings; `docs/ops.md` gives the per-hour figures.
18. **Recorded** in `docs/requirements.md` (amendment), `README.md` and `docs/architecture.md` section 18.

Not done from the review: a measured Nepali quality test, a memory measurement on the target VM, and Claude's server-side refusal fallbacks.
