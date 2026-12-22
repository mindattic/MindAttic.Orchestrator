import { useEffect } from "react";
import { host } from "../host";
import { setPollSeconds } from "./poll";

/** Keeps the page's poll interval (poll.ts) in step with the setting; draws nothing. */
export function PollPaceSync() {
  const seconds = host.useHostState("preferences")?.pollSeconds;
  useEffect(() => {
    if (seconds !== undefined) setPollSeconds(seconds);
  }, [seconds]);
  return null;
}
