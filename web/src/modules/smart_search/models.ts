/**
 * What Smart search's models do, by the tasks its manifest's `models` lists, as keys
 * of the module's own catalog (`locales/<lang>/smart_search.json`).
 */
export const MODEL_TASK_KEYS: Readonly<Record<string, string>> = {
  image_embed: 'models.imageEmbed',
  text_embed: 'models.textEmbed',
};

/** What its switch says while a model of a task is not installed, by task, as keys of its catalog. */
export const MISSING_TASK_KEYS: Readonly<Record<string, string>> = {
  image_embed: 'models.missing.image_embed',
  text_embed: 'models.missing.text_embed',
};
