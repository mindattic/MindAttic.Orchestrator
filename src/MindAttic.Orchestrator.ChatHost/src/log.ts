import { MindAtticLogger, type LogLevel } from "@mindattic/electron-main/log";
import { redact, redactValue } from "./redact.js";

export type Level = "Debug" | "Information" | "Warning" | "Error" | "Critical";

export interface Logger {
  log(level: Level, message: string, fields?: Record<string, unknown>): void;
  info(message: string, fields?: Record<string, unknown>): void;
  warn(message: string, fields?: Record<string, unknown>): void;
  error(message: string, fields?: Record<string, unknown>): void;
}

const kitLevel: Record<Level, LogLevel> = {
  Debug: "debug",
  Information: "info",
  Warning: "warn",
  Error: "error",
  Critical: "fatal",
};

/**
 * Rows in the Orchestrator's MindAttic.Log database (`%APPDATA%\MindAttic\Logging\<appId>\MindAttic.Log.db`, the one
 * the .NET apps and Electron main write), through the kit's sink. Every string is redacted here before the sink
 * redacts it again; the lines still queued are written when the process exits.
 */
export function createLogger(appId = "MindAttic.Orchestrator", category = "ChatHost"): Logger {
  const sink = MindAtticLogger.openSync(appId);
  process.on("exit", () => {
    sink.close();
  });
  const write = (level: Level, message: string, fields?: Record<string, unknown>): void => {
    try {
      sink.write(kitLevel[level], category, redact(message), {
        properties: { ProcessId: process.pid, ...(redactValue(fields ?? {}) as Record<string, unknown>) },
      });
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
