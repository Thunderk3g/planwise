import assert from "node:assert/strict";
import { test } from "node:test";

import { safeNext } from "./fragment.ts";

// safeNext resolves against the page's own origin.
(globalThis as { window?: unknown }).window = { location: { origin: "https://planwise.test" } };

test("a path inside Planwise is kept, with its query string and fragment", () => {
  assert.equal(safeNext("/p/OPS/list?status=open&assignee=me"), "/p/OPS/list?status=open&assignee=me");
  assert.equal(safeNext("/i/OPS-7#comments"), "/i/OPS-7#comments");
});

test("anything that could lead to another site goes home instead", () => {
  for (const value of [null, "", "https://evil.example/", "//evil.example", "/\\evil.example", "/\t/evil.example", "/\n/evil.example", "javascript:alert(1)", "p/OPS"]) {
    assert.equal(safeNext(value), "/", String(value));
  }
});
