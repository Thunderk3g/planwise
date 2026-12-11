/**
 * Sends a meeting recording to the server as numbered parts, in order (docs/meetings.md).
 * Each part is small, so a dropped connection costs seconds, not the whole recording:
 * a part that fails is sent again until it goes through.
 */
import { ApiError, apiPost, errorText, sleep } from "@/lib/api";

/** Under the server's 1 MB limit for one request. */
export const PART_BYTES = 768 * 1024;

export type UploadState = {
  sentBytes: number;
  waiting: number;
  /** The last part failed (connection or server error) and is being sent again. */
  retrying: boolean;
  /** The server asked to slow down (429); sending continues after the wait it named. */
  held?: boolean;
  error: string | null;
};

export class PartUploader {
  private queue: Blob[] = [];
  private seq = 0;
  private busy = false;
  private cancelled = false;
  private state: UploadState = { sentBytes: 0, waiting: 0, retrying: false, error: null };
  private idle: (() => void)[] = [];

  constructor(
    private readonly base: string,
    private readonly onState: (state: UploadState) => void,
  ) {}

  push(blob: Blob) {
    if (!blob.size || this.cancelled || this.state.error) return;
    this.queue.push(blob);
    this.update({ waiting: this.queue.length });
    void this.pump();
  }

  /** Resolves when everything pushed so far is stored; rejects if a part was refused. */
  drain(): Promise<void> {
    return new Promise((resolve, reject) => {
      const check = () => {
        if (this.state.error) reject(new Error(this.state.error));
        else if (!this.queue.length && !this.busy) resolve();
        else this.idle.push(check);
      };
      check();
    });
  }

  cancel() {
    this.cancelled = true;
    this.queue = [];
  }

  private update(changes: Partial<UploadState>) {
    this.state = { ...this.state, ...changes };
    this.onState(this.state);
  }

  private async pump() {
    if (this.busy) return;
    this.busy = true;
    let failures = 0;
    while (this.queue.length && !this.cancelled) {
      const blob = this.queue[0];
      try {
        const reply = await apiPost<{ next_seq: number }>(`${this.base}/parts/${this.seq}`, undefined, {
          raw: blob,
          headers: { "Content-Type": "application/octet-stream" },
        });
        this.seq = reply.next_seq;
        this.queue.shift();
        failures = 0;
        this.update({ sentBytes: this.state.sentBytes + blob.size, waiting: this.queue.length, retrying: false, held: false });
      } catch (error) {
        const temporary = error instanceof ApiError && (error.status === 0 || error.status >= 500 || error.status === 429);
        if (!temporary) {
          this.queue = [];
          this.update({ waiting: 0, retrying: false, error: errorText(error) });
          break;
        }
        failures += 1;
        if (error instanceof ApiError && error.status === 429) {
          // Not a dropped connection: the server said how long to wait, so wait that long.
          this.update({ retrying: false, held: true });
          await sleep((error.retryAfter ?? 5) * 1000 + 250);
        } else {
          this.update({ retrying: true, held: false });
          await sleep(Math.min(15_000, 1000 * 2 ** Math.min(failures, 4)));
        }
      }
    }
    this.busy = false;
    for (const waiter of this.idle.splice(0)) waiter();
  }
}

export type Capture = { stream: MediaStream; level: AnalyserNode; onEnded: (listener: () => void) => void; stop: () => void };

/** What the browser said, in words a person can act on. */
function captureError(error: unknown, what: string): Error {
  const name = error instanceof DOMException ? error.name : "";
  if (name === "NotAllowedError") return new Error(`Planwise was not allowed to use ${what}. Allow it in the browser's address bar and try again.`);
  if (name === "NotFoundError") return new Error("No microphone was found on this computer.");
  if (name === "NotReadableError") return new Error(`Another program is using ${what}. Close it and try again.`);
  return new Error(`Could not start recording from ${what}.`);
}

/**
 * The sound to record. "tab" mixes a browser tab's sound (the other people in an online
 * meeting) with this computer's microphone (you). Only sound is kept: no picture is recorded.
 */
export async function capture(mode: "mic" | "tab"): Promise<Capture> {
  if (!navigator.mediaDevices?.getUserMedia) throw new Error("This browser can't record. Use a current version of Chrome, Edge or Firefox.");
  const inputs: MediaStream[] = [];
  const stopInputs = () => inputs.forEach((stream) => stream.getTracks().forEach((track) => track.stop()));
  if (mode === "tab") {
    if (!navigator.mediaDevices.getDisplayMedia) throw new Error("This browser can't record a tab's sound. Use Chrome or Edge on a computer.");
    let shared: MediaStream;
    try {
      shared = await navigator.mediaDevices.getDisplayMedia({ video: true, audio: true });
    } catch (error) {
      throw captureError(error, "the meeting tab");
    }
    inputs.push(shared);
    if (!shared.getAudioTracks().length) {
      stopInputs();
      throw new Error("The tab was shared without its sound. Start again, choose the meeting's browser tab, and switch on “Also share tab audio”.");
    }
  }
  try {
    inputs.push(await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true } }));
  } catch (error) {
    stopInputs();
    throw captureError(error, "the microphone");
  }

  const context = new AudioContext();
  await context.resume();
  const mix = context.createGain();
  const output = context.createMediaStreamDestination();
  const level = context.createAnalyser();
  level.fftSize = 512;
  for (const input of inputs) {
    if (input.getAudioTracks().length) context.createMediaStreamSource(input).connect(mix);
  }
  mix.connect(output);
  mix.connect(level);

  return {
    stream: output.stream,
    level,
    // Fires when sharing is stopped from the browser's own bar, or a device is unplugged.
    onEnded: (listener) => inputs.forEach((stream) => stream.getTracks().forEach((track) => track.addEventListener("ended", listener))),
    stop: () => {
      stopInputs();
      // Stop can be called twice: by the button and again when the dialog goes away.
      if (context.state !== "closed") void context.close().catch(() => undefined);
    },
  };
}

export function recorderType(): string {
  if (typeof MediaRecorder === "undefined") return "";
  return ["audio/webm;codecs=opus", "audio/webm", "audio/mp4", "audio/ogg;codecs=opus"].find((type) => MediaRecorder.isTypeSupported(type)) ?? "";
}

export function clock(seconds: number): string {
  const total = Math.max(0, Math.round(seconds));
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = total % 60;
  return h ? `${h}:${String(m).padStart(2, "0")}:${String(s).padStart(2, "0")}` : `${m}:${String(s).padStart(2, "0")}`;
}

export function megabytes(bytes: number): string {
  return bytes < 1024 * 1024 ? `${Math.max(1, Math.round(bytes / 1024))} KB` : `${(bytes / 1024 / 1024).toFixed(1)} MB`;
}
