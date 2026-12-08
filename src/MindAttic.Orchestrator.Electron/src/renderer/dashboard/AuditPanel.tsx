import { Badge, Button, EmptyState } from "@mindattic/electron-react";
import { useState } from "react";
import { host } from "../host";
import { listLabel } from "../work/work";
import {
  AUDIT_BUSY,
  auditFindings,
  auditSummary,
  driftNote,
  duplicateNote,
  missingNote,
  type AuditSlice,
} from "./audit";
import "../work/work.css";

/** The Audit view over an audit slice: Run audit (cmd.audit.run), the last run's line, then drift, missing files and duplicates. */
export function AuditView({ slice }: { readonly slice: AuditSlice }) {
  const run = host.useHostCall("cmd.audit.run");
  const [sending, setSending] = useState(false);
  const [message, setMessage] = useState("");
  const onRun = () => {
    setSending(true);
    setMessage("");
    void run
      .call({})
      .then(
        (started) => {
          setMessage(started === false ? AUDIT_BUSY : "");
        },
        (error: unknown) => {
          setMessage(error instanceof Error ? error.message : String(error));
        },
      )
      .finally(() => {
        setSending(false);
      });
  };
  return (
    <div className="orch-work" data-testid="audit-view">
      <div className="orch-work__row">
        <Button
          busy={slice.running}
          disabled={slice.running || sending}
          title="Scan the workspace for drifted, missing and duplicated files"
          onClick={onRun}
          data-testid="audit-run"
        >
          Run audit
        </Button>
        <span className="orch-work__note" data-testid="audit-summary">
          {auditSummary(slice)}
        </span>
      </div>
      {message && (
        <p className="orch-work__note" role="status">
          {message}
        </p>
      )}
      {slice.error !== null && (
        <p className="orch-work__row" role="alert" data-testid="audit-error">
          <Badge kind="bad">Failed</Badge>
          <span className="orch-work__line" title={slice.error}>
            {slice.error}
          </span>
        </p>
      )}
      {auditFindings(slice) === 0 && slice.ranUtc !== null && slice.error === null && (
        <p className="orch-work__empty">The last audit found nothing.</p>
      )}
      {slice.drift.length > 0 && (
        <section className="orch-work__group" aria-label="Drift">
          <h3 className="orch-work__heading">{listLabel("Drift", slice.drift.length)}</h3>
          <ul className="orch-work__list">
            {slice.drift.map((drift) => (
              <li
                key={drift.path}
                className="orch-work__row"
                title={`${drift.path}\n${drift.canonicalPath}`}
                data-testid="audit-drift"
              >
                <span className="orch-work__repo">{drift.repo}</span>
                <span className="orch-work__line">{drift.file}</span>
                {drift.custom && <Badge kind="info">Custom</Badge>}
                <span className="orch-work__note">{driftNote(drift)}</span>
              </li>
            ))}
          </ul>
        </section>
      )}
      {slice.missing.length > 0 && (
        <section className="orch-work__group" aria-label="Missing files">
          <h3 className="orch-work__heading">{listLabel("Missing files", slice.missing.length)}</h3>
          <ul className="orch-work__list">
            {slice.missing.map((missing) => (
              <li
                key={`${missing.repo}|${missing.file}`}
                className="orch-work__row"
                title={missing.examplePath}
                data-testid="audit-missing"
              >
                <span className="orch-work__repo">{missing.repo}</span>
                <span className="orch-work__line">{missing.file}</span>
                <span className="orch-work__note">{missingNote(missing)}</span>
              </li>
            ))}
          </ul>
        </section>
      )}
      {slice.duplicates.length > 0 && (
        <section className="orch-work__group" aria-label="Duplicates">
          <h3 className="orch-work__heading">{listLabel("Duplicates", slice.duplicates.length)}</h3>
          <ul className="orch-work__list">
            {slice.duplicates.map((duplicate) => {
              const paths = duplicate.files.map((file) => `${file.repo}: ${file.path}`);
              return (
                <li
                  key={paths.join("|")}
                  className="orch-work__row"
                  title={paths.join("\n")}
                  data-testid="audit-duplicate"
                >
                  <span className="orch-work__line">{paths.join(" · ")}</span>
                  {duplicate.widespread && <Badge kind="neutral">Widespread</Badge>}
                  <span className="orch-work__note">{duplicateNote(duplicate)}</span>
                </li>
              );
            })}
          </ul>
        </section>
      )}
    </div>
  );
}

/** The Dashboard window's Audit tab: WPF's Audit tab from the audit slice. */
export function AuditPanel() {
  const slice = host.useHostState("audit");
  return slice ? <AuditView slice={slice} /> : <EmptyState title="Audit" description="Connecting to the backend..." />;
}
