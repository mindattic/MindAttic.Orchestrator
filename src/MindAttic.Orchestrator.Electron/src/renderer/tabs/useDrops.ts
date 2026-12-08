import { TAB_DRAG_TYPE, toast } from "@mindattic/electron-react";
import { useSyncExternalStore, type DragEvent } from "react";
import { host } from "../host";
import type { DropPlan } from "./drops";

let moving: ReadonlySet<string> = new Set();
const listeners = new Set<() => void>();

function setMoving(next: ReadonlySet<string>) {
  moving = next;
  for (const listener of listeners) listener();
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

/** The tabs whose move to another login, here or on another machine, hasn't landed yet; each shows a spinner until it does. */
export function useMovingTabs(): ReadonlySet<string> {
  return useSyncExternalStore(subscribe, () => moving);
}

/**
 * Runs a drop's plan: a reorder within one login's strip goes to cmd.tabs.reorder, a move to another login to cmd.tab.move, with
 * toNode when the login is another machine's (the CLI starts fresh there, then its tab here closes), a login dragged among its
 * machine's logins to cmd.logins.reorder.
 */
export function useRunDrop(): (plan: DropPlan) => void {
  const move = host.useHostCall("cmd.tab.move");
  const reorder = host.useHostCall("cmd.tabs.reorder");
  const reorderLogin = host.useHostCall("cmd.logins.reorder");
  return (plan) => {
    if (plan.kind === "reorderLogin") {
      const { nodeId, ...place } = plan.params;
      void reorderLogin.call({ machine: nodeId, ...place }).then((done) => {
        if (!done) toast({ kind: "error", message: "Couldn't reorder the login." });
      });
      return;
    }
    if (plan.kind === "reorderTab") {
      void reorder.call(plan.params).then((done) => {
        if (!done) toast({ kind: "error", message: "Couldn't reorder the CLI." });
      });
      return;
    }
    if (plan.kind !== "moveTab" && plan.kind !== "moveTabToNode") return;
    const { tabId, toLogin } = plan.params;
    const where = plan.kind === "moveTabToNode" ? `${toLogin} on ${plan.params.toNode}` : toLogin;
    setMoving(new Set([...moving, tabId]));
    void move
      .call(plan.params)
      .then((done) => {
        if (!done) toast({ kind: "error", message: `Couldn't move the CLI to ${where}.` });
      })
      .finally(() => {
        setMoving(new Set([...moving].filter((id) => id !== tabId)));
      });
  };
}

/** The tab key a drag carries from a kit TabStrip, or undefined (readable only on drop). */
export const draggedTab = (event: DragEvent): string | undefined =>
  event.dataTransfer.getData(TAB_DRAG_TYPE) || undefined;

/** Whether a drag carries a tab, readable while it hovers. */
export const carriesTab = (event: DragEvent): boolean => event.dataTransfer.types.includes(TAB_DRAG_TYPE);

/** Shows `text` as the drag's ghost in place of the browser's snapshot of the tab. */
export function setDragGhost(dataTransfer: DataTransfer, text: string) {
  const ghost = document.createElement("div");
  ghost.className = "orch-drag-ghost";
  ghost.textContent = text;
  document.body.appendChild(ghost);
  dataTransfer.setDragImage(ghost, 12, 12);
  setTimeout(() => {
    ghost.remove();
  }, 0);
}
