import assert from "node:assert/strict";
import { test } from "node:test";

import { MENTION_BEFORE_CARET } from "./mentions.ts";

const typed = (text: string) => MENTION_BEFORE_CARET.exec(text)?.[2] ?? null;

test("an @ at the start or after a space opens the list", () => {
  assert.equal(typed("@"), "");
  assert.equal(typed("ask @rita"), "rita");
  assert.equal(typed("line one\n@bik"), "bik");
});

test("an @ inside a word (an email address) does not", () => {
  assert.equal(typed("rita@example"), null);
});

test("the list stays open for names written in Devanagari", () => {
  // Vowel signs and the virama are combining marks, not letters.
  for (const name of ["द", "दी", "सु", "क्ष", "दीपक", "सुनिता"]) assert.equal(typed(`@${name}`), name);
});

test("a space after the name closes the list", () => {
  assert.equal(typed("@rita "), null);
});
