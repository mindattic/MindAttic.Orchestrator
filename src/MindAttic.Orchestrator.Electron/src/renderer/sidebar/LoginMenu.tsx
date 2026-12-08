import { IconButton, Menu, type MenuItem } from "@mindattic/electron-react";
import { useRef, useState, useSyncExternalStore, type MouseEvent } from "react";
import { openDiscoverProjects, openOpenProjectDialog } from "../dialogs/OpenProjectDialog";
import { UserSettingsModal } from "../people/UserSettingsModal";
import { host } from "../host";
import { colourChoices, loginMenuEntries, type LoginCardEntry } from "./loginCards";

let settingsFor: string | undefined;
const listeners = new Set<() => void>();
const setSettingsFor = (email: string | undefined) => {
  settingsFor = email;
  for (const listener of listeners) listener();
};
const subscribe = (listener: () => void) => {
  listeners.add(listener);
  return () => listeners.delete(listener);
};

/** Opens User Settings for `email` (a login menu's User Settings…). */
export const openUserSettings = (email: string): void => {
  setSettingsFor(email);
};

/** Mounts User Settings while a login menu has it open; rendered once beside the sidebar tree, which drops rows off screen. */
export function UserSettingsHost() {
  const email = useSyncExternalStore(subscribe, () => settingsFor);
  return <UserSettingsModal email={email} onClose={() => { setSettingsFor(undefined); }} />;
}

/** Change Color's send: cmd.login.setColour for a login, null giving it its own colour again. */
export function useSetLoginColour(): (email: string, colour: string | null) => void {
  const set = host.useHostCall("cmd.login.setColour");
  return (email, colour) => void set.call(colour ? { login: email, colour } : { login: email });
}

/** Refresh projects' send: cmd.projects.refresh, saying so on the login. */
export function useRefreshProjects(): (email: string) => void {
  const refresh = host.useHostCall("cmd.projects.refresh");
  return (email) => void refresh.call({ login: email });
}

/** The login menu's items for `email`, each choosing what its WPF item does or saying why it can't yet. */
export function loginMenuItems(
  email: string,
  card: (Pick<LoginCardEntry, "signedIn" | "locked"> & { readonly color?: string | null }) | undefined,
  setColour: (email: string, colour: string | null) => void,
  refreshProjects?: (email: string) => void,
): MenuItem[] {
  return loginMenuEntries(card).map((entry) => ({
    ...entry,
    submenu:
      entry.id === "login.changeColor" && entry.enabled
        ? colourChoices(card?.color).map((choice) => ({
            id: `login.colour.${choice.colour ?? "own"}`,
            label: choice.label,
            type: "checkbox" as const,
            checked: choice.checked,
            onSelect: () => { setColour(email, choice.colour); },
          }))
        : undefined,
    onSelect:
      entry.id === "login.userSettings"
        ? () => { openUserSettings(email); }
        : entry.id === "login.openProject"
          ? () => { openOpenProjectDialog(email); }
          : entry.id === "login.refreshProjects" && refreshProjects
            ? () => { refreshProjects(email); }
            : entry.id === "login.discoverProjects"
              ? openDiscoverProjects
              : undefined,
  }));
}

/** A login card's "⋯": WPF's LoginTreeMoreButton, the same menu the row's right-click opens. */
export function LoginMenu({ email, name, card }: { readonly email: string; readonly name: string; readonly card: LoginCardEntry | undefined }) {
  const anchor = useRef<HTMLButtonElement>(null);
  const [open, setOpen] = useState(false);
  const setColour = useSetLoginColour();
  const refreshProjects = useRefreshProjects();
  const stop = (event: MouseEvent) => { event.stopPropagation(); };
  return (
    <span className="orch-login-card__more" onClick={stop} onMouseDown={stop}>
      <IconButton
        ref={anchor}
        icon={"⋯"}
        label={`More actions for ${name}`}
        title="Open Project, Refresh and Discover projects, User Settings, Change Color"
        onClick={() => { setOpen((was) => !was); }}
      />
      <Menu items={loginMenuItems(email, card, setColour, refreshProjects)} anchor={anchor} open={open} onClose={() => { setOpen(false); }} label={`${name}'s login`} align="end" />
    </span>
  );
}
