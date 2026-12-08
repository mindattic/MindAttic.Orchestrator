import type { StatusItemContribution } from "@mindattic/electron-shell";
import { HostInfoStatus } from "../HostInfoStatus";
import { NoticesStatus } from "../notices/NoticesPanel";
import { NotificationsStatus } from "../notices/NotificationsStatus";

export const statusItems: readonly StatusItemContribution[] = [
  { id: "notices", align: "end", order: 10, component: NoticesStatus },
  { id: "notifications", align: "end", order: 20, component: NotificationsStatus },
  { id: "host-info", align: "end", order: 30, component: HostInfoStatus },
];
