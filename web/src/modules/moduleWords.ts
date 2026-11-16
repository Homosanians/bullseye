import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';

/**
 * A module's own words by key: its text catalog, whose namespace is the module's id,
 * loaded on the first ask. For keys a module names in its manifest or its files (a figure's label,
 * what a model does), which the core cannot write as literals. Null while the catalog lacks the
 * key: not loaded yet, or a key it does not have; the caller then says something of its own.
 */
export function useModuleWords(
  modules: readonly string[],
): (module: string, key: string) => string | null {
  const { i18n } = useTranslation('core');
  const [, loaded] = useState(0);
  const names = [...new Set(modules)].sort().join(',');
  useEffect(() => {
    if (names === '') return;
    let current = true;
    i18n.loadNamespaces(names.split(',')).then(
      () => {
        if (current) loaded((n) => n + 1);
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [i18n, names]);
  return (module, key) => {
    // The page's language first, then English.
    for (const language of [i18n.language, 'en']) {
      const words: unknown = i18n.getResource(language, module, key);
      if (typeof words === 'string' && words.length > 0) return words;
    }
    return null;
  };
}
