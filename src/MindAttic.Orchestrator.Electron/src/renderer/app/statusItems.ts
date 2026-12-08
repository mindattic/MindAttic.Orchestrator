import type { StatusItemContribution } from "@mindattic/electron-shell";
import { CommitDialogsHost } from "../dialogs/CommitProjectsDialog";
import { NewCliDialogHost } from "../dialogs/NewCliDialog";
import { OpenProjectDialogHost } from "../dialogs/OpenProjectDialog";
import { WelcomeHost } from "../dialogs/WelcomeHost";
import { HostInfoStatus } from "../HostInfoStatus";
import { KeymapHost } from "./keymap";
import { MainMenuHost } from "./mainMenu";
import { PreferencesSync } from "./PreferencesSync";
import { NoticesStatus } from "../notices/NoticesPanel";
import { NoticeBadgesStatus } from "../notices/NotificationsModal";
import { NotificationsStatus } from "../notices/NotificationsStatus";
import { PhoneLayoutHost } from "../shell/PhoneLayout";
import { PresenceReporter } from "../shell/PresenceReporter";
import { TimelapseRecorder } from "../shell/TimelapseRecorder";
import { DesktopPinner } from "../shell/DesktopPinner";
import { TrayDaemon } from "../shell/TrayDaemon";
import { PeerAddDialogHost } from "../sidebar/PeerAddDialog";

export const statusItems: readonly StatusItemContribution[] = [
  { id: "notice-badges", align: "end", order: 5, component: NoticeBadgesStatus },
  { id: "notices", align: "end", order: 10, component: NoticesStatus },
  { id: "notifications", align: "end", order: 20, component: NotificationsStatus },
  { id: "host-info", align: "end", order: 30, component: HostInfoStatus },
  // The New CLI dialog: renders nothing until Dashboard > New CLI… opens it; mounted here so it has the host's context.
  { id: "new-cli-dialog", order: 1000, component: NewCliDialogHost },
  { id: "open-project-dialog", order: 1001, component: OpenProjectDialogHost },
  // The phone layout below the breakpoints: renders its touch bar through a portal, since it hides the status bar.
  { id: "phone-layout", order: 1002, component: PhoneLayoutHost },
  // Reports what this window shows for the other nodes' presence marks (cmd.presence.report); renders nothing.
  { id: "presence-reporter", order: 1003, component: PresenceReporter },
  // Keeps this window on Desktop 1 while Default to Desktop 1 is on (cmd.desktop.pin); renders nothing.
  { id: "desktop-pinner", order: 1004, component: DesktopPinner },
  // Tells Main whether the daemon runs (hostStats.daemonRunning) for the tray's dot, tooltip and Daemon line; renders nothing.
  { id: "tray-daemon", order: 1011, component: TrayDaemon },
  // Captures this window for the dashboard timelapse on Core's schedule (cmd.timelapse.due, cmd.timelapse.frame); renders nothing.
  { id: "timelapse-recorder", order: 1006, component: TimelapseRecorder },
  // Another mesh machine's "+ Add" (cmd.mesh.startOnPeer): renders nothing until a peer login's Add leaf opens it.
  { id: "peer-add-dialog", order: 1005, component: PeerAddDialogHost },
  // The menu bar's Roadmap, Open Tickets and admin shells, and About's version (host.info); renders nothing.
  { id: "main-menu-host", order: 1007, component: MainMenuHost },
  // Applies the dashboard font and sends a font or theme change to Core (cmd.settings.set); renders nothing.
  { id: "preferences-sync", order: 1008, component: PreferencesSync },
  // The keyboard commands' slices: the tabs they step through and the CLIs waiting (Ctrl+J); renders nothing.
  { id: "keymap-host", order: 1009, component: KeymapHost },
  // The commit dialogs: render nothing until the Git menu's commit items or a project's Commit… open one (cmd.commit.start).
  { id: "commit-dialogs", order: 1010, component: CommitDialogsHost },
  // The Welcome: renders nothing unless the welcome slice says a new user still has something to do (cmd.welcome.*, welcome.build).
  { id: "welcome", order: 1012, component: WelcomeHost },
];
