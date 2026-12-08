import { toast } from "@mindattic/electron-react";
import { setThemeChoice, themeChoice, useSetting, useThemeChoice } from "@mindattic/electron-shell";
import { useCallback, useEffect, useRef } from "react";
import { host } from "../host";
import { FONT_KEY, fontChoice, fontStack, themeSetting, themeToFollow } from "./preferences";

/** Runs `send` when `value` changes, never for the value this window opened with, so opening the app overwrites nothing. */
function useOnChange(value: string | undefined, send: (value: string) => void) {
  const last = useRef(value);
  useEffect(() => {
    if (value === undefined || value === last.current) return;
    last.current = value;
    send(value);
  }, [value, send]);
}

/**
 * The dashboard's preferences (M.ORCH-T3748): applies the font to the page and sends a font or theme change to Core
 * (cmd.settings.set), which saves it and shares it through the mesh UI replica as WPF's switches do. It follows the
 * preferences slice too (M.ORCH-T4086), so a theme or font changed in WPF, the Vault or on another mesh node shows here;
 * a value the settings already hold isn't sent back. Renders nothing.
 */
export function PreferencesSync() {
  const [font, setFont] = useSetting<string>(FONT_KEY);
  const theme = useThemeChoice();
  const held = host.useHostState("preferences");
  const heldTheme = held?.theme;
  const heldFont = held?.font;
  const set = host.useHostCall("cmd.settings.set");
  const now = useRef({ heldTheme, heldFont, font });
  useEffect(() => {
    now.current = { heldTheme, heldFont, font };
  }, [heldTheme, heldFont, font]);
  useEffect(() => {
    document.documentElement.style.setProperty("--ma-font-family", fontStack(font));
  }, [font]);
  const followed = useRef(false);
  useEffect(() => {
    if (heldTheme === undefined) return;
    const next = themeToFollow(heldTheme, themeChoice(), !followed.current);
    followed.current = true;
    if (next) setThemeChoice(next);
  }, [heldTheme]);
  useEffect(() => {
    if (heldFont === undefined) return;
    const next = fontChoice(heldFont);
    if (next !== fontChoice(now.current.font)) void setFont(next);
  }, [heldFont, setFont]);
  const save = useCallback(
    (setting: "Font" | "Theme", value: string) => {
      void set.call({ setting, value }).then((saved) => {
        if (saved === false)
          toast({
            kind: "warning",
            title: "Not saved",
            message: `The ${setting.toLowerCase()} wasn't saved to the settings.`,
          });
      });
    },
    [set],
  );
  const saveFont = useCallback(
    (value: string) => {
      const settings = now.current.heldFont;
      if (settings === undefined || fontChoice(settings) !== fontChoice(value)) save("Font", value);
    },
    [save],
  );
  const saveTheme = useCallback(
    (value: string) => {
      const settings = now.current.heldTheme;
      if (settings === undefined || (settings === "Light" ? "Light" : "Dark") !== value) save("Theme", value);
    },
    [save],
  );
  useOnChange(font, saveFont);
  useOnChange(themeSetting(theme), saveTheme);
  return null;
}
