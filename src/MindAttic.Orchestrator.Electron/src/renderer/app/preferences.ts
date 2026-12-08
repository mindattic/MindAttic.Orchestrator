import type { SettingsContribution } from "@mindattic/electron-shell";
import { themes } from "@mindattic/electron-tokens";

/** The dashboard's font setting's key; its values are Core's Font choices (OrchestratorVaultSettings.Font). */
export const FONT_KEY = "orchestrator.font";

export const FONTS = ["Segoe UI", "Outfit"] as const;

export type FontChoice = (typeof FONTS)[number];

/** The font stack for a saved choice, as WPF's FontChoice.For: Outfit when it names Outfit (any case), else Segoe UI. */
export function fontStack(choice: string | undefined): string {
  return choice?.trim().toLowerCase() === "outfit"
    ? "'Outfit', 'Segoe UI', system-ui, sans-serif"
    : "'Segoe UI', system-ui, sans-serif";
}

/**
 * Core's Theme (Dark or Light, the only two WPF's switch knows) for a kit theme choice: its kind, or undefined for System,
 * which follows this machine's colour scheme and so isn't shared with the other nodes.
 */
export function themeSetting(choice: string): "Dark" | "Light" | undefined {
  const kind = themes.find((theme) => theme.name === choice)?.kind;
  return kind === "dark" ? "Dark" : kind === "light" ? "Light" : undefined;
}

/**
 * Settings > Dashboard: the font, kept on this machine and sent to Core (cmd.settings.set Font) so WPF and the other mesh
 * nodes take it as they take WPF's. The theme is the kit's Appearance section; its Dark or Light goes to Core the same way.
 */
export const dashboardSettings: SettingsContribution = {
  id: "orchestrator.dashboard",
  title: "Dashboard",
  description:
    "The dashboard's own preferences. Each change is saved in the Orchestrator's settings and shared with every mesh node, as WPF's switches are. The terminals keep their monospace font.",
  fields: [
    {
      key: FONT_KEY,
      type: "enum",
      label: "Font",
      description: "Segoe UI (the default) or Outfit, in every window, menu and tooltip.",
      default: "Segoe UI",
      options: FONTS.map((font) => ({ value: font, label: font })),
    },
  ],
};
