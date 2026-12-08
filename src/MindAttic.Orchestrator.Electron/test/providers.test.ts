// Settings > Provider and Model from cmd.providers.list's answer (M.ORCH-T4284); the menu itself is e2e/mainMenu.spec.ts. Run only when the owner asks: npm test.
import assert from "node:assert/strict";
import { test } from "node:test";
import {
  MODEL_MENU_ID,
  PROVIDER_MENU_ID,
  PROVIDERS_LOADING,
  modelItems,
  providerItems,
  providerLabel,
  providerPicks,
  withProviderMenus,
  type ProviderChoices,
} from "../src/renderer/app/providers.ts";

const choices: ProviderChoices = {
  default: "claude",
  providers: [
    { key: "Claude", name: "Claude", model: "sonnet", models: ["sonnet", "opus"] },
    { key: "Codex", name: "OpenAI Codex", models: ["gpt-5"] },
  ],
};

void test("a provider reads as its key, with its name when that differs", () => {
  assert.equal(providerLabel({ key: "Claude", name: "Claude" }), "Claude");
  assert.equal(providerLabel({ key: "Codex", name: "OpenAI Codex" }), "Codex (OpenAI Codex)");
});

void test("Provider lists every provider, the default checked whatever its case", () => {
  assert.deepEqual(providerItems(choices), [
    { id: "orchestrator.provider.Claude", label: "Claude", type: "checkbox", checked: true },
    { id: "orchestrator.provider.Codex", label: "Codex (OpenAI Codex)", type: "checkbox", checked: false },
  ]);
});

void test("Model lists each provider's models, the one it runs checked, then (CLI default)", () => {
  const [claude, codex] = modelItems(choices);
  assert.equal(claude?.label, "Claude");
  assert.deepEqual(claude.submenu?.map((item) => [item.label, item.checked]), [
    ["sonnet", true],
    ["opus", false],
    [undefined, undefined],
    ["(CLI default)", false],
  ]);
  assert.deepEqual(codex?.submenu?.map((item) => [item.label, item.checked]), [
    ["gpt-5", false],
    [undefined, undefined],
    ["(CLI default)", true],
  ]);
});

void test("every checkable item has a pick with its id; (CLI default) sends no model", () => {
  const picks = providerPicks(choices);
  const ids = [...providerItems(choices), ...modelItems(choices).flatMap((item) => item.submenu ?? [])]
    .map((item) => item.id)
    .filter((id) => id !== undefined);
  assert.deepEqual([...ids].sort(), picks.map((pick) => pick.id).sort());
  assert.equal(new Set(ids).size, ids.length);
  assert.deepEqual(picks.find((pick) => pick.id === "orchestrator.provider.Codex"), {
    id: "orchestrator.provider.Codex",
    call: "setDefault",
    provider: "Codex",
  });
  assert.deepEqual(picks.find((pick) => pick.id === "orchestrator.model.Claude.opus"), {
    id: "orchestrator.model.Claude.opus",
    call: "setModel",
    provider: "Claude",
    model: "opus",
  });
  assert.deepEqual(picks.find((pick) => pick.id === "orchestrator.model.Codex"), {
    id: "orchestrator.model.Codex",
    call: "setModel",
    provider: "Codex",
  });
});

void test("the Settings menu's Provider and Model take their submenus, and are disabled with why before the providers load", () => {
  const settings = {
    label: "Settings",
    submenu: [
      { id: "orchestrator.settings.vault", label: "Vault" },
      { id: PROVIDER_MENU_ID, label: "Provider" },
      { id: MODEL_MENU_ID, label: "Model" },
    ],
  };
  const loaded = withProviderMenus(settings, choices).submenu ?? [];
  assert.deepEqual(loaded[0], settings.submenu[0]);
  assert.equal(loaded[1]?.id, undefined);
  assert.deepEqual(loaded[1]?.submenu, providerItems(choices));
  assert.deepEqual(loaded[2]?.submenu, modelItems(choices));
  const waiting = withProviderMenus(settings, undefined).submenu ?? [];
  assert.deepEqual(waiting[1], { id: PROVIDER_MENU_ID, label: "Provider", enabled: false, toolTip: PROVIDERS_LOADING });
  assert.equal(waiting[2]?.enabled, false);
});
