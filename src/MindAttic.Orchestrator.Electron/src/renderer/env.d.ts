declare module "*.css";

/** Vite's build flags the renderer reads; DEV is false in packaged builds, so code behind it is left out of them. */
interface ImportMetaEnv {
  readonly DEV: boolean;
}

interface ImportMeta {
  readonly env: ImportMetaEnv;
}
