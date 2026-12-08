import { toast } from "@mindattic/electron-react";
import { useSetting, useThemeChoice } from "@mindattic/electron-shell";
import { useCallback, useEffect, useRef } from "react";
import { host } from "../host";
import { FONT_KEY, fontStack, themeSetting } from "./preferences";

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
 * (cmd.settings.set), which saves it and shares it through the mesh UI replica as WPF's switches do. Renders nothing.
 */
export function PreferencesSync() {
  const [font] = useSetting<string>(FONT_KEY);
  const theme = useThemeChoice();
  const set = host.useHostCall("cmd.settings.set");
  useEffect(() => {
    document.documentElement.style.setProperty("--ma-font-family", fontStack(font));
  }, [font]);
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
      save("Font", value);
    },
    [save],
  );
  const saveTheme = useCallback(
    (value: string) => {
      save("Theme", value);
    },
    [save],
  );
  useOnChange(font, saveFont);
  useOnChange(themeSetting(theme), saveTheme);
  return null;
}
