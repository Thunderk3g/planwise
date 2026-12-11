import assert from "node:assert/strict";
import { test } from "node:test";

import {
  clientChangeQuestion,
  composerMode,
  dueFrom,
  dueFromParam,
  queueRows,
  queueSignature,
  requestIdFor,
  restoredDraftNote,
  roughDuration,
  slaStateAt,
  slaText,
  timeRange,
  urlDay,
} from "./tickets.ts";
import type { QueueItem, QueuePage, SlaTarget } from "./types.ts";

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const NOW = Date.parse("2026-12-11T10:00:00Z");
const dueIn = (ms: number, state: SlaTarget["state"] = "on_track"): SlaTarget => ({ due_at: new Date(NOW + ms).toISOString(), state });

test("time that is left is rounded down", () => {
  assert.equal(roughDuration(91 * MINUTE), "1 h");
  assert.equal(roughDuration(59 * MINUTE + 59_000), "59 min");
  assert.equal(roughDuration(47 * HOUR + 59 * MINUTE), "47 h");
  assert.equal(roughDuration(71 * HOUR), "2 d");
  assert.equal(slaText(dueIn(91 * MINUTE), NOW), "1 h left");
  assert.equal(slaText(dueIn(5 * MINUTE + 30_000, "at_risk"), NOW), "5 min left");
});

test("time overdue is rounded up", () => {
  assert.equal(roughDuration(-61 * MINUTE, "up"), "2 h");
  assert.equal(roughDuration(-1000, "up"), "1 min");
  assert.equal(roughDuration(-49 * HOUR, "up"), "3 d");
  assert.equal(slaText(dueIn(-61 * MINUTE, "breached"), NOW), "Overdue by 2 h");
});

test("a badge whose time has passed since the server answered is overdue, not '5 min left'", () => {
  const target = dueIn(5 * MINUTE, "at_risk");
  assert.equal(slaText(target, NOW), "5 min left");
  assert.equal(slaStateAt(target, NOW), "at_risk");
  assert.equal(slaText(target, NOW + 4 * MINUTE + 30_000), "Due now");
  assert.equal(slaText(target, NOW + 6 * MINUTE), "Overdue by 1 min");
  assert.equal(slaStateAt(target, NOW + 6 * MINUTE), "breached");
});

test("a target that was met, or that does not exist, does not change with the clock", () => {
  assert.equal(slaStateAt(dueIn(-HOUR, "met"), NOW), "met");
  assert.equal(slaText(dueIn(-HOUR, "missed"), NOW), "Met late");
  assert.equal(slaText({ due_at: null, state: "none" }, NOW), "No target");
});

const row = (id: string) => ({ issue: { id }, ticket: {} }) as unknown as QueueItem;
const page = (ids: string[], open = ids.length): QueuePage =>
  ({ items: ids.map(row), counts: { open }, next_cursor: null }) as unknown as QueuePage;

test("queue rows: the first page, then the later pages, each ticket once", () => {
  const ids = (rows: QueueItem[]) => rows.map((item) => item.issue.id);
  assert.deepEqual(ids(queueRows(undefined, [page(["x"])])), []);
  assert.deepEqual(ids(queueRows(page(["a", "b"]), [])), ["a", "b"]);
  // A new ticket pushed "b" onto the second page, which was loaded before that: no double row.
  assert.deepEqual(ids(queueRows(page(["new", "a"]), [page(["a", "b"]), page(["c"])])), ["new", "a", "b", "c"]);
});

test("the queue's later pages are fetched again only when the first page or the counts moved", () => {
  assert.equal(queueSignature(undefined), "");
  assert.equal(queueSignature(page(["a", "b"])), queueSignature(page(["a", "b"])));
  assert.notEqual(queueSignature(page(["a", "b"])), queueSignature(page(["b", "a"])));
  assert.notEqual(queueSignature(page(["a", "b"], 2)), queueSignature(page(["a", "b"], 3)));
});

test("a new comment on a ticket starts as a reply to the requester", () => {
  assert.deepEqual(composerMode(true, null, false), { internal: false, unknown: false });
});

test("a restored draft comes back in the mode it was written in", () => {
  assert.deepEqual(composerMode(true, true, true), { internal: true, unknown: false });
  assert.deepEqual(composerMode(true, false, true), { internal: false, unknown: false });
});

test("a restored draft that does not say who it was for is never a reply", () => {
  assert.deepEqual(composerMode(true, null, true), { internal: true, unknown: true });
  assert.deepEqual(composerMode(true, undefined, true), { internal: true, unknown: true });
});

test("an item that is not a ticket has no internal notes", () => {
  assert.deepEqual(composerMode(false, true, true), { internal: false, unknown: false });
});

test("the note above a restored draft names its mode", () => {
  assert.match(restoredDraftNote({ internal: true, unknown: false }, "Rita"), /internal note: Rita will not see it/);
  assert.match(restoredDraftNote({ internal: false, unknown: false }, "Rita"), /a reply to Rita/);
  assert.match(restoredDraftNote({ internal: true, unknown: true }, "Rita"), /does not know who it was for/);
});

test("moving an account to another client asks, and names both clients", () => {
  const acme = { id: "a", name: "Acme" };
  const zenith = { id: "z", name: "Zenith" };
  assert.equal(clientChangeQuestion("Rita", acme, zenith), "Move Rita from Acme to Zenith? Their new requests will be filed under Zenith.");
  assert.equal(clientChangeQuestion("Rita", null, zenith), "Put Rita in Zenith? Their new requests will be filed under Zenith.");
  assert.equal(clientChangeQuestion("Rita", acme, null), "Take Rita out of Acme? Their new requests will have no client.");
});

test("a form sent again unchanged keeps its request id; a changed form gets a new one", () => {
  let made = 0;
  const make = () => `id-${(made += 1)}`;
  const first = requestIdFor(null, { title: "Laptop", description: "" }, make);
  assert.equal(first.id, "id-1");
  assert.equal(requestIdFor(first, { title: "Laptop", description: "" }, make).id, "id-1");
  assert.equal(requestIdFor(first, { title: "Laptop", description: "It is dead" }, make).id, "id-2");
  // The real ids are what the API accepts: 8 to 64 letters, digits, "-" or "_".
  assert.match(requestIdFor(null, {}).id, /^[A-Za-z0-9_-]{8,64}$/);
});

test("only a whole date is taken from the address", () => {
  assert.equal(urlDay("2026-12-11"), "2026-12-11");
  for (const bad of ["", "all", "11/12/2026", "2026-12-11T10:00", "2026-13-01", "2026-12-1"]) assert.equal(urlDay(bad), "", bad);
});

test("the SLA report starts 30 days back unless the address says otherwise", () => {
  // A link without `from` keeps meaning "the last 30 days", whenever it is opened.
  assert.equal(dueFrom("", "2026-12-11", 30), "2026-11-11");
  assert.equal(dueFrom("", "2027-01-05", 30), "2026-12-06");
  assert.equal(dueFrom("nonsense", "2026-12-11", 30), "2026-11-11");
  // A chosen date stays; an emptied "Due from" is written as `all` and read back as no start.
  assert.equal(dueFrom("2026-06-01", "2026-12-11", 30), "2026-06-01");
  assert.equal(dueFromParam("2026-06-01"), "2026-06-01");
  assert.equal(dueFromParam(""), "all");
  assert.equal(dueFrom(dueFromParam(""), "2026-12-11", 30), "");
});

test("the time report is this week unless the address names dates", () => {
  // 11 December 2026 is a Friday.
  assert.deepEqual(timeRange("", "", "2026-12-11"), { from: "2026-12-07", to: "2026-12-13" });
  assert.deepEqual(timeRange("2026-11-02", "2026-11-08", "2026-12-11"), { from: "2026-11-02", to: "2026-11-08" });
  assert.deepEqual(timeRange("x", "2026-12-09", "2026-12-11"), { from: "2026-12-07", to: "2026-12-09" });
});
