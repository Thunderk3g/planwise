/**
 * Ask before an action that deletes something or changes what a person may do. One place on
 * purpose: when the app gets its own confirm dialog, only this function changes.
 */
export function confirmThen(question: string, action: () => void) {
  if (window.confirm(question)) action();
}
