import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { AccessToken, UserSummary } from '../../api/types';

/** The names said one by one; the others are counted. */
const NAMED = 3;

/**
 * What becomes of the access tokens a user made, for whoever is about to end them: `ended` when the user is deleted or is no
 * administrator any more, `paused` when they are disabled. Null when they made none. Programs stop without a word of their own, so
 * where the tokens could not be read it says that there may be some.
 */
export function useMadeTokens(user: UserSummary | null): {
  ended: string | null;
  paused: string | null;
} {
  const { t } = useTranslation('core');
  const api = useApi();
  const maker = user !== null && user.level === 'full' ? user.id : null;
  const [names, setNames] = useState<string[] | null>(null);
  useEffect(() => {
    if (maker === null) return;
    let current = true;
    api.listAccessTokens().then(
      (tokens: AccessToken[]) => {
        if (!current) return;
        setNames(tokens.filter((token) => token.createdById === maker).map((token) => token.name));
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api, maker]);

  if (maker === null || names?.length === 0) return { ended: null, paused: null };
  if (names === null) {
    return { ended: t('accessTokens.endedMaybe'), paused: t('accessTokens.pausedMaybe') };
  }
  const first = names.slice(0, NAMED).join(', ');
  const said = {
    count: names.length,
    names:
      names.length <= NAMED
        ? first
        : t('accessTokens.namesAndMore', { names: first, count: names.length - NAMED }),
  };
  return { ended: t('accessTokens.ended', said), paused: t('accessTokens.paused', said) };
}
