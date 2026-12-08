import { SidebarNav } from "@mindattic/electron-shell";
import { UserSettingsHost } from "./LoginMenu";
import { OrgStrip } from "./OrgStrip";
import { SidebarTree } from "./SidebarTree";

/** The Code area's sidebar: its pages, then the org strip and the machines > logins > CLIs tree. */
export function CodeSidebar() {
  return (
    <>
      <SidebarNav />
      <OrgStrip />
      <SidebarTree />
      <UserSettingsHost />
    </>
  );
}
