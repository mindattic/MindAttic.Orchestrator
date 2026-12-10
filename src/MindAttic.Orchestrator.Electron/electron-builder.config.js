import { builderPreset } from "@mindattic/electron-build/builder";
import app from "./mindattic-electron.config.js";

/** The kit's builder preset with this app's options, for electron-builder --mac/--linux (the kit's release is Windows only). */
export default builderPreset({ ...app.builder, appName: app.appName });
