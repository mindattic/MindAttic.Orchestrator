import type { StatusItemContribution } from "@mindattic/electron-shell";
import { HostInfoStatus } from "../HostInfoStatus";

export const statusItems: readonly StatusItemContribution[] = [{ id: "host-info", align: "end", component: HostInfoStatus }];
