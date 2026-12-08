/**
 * When the shown CLI's terminal takes the keyboard back, ported from WPF's MainWindow.PinTerminalFocus and KeepsFocus
 * (M.ORCH-T846): after the page shows, attaches again or its window comes forward. It stays put while the window isn't
 * focused, a dialog is open, the terminal isn't on screen, or focus is somewhere the person chose: a text box, an open
 * menu or popup. With `onlyIfLost` it only takes back focus that went nowhere, so tabbing round the page still works.
 */

/** Where the keyboard is now. */
export type FocusedKind = "none" | "terminal" | "text" | "popup" | "other";

export interface FocusContext {
  readonly windowFocused: boolean;
  readonly dialogOpen: boolean;
  readonly terminalVisible: boolean;
  readonly focused: FocusedKind;
}

export function shouldPinFocus(context: FocusContext, onlyIfLost = false): boolean {
  if (!context.windowFocused || context.dialogOpen || !context.terminalVisible) return false;
  switch (context.focused) {
    case "none":
      return true;
    case "other":
      return !onlyIfLost;
    default:
      return false;
  }
}

const POPUP = '[role="menu"], [role="listbox"], [role="dialog"], [popover]';
const TEXT = 'input, textarea, select, [contenteditable=""], [contenteditable="true"]';

/** What `element` (document.activeElement) is, against the terminal's own `screen`. */
export function focusedKind(element: Element | null, screen: Element): FocusedKind {
  if (!element || element === element.ownerDocument.body || element === element.ownerDocument.documentElement) return "none";
  if (screen.contains(element)) return "terminal";
  if (element.closest(POPUP)) return "popup";
  if (element.matches(TEXT)) return "text";
  return "other";
}

/** Whether a modal dialog is open over the page. */
export function dialogOpen(document: Document): boolean {
  return document.querySelector('dialog[open], [role="dialog"][aria-modal="true"], [role="alertdialog"]') !== null;
}

/**
 * Whether a menu or another of the kit's popovers is open. It holds the keyboard as a dialog does, wherever focus is
 * (M.ORCH-T4323): Escape typed into the terminal never reaches the popover to close it.
 */
export function popupOpen(document: Document): boolean {
  return document.querySelector('.ma-popover, [role="menu"]') !== null;
}

/**
 * Hands the keyboard to a popover that opened while the terminal had it: a menu's first item, else nowhere. The kit's
 * menu can't take it itself from a terminal that kept focus through the press that opened it.
 */
export function yieldToPopup(document: Document, screen: Element): void {
  const active = document.activeElement;
  if (!(active instanceof HTMLElement) || !screen.contains(active)) return;
  const popup = document.querySelector(".ma-popover");
  if (!popup) return;
  popup.querySelector<HTMLElement>('[role^="menuitem"]:not([aria-disabled="true"])')?.focus();
  if (document.activeElement === active) active.blur();
}

/**
 * Keeps a right press on a tab from selecting it: the kit's tab strip selects whichever tab takes focus, and any mouse
 * button's press focuses one. With the press's default prevented the tab's context menu still opens.
 */
export function keepTabOnRightPress(event: MouseEvent): void {
  if (event.button === 2 && event.target instanceof Element && event.target.closest('[role="tab"]')) event.preventDefault();
}
