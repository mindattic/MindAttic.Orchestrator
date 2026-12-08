import { useEffect, useRef } from "react";
import { host } from "../host";
import { orchestratorNative } from "../native";

/**
 * WPF's DesktopPinWatcher for Electron's own window (M.ORCH-T4066): hands Main's window handle to cmd.desktop.pin in the setting
 * mode once mounted and each time the window comes to the front, so Core moves it to Desktop 1 while Default to Desktop 1 is on.
 * Mounted once as a status item; renders nothing.
 */
export function DesktopPinner() {
  const pin = host.useHostCall("cmd.desktop.pin");
  const latest = useRef(pin);

  useEffect(() => {
    latest.current = pin;
  }, [pin]);

  useEffect(() => {
    const read = orchestratorNative()?.windowHandle;
    if (!read) return undefined;
    const send = () => {
      void read()
        .then((hwnd) => (hwnd ? latest.current.call({ hwnd, mode: "setting" }) : undefined))
        .catch(() => undefined);
    };
    send();
    window.addEventListener("focus", send);
    return () => {
      window.removeEventListener("focus", send);
    };
  }, []);

  return null;
}
