/**
 * What Smart search's models do, by the tasks its manifest's `models` lists, as keys
 * of the module's own catalog (`locales/<lang>/smart_search.json`).
 */
export const MODEL_TASK_KEYS: Readonly<Record<string, string>> = {
  image_embed: 'models.imageEmbed',
  text_embed: 'models.textEmbed',
};
