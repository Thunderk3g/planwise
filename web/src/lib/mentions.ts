/**
 * "@" followed by the start of a name, just before the caret: what opens the list of people
 * to mention in the editor.
 *
 * The name may contain combining marks (\p{M}) as well as letters. In Devanagari the vowel
 * signs and the virama are marks, not letters: without them "@दी", "@सु" or "@क्ष" did not
 * match, and the list closed at the second keystroke of almost any Nepali name.
 */
export const MENTION_BEFORE_CARET = /(^|\s)@([\p{L}\p{M}\p{N}._-]{0,30})$/u;
