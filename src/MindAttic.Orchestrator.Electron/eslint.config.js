import kit from "@mindattic/electron-build/eslint";
import { defineConfig } from "eslint/config";

/** The kit's config; main and preload are type-checked with tsconfig.node.json, tests with tsconfig.test.json, the renderer with tsconfig.json. */
export default defineConfig(
  kit,
  {
    files: ["src/main/**/*.ts", "src/preload/**/*.ts"],
    languageOptions: {
      parserOptions: { projectService: false, project: "./tsconfig.node.json", tsconfigRootDir: import.meta.dirname },
    },
  },
  {
    files: ["test/**/*.ts", "e2e/**/*.ts"],
    languageOptions: {
      parserOptions: { projectService: false, project: "./tsconfig.test.json", tsconfigRootDir: import.meta.dirname },
    },
  },
);
