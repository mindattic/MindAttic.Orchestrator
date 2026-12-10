import { useEffect, useRef, useState, type KeyboardEvent, type ReactNode } from "react";
import { ASK_KEY_GUARD_MS, askTakesFocus, type AskKey, type FocusedElement } from "./permission";

export interface AskFrameProps {
  readonly title: ReactNode;
  /** What the ask was answered with, or null while it waits. */
  readonly resolved: string | null;
  /** A key pressed on the frame, with whether the frame may answer yet (see ASK_KEY_GUARD_MS). */
  readonly onKey: (key: AskKey, armed: boolean) => boolean;
  readonly testId: string;
  readonly children: ReactNode;
}

function focusedElement(): FocusedElement | null {
  const el = document.activeElement;
  if (!(el instanceof HTMLElement) || el === document.body) return null;
  if (el instanceof HTMLInputElement || el instanceof HTMLTextAreaElement) return { editable: true, text: el.value };
  if (el.isContentEditable) return { editable: true, text: el.textContent };
  return { editable: false, text: "" };
}

function fromTextField(target: EventTarget): boolean {
  return target instanceof HTMLInputElement || target instanceof HTMLTextAreaElement || (target instanceof HTMLElement && target.isContentEditable);
}

/**
 * A transcript card that waits for the person's answer (M.ORCH-T3671): it takes focus when it appears unless they are
 * typing elsewhere, hands its keys to `onKey`, and once answered, from this page or another, says with what.
 */
export function AskFrame({ title, resolved, onKey, testId, children }: AskFrameProps) {
  const ref = useRef<HTMLDivElement>(null);
  const [armed, setArmed] = useState(true);
  const waiting = resolved === null;
  useEffect(() => {
    if (!waiting || !ref.current || !askTakesFocus(focusedElement())) return;
    ref.current.focus({ preventScroll: false });
    setArmed(false);
    const timer = setTimeout(() => {
      setArmed(true);
    }, ASK_KEY_GUARD_MS);
    return () => {
      clearTimeout(timer);
    };
  }, [waiting]);
  const keyDown = (e: KeyboardEvent<HTMLDivElement>) => {
    const key: AskKey = {
      key: e.key,
      ctrlKey: e.ctrlKey,
      altKey: e.altKey,
      metaKey: e.metaKey,
      fromTextField: fromTextField(e.target),
    };
    if (onKey(key, armed)) e.preventDefault();
  };
  return (
    <div
      ref={ref}
      className={waiting ? "orch-ask orch-ask--waiting" : "orch-ask"}
      tabIndex={waiting ? 0 : -1}
      onKeyDown={waiting ? keyDown : undefined}
      data-testid={testId}
    >
      <div className="orch-ask__title">{title}</div>
      {children}
      {!waiting && <div className="orch-chat__meta">{resolved}</div>}
    </div>
  );
}
