// End-to-end tests of the built app (npx mindattic-electron build first). Run only when the owner asks: npm run test:e2e.
import { defineConfig } from "@playwright/test";

export default defineConfig({
  testDir: ".",
  outputDir: "../artifacts/e2e",
  workers: 1,
});
