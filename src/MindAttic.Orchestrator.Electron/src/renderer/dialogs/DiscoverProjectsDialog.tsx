import { Button, Checkbox, Modal } from "@mindattic/electron-react";
import { useState } from "react";
import "./dialogs.css";
import { discoverAddLabel, discoverHeader, type DiscoveredRepo } from "./openProject";

/**
 * WPF's DiscoverProjectsWindow on the kit: every git repo under the workspace root that isn't on the roster yet, each ticked
 * to start with; Add hands the ticked ones to `onAdd` and closes once it's done, and Cancel or Esc can't close it while it
 * runs. A login menu's Discover projects… opens it with what cmd.projects.discover lists, and Add sends cmd.projects.add (M.ORCH-T4054).
 */
export function DiscoverProjectsDialog({
  repos,
  onAdd,
  onClose,
}: {
  readonly repos: readonly DiscoveredRepo[];
  readonly onAdd: (picked: readonly DiscoveredRepo[]) => Promise<boolean>;
  readonly onClose: () => void;
}) {
  const [unticked, setUnticked] = useState<ReadonlySet<string>>(new Set());
  const [busy, setBusy] = useState(false);
  const picked = repos.filter((r) => !unticked.has(r.path));
  const close = () => {
    if (!busy) onClose();
  };
  const add = async () => {
    if (busy || picked.length === 0) return;
    setBusy(true);
    let added = false;
    try {
      added = await onAdd(picked);
    } finally {
      setBusy(false);
    }
    if (added) onClose();
  };
  const tick = (path: string, on: boolean) => {
    setUnticked((was) => {
      const next = new Set(was);
      if (on) next.delete(path);
      else next.add(path);
      return next;
    });
  };

  return (
    <Modal
      open
      title="Discover Projects"
      size="md"
      onClose={close}
      footer={
        <>
          <Button onClick={close} disabled={busy}>
            Cancel
          </Button>
          <Button
            variant="primary"
            disabled={busy || picked.length === 0}
            title="Appends the picked repos to the Launcher's roster (settings.json), then refreshes the project list"
            onClick={() => void add()}
          >
            {discoverAddLabel(picked.length)}
          </Button>
        </>
      }
    >
      <div className="orch-open-project" data-testid="discover-projects-dialog">
        <p className="orch-open-project__hint">{discoverHeader(repos.length)}</p>
        <div className="orch-discover__list">
          {repos.map((repo) => (
            <Checkbox key={repo.path} title={repo.path} checked={!unticked.has(repo.path)} onCheckedChange={(on) => { tick(repo.path, on); }}>
              {repo.name}
            </Checkbox>
          ))}
        </div>
      </div>
    </Modal>
  );
}
