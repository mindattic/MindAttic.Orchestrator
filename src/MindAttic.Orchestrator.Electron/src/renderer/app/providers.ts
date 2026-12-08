import type { MenuItemModel } from "@mindattic/electron-bridge";
import type { ResultOf } from "@mindattic/electron-bridge/contract";
import type contract from "@mindattic/orchestrator-contract";

/** cmd.providers.list's answer: the Launcher's providers, each one's model, and the default provider. */
export type ProviderChoices = ResultOf<typeof contract, "cmd.providers.list">;
export type ProviderChoice = ProviderChoices["providers"][number];

/** The Settings menu's Provider and Model items, which take their submenus from the providers at run time. */
export const PROVIDER_MENU_ID = "orchestrator.provider";
export const MODEL_MENU_ID = "orchestrator.model";

/** Why Provider and Model are disabled before cmd.providers.list answers. */
export const PROVIDERS_LOADING = "The Launcher's providers haven't been read yet.";

/** A provider's item, as WPF's ProviderMenu: its key, with its name when that differs. */
export const providerLabel = (provider: Pick<ProviderChoice, "key" | "name">): string =>
  provider.name === provider.key ? provider.key : `${provider.key} (${provider.name})`;

const same = (a: string, b: string) => a.toLowerCase() === b.toLowerCase();

/** One pick in the Provider or Model submenu: the menu item's id and what choosing it sends. */
export type ProviderPick =
  | { readonly id: string; readonly call: "setDefault"; readonly provider: string }
  | { readonly id: string; readonly call: "setModel"; readonly provider: string; readonly model?: string };

/** Every pick the two submenus offer: each provider as the default, then each provider's models and its CLI default. */
export function providerPicks(choices: ProviderChoices): ProviderPick[] {
  return [
    ...choices.providers.map((p) => ({ id: `${PROVIDER_MENU_ID}.${p.key}`, call: "setDefault" as const, provider: p.key })),
    ...choices.providers.flatMap((p) => [
      ...p.models.map((model) => ({ id: `${MODEL_MENU_ID}.${p.key}.${model}`, call: "setModel" as const, provider: p.key, model })),
      { id: `${MODEL_MENU_ID}.${p.key}`, call: "setModel" as const, provider: p.key },
    ]),
  ];
}

/** Settings > Provider's submenu, as WPF's ProviderMenu: every provider, the one projects open on checked. */
export function providerItems(choices: ProviderChoices): MenuItemModel[] {
  return choices.providers.map((p) => ({
    id: `${PROVIDER_MENU_ID}.${p.key}`,
    label: providerLabel(p),
    type: "checkbox",
    checked: same(p.key, choices.default),
  }));
}

/** Settings > Model's submenu, as WPF's ModelMenu: per provider its models, the one it runs checked, then (CLI default). */
export function modelItems(choices: ProviderChoices): MenuItemModel[] {
  return choices.providers.map((p) => ({
    label: p.key,
    submenu: [
      ...p.models.map((model) => ({
        id: `${MODEL_MENU_ID}.${p.key}.${model}`,
        label: model,
        type: "checkbox" as const,
        checked: p.model !== undefined && same(model, p.model),
      })),
      { type: "separator" as const },
      { id: `${MODEL_MENU_ID}.${p.key}`, label: "(CLI default)", type: "checkbox" as const, checked: p.model === undefined },
    ],
  }));
}

/** `item` with Provider and Model given their submenus from `choices`, anywhere under it; disabled with why before they load. */
export function withProviderMenus(item: MenuItemModel, choices: ProviderChoices | undefined): MenuItemModel {
  if (item.id === PROVIDER_MENU_ID || item.id === MODEL_MENU_ID) {
    const { id, ...rest } = item;
    if (!choices) return { ...item, enabled: false, toolTip: PROVIDERS_LOADING };
    return { ...rest, submenu: id === PROVIDER_MENU_ID ? providerItems(choices) : modelItems(choices) };
  }
  return item.submenu ? { ...item, submenu: item.submenu.map((child) => withProviderMenus(child, choices)) } : item;
}

let held: ProviderChoices | undefined;
const listeners = new Set<() => void>();

/** The providers as cmd.providers.list last answered; undefined until it has. */
export const providerChoices = (): ProviderChoices | undefined => held;

/** Keeps cmd.providers.list's answer for the menu and Open Project. */
export function setProviderChoices(next: ProviderChoices | undefined): void {
  held = next;
  for (const listener of listeners) listener();
}

export const subscribeProviderChoices = (listener: () => void): (() => void) => {
  listeners.add(listener);
  return () => listeners.delete(listener);
};
