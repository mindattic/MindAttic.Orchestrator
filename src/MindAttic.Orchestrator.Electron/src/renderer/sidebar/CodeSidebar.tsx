import { SidebarNav } from "@mindattic/electron-shell";
import { SidebarTree } from "./SidebarTree";

/** The Code area's sidebar: its pages, then the machines > logins > CLIs tree. */
export function CodeSidebar() {
  return (
    <>
      <SidebarNav />
      <SidebarTree />
    </>
  );
}
