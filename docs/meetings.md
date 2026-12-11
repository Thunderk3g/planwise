# Meetings and AI (optional)

Planwise can record a meeting, write the minutes, and propose tasks from what was said. It can also draft a task's description or suggest its sub-tasks. All of this is **off until a Planwise admin enters keys** for two outside services. With no keys, Planwise sends nothing anywhere and none of these screens appear.

This is the one part of Planwise that uses services outside your server. Read "What leaves the server" before switching it on.

## What it does

1. Someone opens a project's **Meetings** tab and chooses **Record meeting** or **Upload recording**.
2. They name the meeting, choose the language spoken (Nepali, Hindi, English, or mixed), and tick a box confirming that everyone in the meeting knows it is being recorded and agrees.
3. The browser records sound only. It can record the room through the microphone, or an online meeting in a browser tab together with the microphone. No picture is kept.
4. When the recording stops, the worker turns it into text, corrects the text, writes the minutes, and lists the tasks it heard. An hour of meeting takes roughly five to ten minutes.
5. The meeting page shows the minutes, the decisions, the text of what was said, and the **proposed tasks**. A person checks each proposal, changes the title, owner, due date, task list or priority, and then chooses **Create task** or **Drop**. Nothing becomes a task by itself, and there is no "accept all".

On a task page, people with access also get **Draft with AI** (description) and **Suggest with AI** (sub-tasks). Both produce a draft. Nothing is saved until the person saves it.

## Switching it on

Go to **Admin, Meetings and AI**. Only Planwise admins can open it.

| Card | What to enter | Services |
|---|---|---|
| Speech to text | Service, model (optional), API key, and for Sarvam how speech is written down | Sarvam (default, model `saaras:v4`), OpenAI, Groq |
| AI writing | Service, model, API key | Claude (default model `claude-opus-5-5`), OpenAI, Gemini, Grok, Sarvam (default model `sarvam-105b`) |

* **Meetings** needs both keys. **AI drafting** on tasks needs only the AI key.
* For OpenAI, Gemini, Grok and Groq there is no default model: enter the model name from that service's own documentation.
* **Test** sends one very small request with the saved key (one second of silence, or a one-line question) and says what the service answered.
* **Remove key** deletes the key and switches that part off.
* To change to another service, choose it and enter that service's key. One service is used at a time for each card.
* If the server reaches the internet through a proxy, set `HTTPS_PROXY` in `.env` and run `docker compose up -d`.
* If the company network inspects HTTPS traffic (Cisco Umbrella, Zscaler and similar), put its root certificate in `deploy/ca` and restart `api` and `worker`. Without it, **Test** says the connection is not trusted.

## Who can use it

* Planwise admins, always.
* People an admin allows on **Admin, People** with **Allow Meetings and AI**.

They must also be a member (not a viewer) of the project. Everyone else never sees the Meetings tab or the AI buttons, and the server refuses their requests. A project admin can hide the Meetings tab for a project in its Settings.

## What leaves the server

| When | What is sent | To |
|---|---|---|
| A meeting is processed | The sound, in 29-second pieces, with the project's name and the names of its active members (so names are spelled correctly) | The speech-to-text service |
| A meeting is processed | The text of the meeting, the meeting's name and date, the names of the project's active members and of its task lists | The AI service |
| Draft with AI, Suggest with AI | That one task's title, description, task list name and existing sub-task titles | The AI service |
| Test | One second of silence, or a one-line question | The service being tested |

Nothing else is sent: no other tasks, comments, files, email addresses or passwords. The AI service is never given tools, so it cannot read or change anything in Planwise; text goes out and text comes back.

The addresses of the services are fixed in the code (`api/src/Planwise.Api/Outside/`). An admin chooses from that list and cannot type an address, so the server cannot be pointed at an arbitrary host.

What each service does with the sound and text (how long it keeps them, whether it uses them to train models, which country they are processed in) is set by **your agreement with that service**, not by Planwise. Check this before recording anything confidential.

## Consent and the law

Planwise makes the person starting a recording tick a box saying that everyone present knows and agrees, and it records who ticked it and when (the audit trail shows `meeting.created`). It cannot check that the statement is true. Whether recording is allowed, and what notice or consent is needed, depends on your country's law and your company's policy. Decide this before people start using the feature.

## Keys

* Keys are entered in the admin screen, not in `.env`.
* They are stored in the database, encrypted with a key derived from `PLANWISE_SECRET_KEY`.
* They are never shown again: the screen shows only the last four characters, who saved the key, and when. Saving or removing a key, and changing the limits, are in the audit trail, without the key.
* If `PLANWISE_SECRET_KEY` changes, or the database is restored on a server with a different one, the keys can no longer be read. The feature switches off and the screen asks for the keys again.
* The encryption protects keys in database backups and dumps. It does not protect against someone who has both the database and `.env`.
* Use a key made for this server only, with a spending limit set at the service if it offers one.

## What is kept, and for how long

| What | Where | Kept |
|---|---|---|
| The recording (compact, about 15 MB per hour) | The `meetings` volume | 14 days after the minutes are ready, then deleted. An admin can set 0 to 90 days; 0 deletes it as soon as the minutes are ready. |
| Text of what was said, minutes, decisions, proposals | The database | Until someone deletes the meeting |
| Tasks created from proposals | The database | Like any other task. They stay if the meeting is deleted. |
| A recording that was never finished | The `meetings` volume | 7 days, then deleted |

* **Recordings are never in backups.** The `meetings` volume is not mounted in the backup container. A restored server has the minutes and text but not the sound.
* The text and minutes are in the database, so they are in database backups.
* **Delete meeting** removes the recording, text, minutes and proposals from the server at once. Copies of the text stay in existing database backups until those are replaced by newer ones.
* While a meeting is being processed, the server also holds uncompressed pieces of it (about 115 MB per hour). They are removed when the text is ready. New recordings are refused when the disk is nearly full.
* Converting stops one piece (29 seconds) past the longest meeting allowed, so a small file that holds days of near-silence is not written out in full. A recording that is too long or has no sound in it is removed from the server at once; **Try again** on such a meeting says the recording is no longer on the server.

## Limits and cost

The services bill you directly. Planwise does not know their prices; it counts what it sends so you can compare with the invoice.

| Limit | Default | Where |
|---|---|---|
| Length of one meeting | 3 hours | Fixed (`api/src/Planwise.Api/Config/Settings.cs`) |
| Size of one upload | 600 MB | Fixed (`api/src/Planwise.Api/Config/Settings.cs`) |
| Audio per month, whole server | 40 hours | Admin, Meetings and AI |
| AI drafts per person per day | 30 | Admin, Meetings and AI |

**Used this month** on the admin screen shows minutes of audio, the number of calls, and tokens sent and received. Each meeting page shows what that meeting used.

A one-hour Nepali meeting makes about 125 speech-to-text calls (one per 29 seconds of sound) and about 8 AI calls (7 to correct the text, 1 to write the minutes). An English meeting skips the correction step.

## Languages

* Speech: Nepali, Hindi, English, or "mixed, or not sure". Sarvam is the service that handles Nepali.
* Nepali and Hindi are written in Devanagari. For Sarvam, "How speech is written down" controls whether English words inside Nepali speech stay in English.
* For Nepali, Hindi and mixed speech, the AI service makes a second pass over the text to fix misheard words, names and numbers, using the project's names. The meeting page shows both versions: **Corrected by AI** and **As first heard**.
* Minutes can be written in English or Nepali.

## When something goes wrong

A meeting that cannot be finished shows **Failed** with the reason, and **Try again**. Trying again carries on from where it stopped: sound that was already turned into text is not sent or paid for again.

| Reason shown | What to do |
|---|---|
| The service rejected the key | Replace the key in Admin, Meetings and AI |
| The account has no credit or quota left | Add credit at the service |
| The service does not know this model name | Correct the model name in the admin screen |
| The service is limiting requests | Wait a few minutes, then Try again |
| Planwise could not reach the service | Check the server's internet access, and `HTTPS_PROXY` if a proxy is used |
| The connection to the service is not trusted | The network inspects HTTPS traffic. Add its root certificate to `deploy/ca` ([`deploy/ca/README.md`](../deploy/ca/README.md)) and restart `api` and `worker` |
| No speech was heard | Check the microphone; record again |
| Too many parts could not be turned into text | Try again later; the parts that worked are kept |
| The AI service returned an answer Planwise could not read | Try again; if it repeats, choose a stronger model |
| The AI service declined to process this text | Use another AI service for this meeting, or write the minutes by hand |

Other points:

* If the browser tab closes during a recording, the part already sent is kept. The meeting shows **Not finished**, with **Write minutes from what was saved**.
* If the connection drops during a recording, the browser keeps trying to send; nothing is lost while the tab stays open.
* If the worker restarts, it picks the meeting up again by itself within about 20 minutes.
* The Status page's worker check covers this work too, because the same worker does it.

## Browsers

| Browser | Microphone | Online meeting in a tab |
|---|---|---|
| Chrome, Edge (computer) | Yes | Yes. Choose the tab and switch on "Also share tab audio". |
| Firefox | Yes | No |
| Safari | Yes | No |
| Phones | Microphone only; keep the screen on | No |

Recording needs HTTPS, which Planwise always uses.

## What is not built

* Who said what. The text is not split by speaker.
* Live captions during the meeting.
* Video.
* Joining a meeting by itself, or reading a calendar.
* Creating tasks without a person accepting each one.

## How it was checked

* Automated tests cover the whole path with stand-ins for the outside services and real `ffmpeg`: upload in parts, conversion, text, correction, minutes, proposals, creating a task, retry after each kind of failure, deletion, and the permission rules.
* Claude is called through Anthropic's Messages API, with the request, the retry rules and the reading of errors that Anthropic's own client library uses. OpenAI, Gemini, Grok and Sarvam are called in the chat format they all accept.
* This backend was run side by side with the Python backend it was ported from (branch `python-ticketing`), on the same demo data, with a local stand-in for the outside services and both workers running. Every route of the feature was called on both, including the refusals (feature off, no AI access, limits reached, bad uploads, each kind of failure from a service) and a recording going through to minutes and tasks. The answers were the same apart from the differences that hold for the whole C# backend (wording of some validation messages, stricter JSON types in request bodies, no line break at the end of rendered HTML). What each backend sent to the outside services was the same request for request: address, headers that matter, body and audio.
* A key saved by one backend is read by the other: the stored keys of the two databases were swapped and each backend used the other's. A database can move between the two.
* The live run below was made with the Python backend on 4 December 2026. This backend has not been run against a live service. It used Sarvam for both speech to text (`saaras:v4`) and AI writing (`sarvam-105b`), through the normal screens and API:
  * **Test** accepted the key for both services.
  * A 24-second English meeting and a 33-second Nepali meeting, both made with a computer voice, were uploaded and written down. The Nepali text came back in Devanagari with English terms kept in English. Each gave the three tasks that were spoken, with the right owner and due date, and one was accepted and became a task.
  * A recording from the browser's microphone was saved in parts and processed; with no speech in it, it ended with "No speech was heard in this recording".
  * "Draft with AI" and "Suggest with AI" returned a description and four sub-tasks.
* What that run does not show:
  * The Nepali recording was read by a Hindi computer voice (Sarvam's Nepali voice needs beta access), one clear speaker at a time. Real meetings have accents, cross-talk and room noise. The accuracy of Nepali text has not been measured on real meeting recordings: try it on a few, and read the minutes against the recording, before relying on it.
  * The correction step can make a word worse. In the Nepali run, the recogniser wrote "Sting" for "testing" and the correction changed it to "System". "As first heard" on the meeting page shows the text before correction.
  * `sarvam-105b` thinks before it answers and that thinking is billed as output: the 33-second Nepali meeting used about 16,000 output tokens. Watch "Used this month" on the first real meetings. Planwise does not ask Sarvam for its "JSON mode", because in that mode the model left the task list out of two answers in three.
* The adapters for OpenAI, Gemini, Grok and Groq, and Claude with a real key, have not been run against the live services, because no keys for them were available during development. Use **Test** after entering a key.
* It was built on a network that inspects HTTPS traffic (Cisco Umbrella). The first live call failed with an untrusted certificate; that is why `deploy/ca` exists.
