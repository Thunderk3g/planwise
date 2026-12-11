/**
 * Puts the keyboard focus back on a row's "⋯" menu button (RowActions) after a dialog or a
 * question that was opened from that menu has closed.
 *
 * Why it is needed: the dialog opens while the menu item still has the focus, and the menu
 * item is gone by the time the dialog closes, so the browser would drop the focus on the
 * page body and a keyboard user would start again from the top. `label` is the label given
 * to RowActions ("Actions for Marketing"), which is unique on a page.
 */
export function focusRowMenu(label: string) {
  window.setTimeout(() => {
    for (const button of document.querySelectorAll<HTMLButtonElement>("button[aria-label]")) {
      if (button.getAttribute("aria-label") === label) {
        button.focus();
        return;
      }
    }
  }, 0);
}
