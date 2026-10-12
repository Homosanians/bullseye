interface ImportMetaEnv {
  /** "1" in development and e2e builds: the API is answered by src/api/mock.ts. */
  readonly VITE_API_MOCK?: string;
}

interface ImportMeta {
  readonly env: ImportMetaEnv;
}
