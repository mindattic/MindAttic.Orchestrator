import { Button, IconButton, Portal, Textbox } from "@mindattic/electron-react";
import { useRoute } from "@mindattic/electron-shell";
import { useEffect, useRef, useState, useSyncExternalStore } from "react";
import { parseRoute } from "../../shared/deeplink";
import { host } from "../host";
import { phoneBarRows, phoneLayout, phoneStatus, sayInputs, touchKeys, touchSequence, wantsCompact } from "./compact";
import { shownTerminal } from "./shownTerminal";
import { TopTabs } from "./TopTabs";
import "./phone.css";

const listeners = new Set<() => void>();
const notify = () => {
  for (const listener of listeners) listener();
};
const subscribe = (listener: () => void) => {
  listeners.add(listener);
  return () => listeners.delete(listener);
};

/** The layout slice's compact and the call that sets it, as PhoneLayoutHost last saw them. */
interface Compact {
  readonly on: boolean;
  readonly set: { readonly call: (params: { on: boolean }) => Promise<unknown> };
}

let compact: Compact | undefined;
let drawerOpen = false;

/** Compact layout's command: the phone layout at any width, or back to the width's own layout, on every mesh node
 * (cmd.layout.compact, M.ORCH-T4060). Nothing until the host is mounted. */
export function toggleCompact(): void {
  if (!compact) return;
  void compact.set.call({ on: !compact.on }).catch(() => undefined);
}

const setDrawer = (open: boolean) => {
  drawerOpen = open;
  document.documentElement.toggleAttribute("data-orch-drawer", open);
  notify();
};

/** Whether the shell shows a CLI's terminal (the touch keys and say row type into it), not another page over it. */
const onCliRoute = (): boolean => parseRoute(window.location.hash)?.kind === "cli";

/** Sends `data` to the CLI on screen; false when none is shown. */
function sendToShown(data: readonly string[]): boolean {
  const terminal = onCliRoute() ? shownTerminal() : undefined;
  if (!terminal) return false;
  for (const part of data) terminal.input(part);
  return true;
}

/**
 * WPF's phone layout (MainWindow.Compact) in Electron: below the breakpoints (or with Compact layout on) the root carries
 * data-orch-phone, which phone.css reads to drop the sidebar (a drawer the menu button opens), the status bar and their
 * readouts, and the touch bar takes the status bar's place: the say row (Send pastes the box into the CLI on screen and
 * presses Enter), the keys a phone keyboard lacks and the status line. Compact layout is the layout slice's, so every mesh
 * node shares it. Widening the window puts the desktop layout back. Mounted once as a
 * status item; the bar renders through a portal, so the hidden status bar doesn't hide it.
 */
export function PhoneLayoutHost() {
  const forced = host.useHostState("layout")?.compact ?? false;
  const setCompact = host.useHostCall("cmd.layout.compact");
  const [small, setSmall] = useState(() => wantsCompact(window.innerWidth, window.innerHeight, false));
  const phone = phoneLayout(small, forced);

  useEffect(() => {
    compact = { on: forced, set: setCompact };
    return () => {
      compact = undefined;
    };
  }, [forced, setCompact]);

  useEffect(() => {
    const onResize = () => {
      setSmall((now) => wantsCompact(window.innerWidth, window.innerHeight, now));
    };
    window.addEventListener("resize", onResize);
    return () => {
      window.removeEventListener("resize", onResize);
    };
  }, []);

  useEffect(() => {
    document.documentElement.toggleAttribute("data-orch-phone", phone);
    if (!phone) setDrawer(false);
  }, [phone]);

  useEffect(() => {
    // The drawer closes once a person or CLI is chosen in it.
    const onRoute = () => {
      if (drawerOpen) setDrawer(false);
    };
    window.addEventListener("hashchange", onRoute);
    return () => {
      window.removeEventListener("hashchange", onRoute);
    };
  }, []);

  return phone ? (
    <Portal>
      <TouchBar />
    </Portal>
  ) : null;
}

/** The phone layout's menu button (PhonePickers' DrawerButton): opens the sidebar as a drawer. Hidden on the desktop. */
export function PhonePickers() {
  const open = useSyncExternalStore(subscribe, () => drawerOpen);
  if (useRoute().area?.id !== "code") return null;
  return (
    <span className="orch-phone-pickers">
      <IconButton
        icon="☰"
        label="Show people and tickets"
        title="People, organizations and their tickets"
        aria-pressed={open}
        onClick={() => {
          setDrawer(!open);
        }}
      />
    </span>
  );
}

/** The touch bar (TouchBar): the say row over the touch keys on the Code area, the status line, then the area tabs; its
 * height kept in --orch-touchbar-height for the page above. */
export function TouchBar() {
  const bar = useRef<HTMLDivElement>(null);
  const rows = phoneBarRows(useRoute().area?.id);
  useEffect(() => {
    const element = bar.current;
    if (!element) return;
    const root = document.documentElement;
    const observer = new ResizeObserver(() => {
      root.style.setProperty("--orch-touchbar-height", `${String(element.offsetHeight)}px`);
    });
    observer.observe(element);
    return () => {
      observer.disconnect();
      root.style.removeProperty("--orch-touchbar-height");
    };
  }, []);
  return (
    <div className="orch-touchbar" ref={bar} role="toolbar" aria-label="Touch keys for the CLI" data-testid="touch-bar">
      {rows.cli ? <SayRow /> : null}
      {rows.cli ? (
        <div className="orch-touchbar__keys">
          {touchKeys.map((key) => (
            <Button
              key={key.name}
              className="orch-touchbar__key"
              tabIndex={-1}
              aria-label={key.label}
              title={key.tip}
              onMouseDown={(e) => {
                e.preventDefault();
              }}
              onClick={() => {
                sendToShown([touchSequence(key.name) ?? ""]);
              }}
            >
              {key.face}
            </Button>
          ))}
        </div>
      ) : null}
      <PhoneStatus />
      {rows.areas ? <TopTabs /> : null}
    </div>
  );
}

/** The phone layout's status line (PhoneStatus): the notices, this machine's RAM and first drive, and the repo count, wrapped. */
export function PhoneStatus() {
  const notices = host.useHostState("notices")?.notices ?? [];
  const stats = host.useHostState("hostStats");
  const repos = host.useHostState("repos");
  const parts = phoneStatus(notices, stats, repos?.repos.length);
  if (parts.length === 0) return null;
  return (
    <div className="orch-phonestatus" aria-live="polite" data-testid="phone-status">
      {parts.map((part) => (
        <span key={`${part.tone}|${part.text}`} className={`orch-phonestatus__part orch-phonestatus__part--${part.tone}`} title={part.title}>
          {part.text}
        </span>
      ))}
    </div>
  );
}

/** Talk to the CLI (SayRow): a phone keyboard or the OS's voice typing fills the box; Send or Enter pastes it and submits. */
export function SayRow() {
  const [text, setText] = useState("");
  const say = () => {
    const bracketed = shownTerminal()?.bracketed() ?? false;
    if (sendToShown(sayInputs(text, bracketed))) setText("");
  };
  return (
    <div className="orch-sayrow">
      <Textbox
        aria-label="Say to the CLI"
        fieldClassName="orch-sayrow__box"
        value={text}
        onValueChange={setText}
        onKeyDown={(e) => {
          if (e.key !== "Enter" || e.shiftKey || e.ctrlKey || e.altKey || e.metaKey) return;
          e.preventDefault();
          say();
        }}
      />
      <Button aria-label="Send to the CLI" onClick={say}>
        Send
      </Button>
    </div>
  );
}
