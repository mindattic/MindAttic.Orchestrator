import { EmptyState } from "@mindattic/electron-react";
import type { PageProps } from "@mindattic/electron-shell";

/** The Tickets area (tickets and tickets/{id}): a placeholder until its hierarchy tree lands (M.ORCH-T3903). */
export function TicketsPage({ params }: PageProps) {
  return <EmptyState title={params.id ?? "Tickets"} description="The tickets tree isn't in the Electron app yet." />;
}
