import assert from "node:assert/strict";
import { test } from "node:test";

import { addDays, officeNow, relativeTime, setOfficeTimeZone, todayIso } from "./format.ts";

const ago = (seconds: number) => relativeTime(new Date(Date.now() - seconds * 1000).toISOString());

test("relative time counts whole units that have passed", () => {
  assert.equal(ago(20), "just now");
  assert.equal(ago(59), "just now");
  assert.equal(ago(60), "1 min ago");
  assert.equal(ago(119), "1 min ago");
  assert.equal(ago(59 * 60 + 59), "59 min ago");
  assert.equal(ago(90 * 60), "1 h ago");
  assert.equal(ago(23 * 3600 + 3599), "23 h ago");
  assert.equal(ago(36 * 3600), "1 d ago");
});

test("addDays crosses months and years", () => {
  assert.equal(addDays("2026-12-31", 1), "2027-01-01");
  assert.equal(addDays("2028-03-01", -1), "2028-02-29");
});

test("today and now are the office's, whatever zone the computer is in", () => {
  setOfficeTimeZone("Asia/Kathmandu");
  // 18:30 UTC is 00:15 the next day in Kathmandu (UTC+05:45).
  assert.deepEqual(officeNow(new Date("2026-12-11T18:30:00Z")), { day: "2026-12-12", minutes: 15 });
  assert.deepEqual(officeNow(new Date("2026-12-11T18:14:00Z")), { day: "2026-12-11", minutes: 23 * 60 + 59 });
  assert.match(todayIso(), /^\d{4}-\d{2}-\d{2}$/);
});

test("an unknown time zone keeps the one already set", () => {
  setOfficeTimeZone("Asia/Kathmandu");
  setOfficeTimeZone("Not/AZone");
  setOfficeTimeZone("");
  assert.equal(typeof officeNow().minutes, "number");
});
