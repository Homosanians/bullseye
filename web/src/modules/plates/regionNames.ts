/*
 * Apart from the settings fields (`fields.ts`): a plate read names its country with it, and a read
 * is drawn in Live's feed, which must not bring the plate formats and their settings row with it.
 */

/** Country names in the UI's language; English for a language `Intl` does not take (the pseudo-locale). */
export function regionNames(language: string): Intl.DisplayNames {
  try {
    return new Intl.DisplayNames([language], { type: 'region' });
  } catch {
    return new Intl.DisplayNames(['en'], { type: 'region' });
  }
}
