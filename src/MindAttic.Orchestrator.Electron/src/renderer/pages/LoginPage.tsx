import { EmptyState } from "@mindattic/electron-react";
import { currentLocation, formatLocation, navigateTo, type PageProps } from "@mindattic/electron-shell";
import { useEffect, useRef } from "react";
import { parseRoute } from "../../shared/deeplink";
import { host } from "../host";
import { chosenPath } from "../restore";

/** login/{email}: one login's page, which opens on the tab the login last had on screen while that one is open (M.ORCH-T4349). */
export function LoginPage({ params }: PageProps) {
  const email = params.email ?? "";
  const tabs = host.useHostState("tabs");
  const sessions = host.useHostState("sessions");
  const settled = useRef<string | undefined>(undefined);

  useEffect(() => {
    if (!tabs || !sessions || settled.current === email) return;
    settled.current = email;
    const route = parseRoute(formatLocation(currentLocation()));
    if (route?.kind !== "login" || route.email.toLowerCase() !== email.toLowerCase()) return;
    const to = chosenPath(sessions.chosen, email, tabs);
    if (to) navigateTo(to, { replace: true });
  }, [email, tabs, sessions]);

  const count = tabs?.logins.find((entry) => entry.login === email)?.tabs.length ?? 0;
  return <EmptyState title={email} description={count === 1 ? "1 CLI" : `${count.toLocaleString()} CLIs`} />;
}
