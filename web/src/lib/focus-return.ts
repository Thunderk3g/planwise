/**
 * Giving the keyboard focus back to the control that opened a dialog, when the dialog closes.
 *
 * Radix does this for a dialog that has its own trigger. Planwise opens most dialogs from
 * state (a row's "⋯" menu, a button that first asks the server something), where Radix has
 * no trigger to go back to and the focus would land on the page body: a keyboard user then
 * starts again from the top of the page.
 *
 * - DialogContent and AlertDialogContent call `useFocusReturn()`, so every Modal,
 *   ConfirmDialog and `useConfirm()` question hands the focus back by itself.
 * - A dialog opened from a menu item is the awkward case: by the time the dialog closes the
 *   menu item is gone. DropdownMenuItem therefore notes its menu's button when an item is
 *   chosen (`rememberMenuTrigger`), and the dialog that opens next goes back to that button.
 */
import { useRef } from "react";

let menuTrigger: { element: HTMLElement; at: number } | null = null;

/** How long after a menu item was chosen a dialog still counts as opened by it. */
const MENU_WINDOW_MS = 1500;

/** Called with a menu item when it is chosen: notes the button that opened its menu. */
export function rememberMenuTrigger(item: Element) {
  const menu = item.closest('[role="menu"]');
  const id = menu?.getAttribute("aria-labelledby");
  const trigger = id ? document.getElementById(id) : null;
  menuTrigger = trigger ? { element: trigger, at: Date.now() } : null;
}

/** The control a dialog that is opening right now should give the focus back to. */
function openerNow(): HTMLElement | null {
  const active = document.activeElement;
  const usable = active instanceof HTMLElement && active !== document.body && !active.closest('[role="menu"]');
  if (usable) return active;
  // Nothing has the focus, or a menu item that is about to go: the menu's own button.
  if (menuTrigger && Date.now() - menuTrigger.at < MENU_WINDOW_MS) return menuTrigger.element;
  return null;
}

/**
 * Handlers for a Radix dialog's content. The opener is read just before the dialog takes the
 * focus, and focused again when the dialog has closed, if it is still on the page.
 */
export function useFocusReturn() {
  const opener = useRef<HTMLElement | null>(null);
  return {
    onOpenAutoFocus: () => {
      opener.current = openerNow();
    },
    onCloseAutoFocus: (event: Event) => {
      const element = opener.current;
      opener.current = null;
      if (element?.isConnected && !event.defaultPrevented) {
        event.preventDefault();
        element.focus();
      }
    },
  };
}
