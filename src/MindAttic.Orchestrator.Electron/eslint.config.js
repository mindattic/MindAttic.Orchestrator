import kit from "@mindattic/electron-build/eslint";

export default [
  ...kit,
  {
    files: ["src/main/**/*.ts", "src/preload/**/*.ts"],
    languageOptions: { parserOptions: { projectService: false, project: "./tsconfig.node.json" } },
  },
  {
    files: ["test/**/*.ts", "e2e/**/*.ts"],
    languageOptions: { parserOptions: { projectService: false, project: "./tsconfig.test.json" } },
  },
];
