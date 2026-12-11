import assert from "node:assert/strict";
import { test } from "node:test";

import { composerMode, restoredDraftNote } from "./tickets.ts";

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
