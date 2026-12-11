"use client";

/**
 * Pop-up alerts under the bell for today's calendar entries: a reminder when its time comes
 * (09:00 when it has none), an event ten minutes before it starts (all-day events at 09:00).
 * A short chime plays with each new alert unless the person turned the sound off, and a
 * desktop notification is shown too if they allowed those. Dismissed alerts are remembered
 * in this browser. The bell still gets the reminder from the server, so nothing is lost when
 * Planwise was closed at the time.
 */
import { useQuery } from "@tanstack/react-query";
import { AlarmClockIcon, CalendarDaysIcon, Volume2Icon, VolumeXIcon } from "lucide-react";
import Link from "next/link";
import { useEffect, useMemo, useRef, useState } from "react";

import type { CalendarEntry } from "@/components/calendar-events";
import { timeRange } from "@/components/calendar-events";
import { Button } from "@/components/ui/button";
import { apiGet } from "@/lib/api";
import { todayIso } from "@/lib/format";
import { cn } from "@/lib/utils";

const SEEN_KEY = "planwise.alerts.seen";
const SOUND_KEY = "planwise.alerts.sound";
const MORNING = "09:00";
const EARLY_MINUTES = 10;

function minutes(hhmm: string) {
  return Number(hhmm.slice(0, 2)) * 60 + Number(hhmm.slice(3, 5));
}

function alertKey(entry: CalendarEntry) {
  return `${entry.id}:${entry.on_date}:${entry.at_time ?? ""}`;
}

/** Is the entry's alert due at `now` (minutes since midnight)? */
function isDue(entry: CalendarEntry, now: number) {
  if (entry.kind === "reminder" || !entry.at_time) return now >= minutes(entry.at_time ?? MORNING);
  const start = minutes(entry.at_time);
  const end = entry.end_time ? minutes(entry.end_time) : start + 60;
  return now >= start - EARLY_MINUTES && now < end;
}

function readSeen(): string[] {
  try {
    return JSON.parse(window.localStorage.getItem(SEEN_KEY) ?? "[]") as string[];
  } catch {
    return [];
  }
}

let audio: AudioContext | null = null;

/** Two soft notes. Browsers allow sound only after the person has clicked or typed once. */
function chime() {
  try {
    audio ??= new AudioContext();
    if (audio.state === "suspended") void audio.resume();
    const start = audio.currentTime + 0.02;
    [880, 1318.5].forEach((frequency, i) => {
      const osc = audio!.createOscillator();
      const gain = audio!.createGain();
      osc.type = "sine";
      osc.frequency.value = frequency;
      const at = start + i * 0.18;
      gain.gain.setValueAtTime(0.0001, at);
      gain.gain.exponentialRampToValueAtTime(0.25, at + 0.02);
      gain.gain.exponentialRampToValueAtTime(0.0001, at + 0.45);
      osc.connect(gain).connect(audio!.destination);
      osc.start(at);
      osc.stop(at + 0.5);
    });
  } catch {
    // No sound on this device; the pop-up still shows.
  }
}

function desktopNotice(entry: CalendarEntry) {
  if (typeof Notification === "undefined" || Notification.permission !== "granted" || !document.hidden) return;
  try {
    new Notification(`${entry.kind === "reminder" ? "Reminder" : "Event"}: ${entry.title}`, {
      body: `${timeRange(entry)} · ${entry.project.name}`,
      tag: alertKey(entry),
    });
  } catch {
    // Some browsers allow notifications only from a service worker; the pop-up still shows.
  }
}

export function ReminderAlerts() {
  const [today, setToday] = useState(() => todayIso());
  const [now, setNow] = useState(() => {
    const d = new Date();
    return d.getHours() * 60 + d.getMinutes();
  });
  const [seen, setSeen] = useState<string[] | null>(null);
  const [sound, setSound] = useState(true);
  const [canAskDesktop, setCanAskDesktop] = useState(false);
  const chimed = useRef(new Set<string>());

  useEffect(() => {
    /* eslint-disable react-hooks/set-state-in-effect -- browser-only settings, read once after mount */
    setSeen(readSeen());
    setSound(window.localStorage.getItem(SOUND_KEY) !== "off");
    setCanAskDesktop(typeof Notification !== "undefined" && Notification.permission === "default");
    /* eslint-enable react-hooks/set-state-in-effect */
    const tick = () => {
      const d = new Date();
      setNow(d.getHours() * 60 + d.getMinutes());
      setToday(todayIso());
    };
    const timer = window.setInterval(tick, 20_000);
    // Wake the audio up on the first click, so the first chime is allowed to play.
    const unlock = () => {
      try {
        audio ??= new AudioContext();
        void audio.resume();
      } catch {
        // No audio here.
      }
    };
    window.addEventListener("pointerdown", unlock, { once: true });
    window.addEventListener("keydown", unlock, { once: true });
    return () => {
      window.clearInterval(timer);
      window.removeEventListener("pointerdown", unlock);
      window.removeEventListener("keydown", unlock);
    };
  }, []);

  const entries = useQuery({
    queryKey: ["calendar-events", "alerts", today],
    queryFn: () => apiGet<CalendarEntry[]>(`/calendar/events?from=${today}&to=${today}`),
    refetchInterval: (query) => (query.state.error ? false : 60_000),
    staleTime: 30_000,
  });

  const due = useMemo(
    () => (seen === null ? [] : (entries.data ?? []).filter((entry) => isDue(entry, now) && !seen.includes(alertKey(entry)))),
    [entries.data, now, seen],
  );

  useEffect(() => {
    const fresh = due.filter((entry) => !chimed.current.has(alertKey(entry)));
    if (!fresh.length) return;
    for (const entry of fresh) {
      chimed.current.add(alertKey(entry));
      desktopNotice(entry);
    }
    if (sound) chime();
  }, [due, sound]);

  if (!due.length) return null;

  const dismiss = (keys: string[]) => {
    const next = [...(seen ?? []), ...keys].slice(-300);
    window.localStorage.setItem(SEEN_KEY, JSON.stringify(next));
    setSeen(next);
  };
  const toggleSound = () => {
    window.localStorage.setItem(SOUND_KEY, sound ? "off" : "on");
    setSound(!sound);
    if (!sound) chime();
  };
  const shown = due.slice(0, 2);

  return (
    <section
      aria-label="Reminders and events now"
      aria-live="assertive"
      className="fixed top-16 right-3 z-50 flex w-[min(20rem,calc(100vw-1.5rem))] flex-col gap-2 print:hidden"
    >
      {shown.map((entry) => {
        const reminder = entry.kind === "reminder";
        const Icon = reminder ? AlarmClockIcon : CalendarDaysIcon;
        return (
          <article
            key={alertKey(entry)}
            className={cn("flex gap-3 rounded-lg border border-l-4 bg-popover px-3 py-2.5 text-popover-foreground shadow-lg", reminder ? "border-l-warning" : "border-l-primary")}
          >
            <Icon aria-hidden className={cn("mt-0.5 size-4 shrink-0", reminder ? "text-warning" : "text-primary")} />
            <div className="min-w-0 flex-1">
              <p className={cn("text-[11px] font-semibold tracking-wide uppercase", reminder ? "text-warning" : "text-primary")}>
                {reminder ? "Reminder" : "Event"} · {timeRange(entry)}
              </p>
              <h3 className="truncate text-sm font-semibold" title={entry.title}>
                {entry.title}
              </h3>
              <p className="truncate text-xs text-muted-foreground" title={entry.note || undefined}>
                {entry.project.name}
                {entry.note ? ` · ${entry.note}` : ""}
              </p>
              <div className="mt-1.5 -ml-2 flex gap-1">
                <Button asChild variant="ghost" size="xs" className="text-primary hover:text-primary">
                  <Link href={`/p/${entry.project.key}/calendar`} onClick={() => dismiss([alertKey(entry)])}>
                    Open calendar
                  </Link>
                </Button>
                <Button variant="ghost" size="xs" className="text-muted-foreground" onClick={() => dismiss([alertKey(entry)])}>
                  Dismiss
                </Button>
              </div>
            </div>
          </article>
        );
      })}
      <div className="flex flex-wrap items-center justify-end gap-1 rounded-lg border bg-popover/95 px-2 py-1 text-xs shadow-sm backdrop-blur">
        {due.length > shown.length ? <span className="mr-auto text-muted-foreground">{due.length - shown.length} more</span> : null}
        {canAskDesktop ? (
          <Button variant="ghost" size="xs" onClick={() => void Notification.requestPermission().then(() => setCanAskDesktop(false))}>
            Alert me outside Planwise
          </Button>
        ) : null}
        <Button variant="ghost" size="xs" aria-pressed={sound} onClick={toggleSound}>
          {sound ? <Volume2Icon aria-hidden /> : <VolumeXIcon aria-hidden />}
          {sound ? "Sound on" : "Sound off"}
        </Button>
        {due.length > 1 ? (
          <Button variant="ghost" size="xs" onClick={() => dismiss(due.map(alertKey))}>
            Dismiss all
          </Button>
        ) : null}
      </div>
    </section>
  );
}
