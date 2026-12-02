interface ImportMetaEnv {
  /** "1" in development and e2e builds: the API is answered by src/api/mock.ts. */
  readonly VITE_API_MOCK?: string;
  /** "1" in development and e2e builds: the component gallery at #/gallery is part of the bundle. */
  readonly VITE_GALLERY?: string;
  /** Where the source of this build is published; a fork sets it (src/sourceCode.ts, CONTRIBUTING.md). */
  readonly VITE_SOURCE_URL?: string;
}

interface ImportMeta {
  readonly env: ImportMetaEnv;
}
