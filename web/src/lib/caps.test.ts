import assert from "node:assert/strict";
import { test } from "node:test";

import { cappedCount, cutNote } from "./caps.ts";

test("a list shorter than its cap is complete", () => {
  assert.equal(cutNote(199, 200, "entries"), null);
  assert.equal(cappedCount(199, 200), "199");
  assert.equal(cappedCount(undefined, 200), undefined);
});

test("a list as long as its cap is taken to be cut", () => {
  assert.equal(cutNote(200, 200, "entries"), "Only the first 200 entries are shown.");
  assert.equal(cutNote(500, 500, "files", "Older files are on their tasks."), "Only the first 500 files are shown. Older files are on their tasks.");
  assert.equal(cappedCount(200, 200), "200+");
});
