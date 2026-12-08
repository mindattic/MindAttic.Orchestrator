import { EmptyState } from "@mindattic/electron-react";
import type { PageProps } from "@mindattic/electron-shell";
import { host } from "../host";

/** login/{email}: one login's page. */
export function LoginPage({ params }: PageProps) {
  const email = params.email ?? "";
  const tabs = host.useHostState("tabs");
  const count = tabs?.logins.find((entry) => entry.login === email)?.tabs.length ?? 0;
  return <EmptyState title={email} description={count === 1 ? "1 CLI" : `${count.toLocaleString()} CLIs`} />;
}
