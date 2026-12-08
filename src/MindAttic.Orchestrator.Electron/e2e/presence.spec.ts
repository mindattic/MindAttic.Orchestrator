// The window reports what it shows for presence (M.ORCH-T4057). Run only when the owner asks: npm run test:e2e, after npx mindattic-electron build.
import { expect, testWithFakeHost as test } from "@mindattic/electron-testing/playwright";

const tabs = {
  logins: [{ login: "someone@example.com", tabs: [{ id: "s1", kind: "terminal", repo: "MindAttic.Orchestrator", title: "Orchestrator" }] }],
};

test.use({
  appPath: ".",
  appName: "MindAttic.Orchestrator",
  fakeHostOptions: { state: { tabs }, methods: { "cmd.presence.report": () => true } },
});

test("the window reports its open tabs through cmd.presence.report", async ({ fakeHost }) => {
  const report = await fakeHost.calls.waitFor("cmd.presence.report");
  expect(report.params).toMatchObject({ open: ["s1"] });
  expect(Date.parse((report.params as { lastInputAt: string }).lastInputAt)).not.toBeNaN();
});
