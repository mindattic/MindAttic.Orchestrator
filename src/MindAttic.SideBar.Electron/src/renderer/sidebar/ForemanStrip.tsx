import { Button, confirm, toast } from "@mindattic/electron-react";
import { host } from "../host";
import { FOREMAN_MODES, foremanLine } from "./foreman";
import "./foreman.css";

/**
 * The Foreman (M.ORCH-T5556): its mode as a three-way switch (the ForemanMode setting, shared by every machine in the mesh) and
 * how many of this machine's CLIs work or sit idle. Turning it on is asked first: it reaches the other machines, and turns
 * /allocate on in idle CLIs.
 */
export function ForemanStrip() {
  const foreman = host.useHostState("foreman");
  const set = host.useHostCall("cmd.settings.set");
  if (typeof foreman?.daemonRunning !== "boolean") return null;
  const choose = async (mode: string) => {
    if (mode === foreman.mode) return;
    if (
      mode === "on" &&
      !(await confirm({
        title: "Turn the Foreman on?",
        message:
          "This turns it on for every machine in the mesh, not only this one. It turns on /allocate in idle CLIs and gives them their next ticket.",
        confirmLabel: "Turn on",
      }))
    )
      return;
    if ((await set.call({ setting: "ForemanMode", value: mode })) !== true)
      toast({ kind: "warning", title: "Foreman not changed", message: "The setting couldn't be saved; the log says why." });
  };
  return (
    <section className="orch-foreman" aria-label="Foreman">
      <div className="orch-foreman__bar">
        <span className="orch-foreman__name">Foreman</span>
        <div className="orch-foreman__modes" role="group" aria-label="Foreman mode, on every machine">
          {FOREMAN_MODES.map(({ value, label, tip }) => (
            <Button
              key={value}
              preset="MaPillToggle"
              size="sm"
              pressed={foreman.mode === value}
              disabled={set.loading}
              title={tip}
              onClick={() => void choose(value)}
            >
              {label}
            </Button>
          ))}
        </div>
      </div>
      <div className="orch-foreman__line" title="This machine's CLIs">
        {foremanLine(foreman)}
      </div>
    </section>
  );
}
