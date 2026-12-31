import {
  ACCESS_RIGHTS,
  ACCESS_TOKEN_NAME_MAX,
  type AccessRight,
  type AccessToken,
  type AccessTokenRequest,
} from '../../../api/types';

/** What the form begins with; it is the request it ends in. */
export type TokenDraft = AccessTokenRequest;

/** What each right is no use without, as the server holds it: a token never has the one and not the other. */
const NEEDS: Partial<Record<AccessRight, AccessRight>> = {
  images: 'read',
  names: 'read',
  switch_mode: 'see_mode',
};

const YEAR_MS = 365 * 86_400_000;
/** The server counts a token's end a moment before it writes when the token was made. */
const MOMENT_MS = 60_000;

/** The least a token can be for, so nobody gives more by not looking: it reads, and no picture and no name. */
export const NEW_DRAFT: TokenDraft = {
  name: '',
  rights: ['read'],
  cameras: null,
  expiresInDays: 365,
};

/** The rights in the order they are always said in. */
export const inOrder = (rights: ReadonlySet<string>): AccessRight[] =>
  ACCESS_RIGHTS.filter((right) => rights.has(right));

/** The form of a token that takes another's place: what that one has, and of the times offered never one longer than it had. */
export function draftOf(token: AccessToken): TokenDraft {
  const given =
    token.expires === null ? null : Date.parse(token.expires) - Date.parse(token.created);
  return {
    name: token.name,
    rights: token.rights,
    cameras: token.cameras,
    expiresInDays: given === null ? null : given < YEAR_MS - MOMENT_MS ? 30 : 365,
  };
}

/**
 * The form a program's link asks for: `?new=1&name=…&rights=read,images`. Only the name and the rights are taken from it. Which
 * cameras and how long are what an administrator must not find decided by whoever wrote the link, so anything of them in it is
 * left out, and so is a right that is not one. Null for an address that asks for no form.
 */
export function draftOfLink(query: string): TokenDraft | null {
  const asked = new URLSearchParams(query);
  if (asked.get('new') !== '1') return null;
  const rights = new Set<string>((asked.get('rights') ?? '').split(',').map((one) => one.trim()));
  for (const right of inOrder(rights)) {
    const need = NEEDS[right];
    if (need !== undefined) rights.add(need);
  }
  const known = inOrder(rights);
  return {
    ...NEW_DRAFT,
    // Marks that do not show, or that turn the text round, would make the name read as another one.
    name: (asked.get('name') ?? '')
      .replace(/[\p{Cc}\p{Cf}]/gu, '')
      .trim()
      .slice(0, ACCESS_TOKEN_NAME_MAX),
    rights: known.length === 0 ? NEW_DRAFT.rights : known,
  };
}
