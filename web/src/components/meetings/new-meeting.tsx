"use client";

/**
 * Record a meeting in the browser, or upload a recording. Sound only: no picture is kept.
 * The sound is sent in small parts while recording, so nothing is lost if the tab closes.
 */
import { useQueryClient } from "@tanstack/react-query";
import { useRouter } from "next/navigation";
import { useEffect, useRef, useState } from "react";

import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Dialog } from "@/components/ui/dialog";
import { Field, Input, Select } from "@/components/ui/input";
import { ApiError, apiDelete, apiPost, errorText, fieldErrors } from "@/lib/api";
import { todayIso } from "@/lib/format";
import { PART_BYTES, PartUploader, capture, clock, megabytes, recorderType, type Capture, type UploadState } from "@/lib/meeting-upload";
import type { Meeting, MeetingList } from "@/lib/types";

type Phase = "form" | "starting" | "recording" | "sending";

/** The browser's own problems (no microphone, sharing refused) arrive as plain errors. */
function said(problem: unknown): string {
  return !(problem instanceof ApiError) && problem instanceof Error ? problem.message : errorText(problem);
}
const NO_UPLOAD: UploadState = { sentBytes: 0, waiting: 0, retrying: false, error: null };

export function NewMeetingDialog({
  kind,
  projectKey,
  list,
  onClose,
}: {
  kind: "record" | "upload";
  projectKey: string;
  list: MeetingList;
  onClose: () => void;
}) {
  const router = useRouter();
  const queryClient = useQueryClient();
  const base = `/projects/${projectKey}/meetings`;

  const [title, setTitle] = useState("");
  const [heldOn, setHeldOn] = useState(todayIso());
  const [language, setLanguage] = useState("ne-IN");
  const [minutesLanguage, setMinutesLanguage] = useState("en");
  const [source, setSource] = useState<"mic" | "tab">("mic");
  const [file, setFile] = useState<File | null>(null);
  const [consent, setConsent] = useState(false);

  const [phase, setPhase] = useState<Phase>("form");
  const [error, setError] = useState<unknown>(null);
  const [upload, setUpload] = useState<UploadState>(NO_UPLOAD);
  const [seconds, setSeconds] = useState(0);

  const meeting = useRef<Meeting | null>(null);
  const uploader = useRef<PartUploader | null>(null);
  const recorder = useRef<MediaRecorder | null>(null);
  const sound = useRef<Capture | null>(null);
  const meter = useRef<HTMLSpanElement>(null);
  const stopping = useRef(false);
  // True once the dialog is closed (Cancel, Escape, navigation) or the recording discarded.
  // Starting waits for the microphone and for the server; whatever comes back after the
  // dialog has gone must be undone, never carried on with: nobody would see it running.
  const gone = useRef(false);

  const busy = phase !== "form";
  const errors = fieldErrors(error);
  const tooBig = file !== null && file.size > list.max_bytes;

  // Leaving the page mid-recording loses the part not yet sent: ask first.
  useEffect(() => {
    if (!busy) return;
    const warn = (event: BeforeUnloadEvent) => event.preventDefault();
    window.addEventListener("beforeunload", warn);
    return () => window.removeEventListener("beforeunload", warn);
  }, [busy]);

  // The clock, and the limit on one recording.
  useEffect(() => {
    if (phase !== "recording") return;
    const started = Date.now();
    const timer = window.setInterval(() => {
      const elapsed = (Date.now() - started) / 1000;
      setSeconds(elapsed);
      if (elapsed >= list.max_seconds) void finish();
    }, 500);
    return () => window.clearInterval(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps -- finish reads refs only
  }, [phase, list.max_seconds]);

  // Recording is using Planwise, even with no typing: keep the session from idling out.
  useEffect(() => {
    if (phase !== "recording") return;
    const timer = window.setInterval(() => {
      void apiPost("/auth/activity", undefined, { retryAfterSignIn: false }).catch(() => undefined);
    }, 4 * 60_000);
    return () => window.clearInterval(timer);
  }, [phase]);

  // A level bar, so people can see that sound is arriving before they rely on it.
  useEffect(() => {
    if (phase !== "recording" || !sound.current) return;
    const analyser = sound.current.level;
    const samples = new Uint8Array(analyser.fftSize);
    let frame = 0;
    const draw = () => {
      analyser.getByteTimeDomainData(samples);
      let peak = 0;
      for (const sample of samples) peak = Math.max(peak, Math.abs(sample - 128));
      if (meter.current) meter.current.style.width = `${Math.min(100, Math.round((peak / 128) * 160))}%`;
      frame = window.requestAnimationFrame(draw);
    };
    draw();
    return () => window.cancelAnimationFrame(frame);
  }, [phase]);

  // Closing the dialog (Cancel, Escape, navigation) must not leave the microphone on.
  useEffect(() => {
    gone.current = false;
    return () => {
      gone.current = true;
      uploader.current?.cancel();
      if (recorder.current?.state === "recording") recorder.current.stop();
      sound.current?.stop();
    };
  }, []);

  /** The dialog went away while something was starting: release and delete what was started. */
  function abandon() {
    uploader.current?.cancel();
    if (recorder.current?.state === "recording") recorder.current.stop();
    sound.current?.stop();
    sound.current = null;
    const made = meeting.current;
    meeting.current = null;
    if (!made) return;
    void apiDelete(`${base}/${made.id}`)
      .catch(() => undefined) // It stays in the list as "Not finished", where it can be deleted.
      .finally(() => void queryClient.invalidateQueries({ queryKey: ["project", projectKey, "meetings"] }));
  }

  function fail(problem: unknown) {
    setError(problem);
    setPhase("form");
  }

  async function createMeeting(from: "recording" | "upload") {
    const created = await apiPost<Meeting>(base, {
      title: title.trim(),
      held_on: heldOn,
      language,
      minutes_language: minutesLanguage,
      source: from,
      filename: file?.name.slice(0, 200) ?? "",
      consent,
    });
    meeting.current = created;
    uploader.current = new PartUploader(`${base}/${created.id}`, setUpload);
    return created;
  }

  async function discard() {
    gone.current = true;
    uploader.current?.cancel();
    if (recorder.current?.state === "recording") recorder.current.stop();
    sound.current?.stop();
    const made = meeting.current;
    if (made) {
      try {
        await apiDelete(`${base}/${made.id}`);
      } catch {
        // It stays in the list as "Not finished", where it can be deleted.
      }
      void queryClient.invalidateQueries({ queryKey: ["project", projectKey, "meetings"] });
    }
    onClose();
  }

  async function send() {
    const made = meeting.current;
    if (!made || !uploader.current) return;
    setPhase("sending");
    try {
      await uploader.current.drain();
      // Left the page while sending: what was stored stays as "Not finished"; don't send it
      // for minutes or pull the person back here.
      if (gone.current) return;
      await apiPost(`${base}/${made.id}/finish`);
      void queryClient.invalidateQueries({ queryKey: ["project", projectKey, "meetings"] });
      router.push(`/p/${projectKey}/meetings/${made.id}`);
    } catch (problem) {
      // The parts already sent are kept: the meeting page offers to use them.
      setError(problem);
    }
  }

  async function finish() {
    if (stopping.current) return;
    stopping.current = true;
    const active = recorder.current;
    if (active && active.state !== "inactive") {
      await new Promise<void>((resolve) => {
        active.addEventListener("stop", () => resolve(), { once: true });
        active.stop();
      });
    }
    sound.current?.stop();
    await send();
  }

  async function startRecording() {
    setError(null);
    setPhase("starting");
    const type = recorderType();
    if (!type) return fail(new Error("This browser can't record. Use a current version of Chrome, Edge or Firefox."));
    let captured: Capture;
    try {
      // Ask for the microphone before anything is created, so a refusal leaves nothing behind.
      captured = await capture(source);
      sound.current = captured;
      if (gone.current) return abandon();
      await createMeeting("recording");
      if (gone.current) return abandon();
    } catch (problem) {
      sound.current?.stop();
      sound.current = null;
      return fail(problem);
    }
    const media = new MediaRecorder(captured.stream, { mimeType: type, audioBitsPerSecond: 48_000 });
    media.addEventListener("dataavailable", (event) => uploader.current?.push(event.data));
    captured.onEnded(() => void finish());
    recorder.current = media;
    stopping.current = false;
    media.start(5000);
    setSeconds(0);
    setPhase("recording");
  }

  async function startUpload() {
    if (!file) return;
    setError(null);
    setPhase("starting");
    try {
      await createMeeting("upload");
      if (gone.current) return abandon();
    } catch (problem) {
      return fail(problem);
    }
    for (let start = 0; start < file.size; start += PART_BYTES) uploader.current?.push(file.slice(start, start + PART_BYTES));
    await send();
  }

  const failure = upload.error ?? (error && !Object.keys(errors).length ? said(error) : null);
  const heading = kind === "record" ? "Record a meeting" : "Upload a recording";

  if (phase === "recording" || phase === "sending") {
    const total = kind === "upload" ? (file?.size ?? 0) : 0;
    return (
      <Dialog open dismissible={false} onClose={() => undefined} title={phase === "recording" ? "Recording" : "Sending the recording"}>
        {phase === "recording" ? (
          <>
            <div className="flex items-center gap-3">
              <span aria-hidden className="size-3 shrink-0 animate-pulse rounded-full bg-danger" />
              <span className="text-3xl font-semibold tabular-nums" role="timer" aria-label="Recorded so far">
                {clock(seconds)}
              </span>
              <span className="text-sm text-muted-foreground">of at most {clock(list.max_seconds)}</span>
            </div>
            <div>
              <div className="h-2 overflow-hidden rounded bg-muted" aria-hidden>
                <span ref={meter} className="block h-full w-0 bg-success transition-[width] duration-75" />
              </div>
              <p className="mt-1 text-sm text-muted-foreground">
                The bar moves when sound arrives. If it stays still, check the microphone
                {source === "tab" ? " and that the meeting tab was shared with its sound" : ""}.
              </p>
            </div>
            <p className="text-sm text-muted-foreground">
              {megabytes(upload.sentBytes)} saved on the server so far. Keep this tab open until you stop.
            </p>
          </>
        ) : (
          <p role="status" className="text-sm">
            {total ? `${megabytes(upload.sentBytes)} of ${megabytes(total)} sent.` : "Sending the last part…"} Keep this tab open.
          </p>
        )}
        {upload.held ? <Alert tone="warn">The server is busy and asked Planwise to wait a moment. Sending continues by itself; keep this tab open.</Alert> : null}
        {upload.retrying ? <Alert tone="warn">The connection dropped. Planwise keeps trying; nothing recorded is lost while this tab stays open.</Alert> : null}
        {failure ? <Alert tone="danger">{failure}</Alert> : null}
        <div className="flex flex-wrap justify-between gap-2">
          <Button variant="ghost" onClick={() => void discard()}>
            {phase === "recording" ? "Discard recording" : "Cancel and delete"}
          </Button>
          {phase === "recording" ? (
            <Button onClick={() => void finish()}>Stop and write minutes</Button>
          ) : failure && !upload.error ? (
            <Button onClick={() => void send()}>Try again</Button>
          ) : null}
        </div>
      </Dialog>
    );
  }

  return (
    <Dialog open onClose={onClose} title={heading} className="w-[min(36rem,calc(100vw-2rem))]">
      <form
        className="flex flex-col gap-3"
        onSubmit={(e) => {
          e.preventDefault();
          void (kind === "record" ? startRecording() : startUpload());
        }}
      >
        <Field label="Meeting name" error={errors.title}>
          {(p) => <Input {...p} value={title} maxLength={200} placeholder="Weekly project review" onChange={(e) => setTitle(e.target.value)} required autoFocus />}
        </Field>
        <div className="grid gap-3 sm:grid-cols-3">
          <Field label="Date" error={errors.held_on}>
            {(p) => <Input {...p} type="date" value={heldOn} onChange={(e) => setHeldOn(e.target.value)} required />}
          </Field>
          <Field label="Language spoken" error={errors.language}>
            {(p) => (
              <Select {...p} value={language} onChange={(e) => setLanguage(e.target.value)}>
                {Object.entries(list.languages).map(([value, label]) => (
                  <option key={value} value={value}>
                    {label}
                  </option>
                ))}
              </Select>
            )}
          </Field>
          <Field label="Write minutes in" error={errors.minutes_language}>
            {(p) => (
              <Select {...p} value={minutesLanguage} onChange={(e) => setMinutesLanguage(e.target.value)}>
                {Object.entries(list.minutes_languages).map(([value, label]) => (
                  <option key={value} value={value}>
                    {label}
                  </option>
                ))}
              </Select>
            )}
          </Field>
        </div>

        {kind === "record" ? (
          <fieldset className="flex flex-col gap-1.5">
            <legend className="mb-1 text-sm font-medium">What to record</legend>
            {(
              [
                ["mic", "People in this room", "Uses this computer's microphone."],
                ["tab", "An online meeting in this browser", "Records the meeting tab's sound and your microphone. The browser asks which tab: choose it and switch on “Also share tab audio”. Chrome or Edge only."],
              ] as const
            ).map(([value, label, hint]) => (
              <label key={value} className="flex items-start gap-2 rounded-md border px-3 py-2 text-sm has-[:checked]:border-primary has-[:checked]:bg-accent">
                <input type="radio" name="source" className="mt-1" checked={source === value} onChange={() => setSource(value)} />
                <span>
                  <span className="font-medium">{label}</span>
                  <span className="block text-muted-foreground">{hint}</span>
                </span>
              </label>
            ))}
          </fieldset>
        ) : (
          <Field
            label="Recording"
            error={file && tooBig ? `This file is ${megabytes(file.size)}. The limit is ${megabytes(list.max_bytes)}.` : null}
            hint={`Sound or video file (MP3, M4A, WAV, WebM, MP4), up to ${megabytes(list.max_bytes)} and ${Math.round(list.max_seconds / 3600)} hours. Only the sound is kept.`}
          >
            {(p) => (
              <input
                {...p}
                type="file"
                accept="audio/*,video/mp4,video/webm,.m4a,.mp3,.wav,.ogg,.opus,.webm,.mp4,.flac,.aac"
                className="text-sm file:mr-3 file:h-9 file:rounded-md file:border-0 file:bg-muted file:px-3.5 file:text-sm file:font-medium hover:file:bg-border"
                onChange={(e) => setFile(e.target.files?.[0] ?? null)}
                required
              />
            )}
          </Field>
        )}

        <label className="flex items-start gap-2 rounded-md border bg-muted px-3 py-2 text-sm">
          <input type="checkbox" className="mt-1" checked={consent} onChange={(e) => setConsent(e.target.checked)} required />
          <span>
            Everyone in this meeting knows it is being recorded and agrees.
            <span className="mt-1 block text-muted-foreground">
              The recording is sent to {list.services.speech || "the speech-to-text service"} to be written down, and the
              text to {list.services.ai || "the AI service"} to write the minutes and propose tasks. Both are outside this
              server.
            </span>
          </span>
        </label>

        {failure ? <Alert tone="danger">{failure}</Alert> : null}
        <div className="flex justify-end gap-2">
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={busy || !consent || !title.trim() || (kind === "upload" && (!file || tooBig))}>
            {phase === "starting" ? "Starting…" : kind === "record" ? "Start recording" : "Upload and write minutes"}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
