import type { StateOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";

export type AuditSlice = StateOf<typeof contract, "audit">;
export type AuditDrift = AuditSlice["drift"][number];
export type AuditMissing = AuditSlice["missing"][number];
export type AuditDuplicate = AuditSlice["duplicates"][number];

/** Said when cmd.audit.run answers false: a run is already going. */
export const AUDIT_BUSY = "An audit is already running.";

/** How many findings the last audit holds: drifted copies, missing files and duplicates. */
export const auditFindings = (slice: AuditSlice | undefined): number =>
  slice ? slice.drift.length + slice.missing.length + slice.duplicates.length : 0;

const percent = (similarity: number): string => `${Math.round(similarity * 100).toLocaleString()}%`;

/** The line under the Run audit button: when the last run was and what it scanned, or that none has run. */
export function auditSummary(slice: AuditSlice): string {
  if (slice.ranUtc === null) return slice.running ? "Running the first audit..." : "No audit has run yet.";
  return [
    slice.running ? "Running; the findings are the last run's" : "",
    `Ran ${new Date(slice.ranUtc).toLocaleString()}`,
    `${slice.reposScanned.toLocaleString()} repos`,
    `${slice.filesScanned.toLocaleString()} files`,
    `took ${(slice.tookMs / 1000).toLocaleString(undefined, { maximumFractionDigits: 1 })}s`,
  ]
    .filter(Boolean)
    .join(" · ");
}

/** A drifted copy's note: how like the most common copy it is and how many repos hold that copy. */
export const driftNote = (drift: AuditDrift): string =>
  `${percent(drift.similarity)} like the copy ${drift.canonicalCount.toLocaleString()} of ${drift.total.toLocaleString()} repos hold`;

/** A missing file's note: how many of the repos that could hold it do. */
export const missingNote = (missing: AuditMissing): string =>
  `${missing.haveIt.toLocaleString()} of ${missing.eligible.toLocaleString()} repos have it`;

/** A duplicate's note: how alike its files are, over how many repos, and where it would live. */
export const duplicateNote = (duplicate: AuditDuplicate): string =>
  [
    duplicate.identical ? "identical" : `${percent(duplicate.similarity)} alike`,
    `${duplicate.sharedLines.toLocaleString()} shared lines`,
    `${duplicate.repoCount.toLocaleString()} repos`,
    duplicate.suggestedHome ? `home: ${duplicate.suggestedHome}` : "",
  ]
    .filter(Boolean)
    .join(" · ");
