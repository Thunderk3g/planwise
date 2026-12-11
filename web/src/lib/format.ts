/** Dates and times shown to people. Due dates are calendar dates (no time zone shift). */
const dateFormat = new Intl.DateTimeFormat("en-GB", { day: "numeric", month: "short", year: "numeric" });
const dueFormat = new Intl.DateTimeFormat("en-GB", {
  day: "numeric",
  month: "short",
  year: "numeric",
  timeZone: "UTC",
});
const dueShort = new Intl.DateTimeFormat("en-GB", { day: "numeric", month: "short", timeZone: "UTC" });
const timeFormat = new Intl.DateTimeFormat("en-GB", { hour: "2-digit", minute: "2-digit" });
const dateTimeFormat = new Intl.DateTimeFormat("en-GB", {
  day: "numeric",
  month: "short",
  year: "numeric",
  hour: "2-digit",
  minute: "2-digit",
});

export function formatDate(iso: string | null | undefined): string {
  if (!iso) return "";
  return dateFormat.format(new Date(iso));
}

/** "2026-12-05" -> "5 Dec 2026", without converting time zones. */
export function formatDueDate(day: string | null | undefined, withYear = true): string {
  if (!day) return "";
  const [y, m, d] = day.split("-").map(Number);
  const date = new Date(Date.UTC(y, m - 1, d));
  return (withYear ? dueFormat : dueShort).format(date);
}

export function formatTime(iso: string): string {
  return timeFormat.format(new Date(iso));
}

export function formatDateTime(iso: string | null | undefined): string {
  if (!iso) return "";
  return dateTimeFormat.format(new Date(iso));
}

export function relativeTime(iso: string): string {
  // Whole units that have passed (90 minutes ago is "1 h ago", not "2 h ago").
  const seconds = Math.floor((Date.now() - new Date(iso).getTime()) / 1000);
  if (seconds < 60) return "just now";
  const minutes = Math.floor(seconds / 60);
  if (minutes < 60) return `${minutes} min ago`;
  const hours = Math.floor(minutes / 60);
  if (hours < 24) return `${hours} h ago`;
  const days = Math.floor(hours / 24);
  if (days < 7) return `${days} d ago`;
  return formatDate(iso);
}

/**
 * "Today" and "now" are the office's, not the browser's. The server works out due dates,
 * overdue marks, time-entry limits and reminder times in one time zone (PLANWISE_TZ, sent as
 * `time_zone` by /auth/me). A computer set to another zone (someone travelling, a client
 * abroad, a laptop with the wrong clock zone) would otherwise disagree with the server about
 * which day it is for hours every day: overdue marks a day off, the wrong "today" column in
 * the timesheet, a time entry for today refused, reminders popping up at the wrong hour.
 */
let officeClock: Intl.DateTimeFormat | null = null;
let officeZone: string | null = null;

/** Called by the session provider with `me.time_zone`. An unknown zone falls back to the browser's. */
export function setOfficeTimeZone(zone: string | null | undefined) {
  if (!zone || zone === officeZone) return;
  try {
    officeClock = new Intl.DateTimeFormat("en-CA", {
      timeZone: zone,
      year: "numeric",
      month: "2-digit",
      day: "2-digit",
      hour: "2-digit",
      minute: "2-digit",
      hourCycle: "h23",
    });
    officeZone = zone;
  } catch {
    officeClock = null;
    officeZone = null;
  }
}

/** The day (YYYY-MM-DD) and the minutes since midnight, in the office's time zone. */
export function officeNow(at: Date = new Date()): { day: string; minutes: number } {
  if (officeClock) {
    const parts: Record<string, string> = {};
    for (const part of officeClock.formatToParts(at)) parts[part.type] = part.value;
    return { day: `${parts.year}-${parts.month}-${parts.day}`, minutes: Number(parts.hour) * 60 + Number(parts.minute) };
  }
  // Before the session is known (the sign-in page): the browser's own zone.
  const local = new Date(at.getTime() - at.getTimezoneOffset() * 60_000);
  return { day: local.toISOString().slice(0, 10), minutes: at.getHours() * 60 + at.getMinutes() };
}

/** Today's date as YYYY-MM-DD in the office's time zone (the browser's until it is known). */
export function todayIso(): string {
  return officeNow().day;
}

export function addDays(day: string, days: number): string {
  const [y, m, d] = day.split("-").map(Number);
  const date = new Date(Date.UTC(y, m - 1, d + days));
  return date.toISOString().slice(0, 10);
}
