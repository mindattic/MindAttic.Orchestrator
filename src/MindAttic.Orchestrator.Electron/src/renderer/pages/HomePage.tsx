import { Button, EmptyState } from "@mindattic/electron-react";
import { host } from "../host";

export function HomePage() {
  const status = host.useHostState("app.status");
  const greet = host.useHostCall("app.greet");
  return (
    <EmptyState
      title={greet.data?.text ?? "MindAttic Orchestrator"}
      description={status ? `Greetings since ${status.startedAt}: ${String(status.greetings)}` : "Connecting to the backend..."}
      actions={
        <Button disabled={greet.loading} onClick={() => void greet.call({ name: "MindAttic Orchestrator" })}>
          Say hello
        </Button>
      }
    />
  );
}
