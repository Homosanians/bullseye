/**
 * The modules whose manifest marks them `comingLater`: their work is not wired yet, so
 * the server reads them unavailable whatever models are present. Their unavailable state says
 * "Coming later" only, never that models are missing.
 */
export const COMING_LATER: ReadonlySet<string> = new Set(
  Object.values(
    import.meta.glob<{ id: string; comingLater?: boolean }>('./*/manifest.json', {
      eager: true,
      import: 'default',
    }),
  )
    .filter((manifest) => manifest.comingLater === true)
    .map((manifest) => manifest.id),
);
