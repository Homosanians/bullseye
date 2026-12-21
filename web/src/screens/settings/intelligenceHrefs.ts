import { areaHref } from '../areas';

/*
 * Apart from the tabs themselves (`intelligenceTabs`), which know every setting: the search results
 * link here from Live, and must not bring the settings screens into the first load.
 */

/** The address of a tab: `#/settings/intelligence/<tab>`. */
export const intelligenceTabHref = (tab: string): string =>
  `${areaHref('settings')}/intelligence/${encodeURIComponent(tab)}`;

/**
 * The model library, at the group that lists a model family when one is given
 * (`#/settings/intelligence/models/<family>`): where a missing model is installed. The family is
 * the server's (`missingModels`, a search's `missingFamily`), never a literal of the core.
 */
export const modelLibraryHref = (family?: string | null): string =>
  family
    ? `${intelligenceTabHref('models')}/${encodeURIComponent(family)}`
    : intelligenceTabHref('models');
