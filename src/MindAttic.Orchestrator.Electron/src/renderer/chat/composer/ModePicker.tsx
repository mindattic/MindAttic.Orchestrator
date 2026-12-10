import { confirm, Select } from "@mindattic/electron-react";
import type { ChatPermissionMode } from "../../../shared/chat-contract";
import { chatClient } from "../useTranscript";
import { modeUnavailable, pickerModes, pickMode } from "./footer";

/** Asks before Bypass: it runs every tool, edits and commands included, without asking. */
export function confirmBypass(): Promise<boolean> {
  return confirm({
    title: "Bypass permissions?",
    message:
      "Claude will run every tool in this chat, file edits and shell commands included, without asking first. Use it only in a folder you can afford to lose changes in.",
    confirmLabel: "Bypass",
  });
}

/** Switches `chatId` to `mode`, confirming Bypass first; errors go to `onError`. */
export function changeMode(chatId: string, current: string | null, mode: ChatPermissionMode, onError: (message: string) => void): void {
  pickMode(chatClient(chatId), chatId, current, mode, confirmBypass).catch((e: unknown) => {
    onError(e instanceof Error ? e.message : String(e));
  });
}

export interface ModePickerProps {
  readonly chatId: string;
  /** The mode in effect, as the last `mode.changed` or `session.init` said; null before either. */
  readonly mode: string | null;
  readonly running: boolean;
  readonly disabled: boolean;
  readonly onError: (message: string) => void;
}

/**
 * The permission mode (M.ORCH-T3676): Default, Accept edits, Plan or Bypass. It shows the mode ChatHost reports, so a
 * change from any client shows here; Bypass is shown in the warning colour, needs a confirm and is never preselected.
 */
export function ModePicker({ chatId, mode, running, disabled, onError }: ModePickerProps) {
  const options = pickerModes.map((m) => {
    const unavailable = modeUnavailable(m.value, running);
    return { value: m.value, label: m.label, disabled: unavailable !== undefined, description: unavailable };
  });
  if (mode && !options.some((o) => o.value === mode)) options.push({ value: mode as ChatPermissionMode, label: mode, disabled: true, description: undefined });
  const bypass = mode === "bypassPermissions";
  return (
    <Select
      className={bypass ? "orch-composer__picker orch-composer__picker--danger" : "orch-composer__picker"}
      options={options}
      value={(mode ?? "default") as ChatPermissionMode}
      disabled={disabled}
      title="Permission mode (Shift+Tab cycles Default, Accept edits and Plan)"
      aria-label="Permission mode"
      onValueChange={(next) => {
        changeMode(chatId, mode, next, onError);
      }}
    />
  );
}
