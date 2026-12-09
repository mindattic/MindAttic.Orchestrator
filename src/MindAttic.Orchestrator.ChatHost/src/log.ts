import fs from "node:fs";
import path from "node:path";
import { redact, redactValue } from "./redact.js";

export type Level = "Debug" | "Information" | "Warning" | "Error" | "Critical";

export interface Logger {
  log(level: Level, message: string, fields?: Record<string, unknown>): void;
  info(message: string, fields?: Record<string, unknown>): void;
  warn(message: string, fields?: Record<string, unknown>): void;
  error(message: string, fields?: Record<string, unknown>): void;
}

/**
 * JSON lines, one file per day (chathost-YYYYMMDD.jsonl) under `dir`, every string redacted before it is written.
 * The MindAttic.Log sink comes from the Electron kit's main-process logger once it ships (M.COMP-T357).
 */
export function createLogger(dir: string, category = "ChatHost", now: () => Date = () => new Date()): Logger {
  fs.mkdirSync(dir, { recursive: true });
  const write = (level: Level, message: string, fields?: Record<string, unknown>): void => {
    const at = now();
    const entry = {
      Timestamp: at.toISOString(),
      Level: level,
      Category: category,
      Message: redact(message),
      ProcessId: process.pid,
      ...(fields ? { Properties: redactValue(fields) } : {}),
    };
    const day = at.toISOString().slice(0, 10).replaceAll("-", "");
    try {
      fs.appendFileSync(path.join(dir, `chathost-${day}.jsonl`), JSON.stringify(entry) + "\n");
    } catch {
      // A log write never takes ChatHost down.
    }
  };
  return {
    log: write,
    info: (m, f) => {
      write("Information", m, f);
    },
    warn: (m, f) => {
      write("Warning", m, f);
    },
    error: (m, f) => {
      write("Error", m, f);
    },
  };
}
