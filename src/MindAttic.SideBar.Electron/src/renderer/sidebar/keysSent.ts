import { toast } from "@mindattic/electron-react";

/** What became of an answer or a reply (M.ORCH-T5571), as cmd.cli.answer and cmd.cli.reply say it. */
interface KeysSent {
  readonly outcome: "sent" | "notSent" | "unknown";
  readonly why: string | null;
}

/** The warning for an answer or reply that wasn't sent, or may have been; none when it was. No result (the call was lost) is not known. */
export function keysWarning(sent: KeysSent | undefined, cli: string): { title: string; message: string } | undefined {
  if (sent?.outcome === "sent") return undefined;
  if (sent?.outcome === "notSent") return { title: "Not sent", message: `${cli}: ${sent.why ?? "it wasn't typed"}.` };
  return {
    title: "May have been sent",
    message: `${cli}: ${sent?.why ?? "nothing answered"}. Look at it before you send that again.`,
  };
}

/** Whether what a CLI asks is several questions, as the engine words them: each takes its own answer (M.ORCH-T5574). */
export const severalQuestions = (askingText: string | null | undefined): boolean => /^\d+ questions: /.test(askingText ?? "");

/** Shows {@link keysWarning}'s warning, when there is one. */
export function sayKeys(sent: KeysSent | undefined, cli: string): void {
  const warning = keysWarning(sent, cli);
  if (warning) toast({ kind: "warning", ...warning });
}
