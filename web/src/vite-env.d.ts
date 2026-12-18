/// <reference types="vite/client" />

/** The id of this build (vite.config.ts): the shell compares it with the deployed version.json. */
declare const __EOLENT_BUILD_ID__: string;

interface ImportMetaEnv {
  readonly VITE_AUTHORITY: string;
  readonly VITE_CLIENT_ID: string;
  readonly VITE_SCOPE: string;
}
