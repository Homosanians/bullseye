import type { RefObject } from 'react';

/*
 * A login typed into a stream link, taken out in the form as the server takes it
 * out: before the host (rtsp://user:password@host/…) it leaves the link; in the query
 * (?user=…&password=…, or a user name alone) its values give way to {username} and {password},
 * which the box fills in only when it connects. Either way the user name and password go into the
 * login fields. A link the server would refuse (a raw @ after the host, two different logins) is
 * left as it is, for the server to explain.
 */

export interface TakenLogin {
  /** The link without the login. */
  address: string;
  username: string;
  password: string;
  /** Where the login was. */
  from: 'host' | 'query';
}

const USER_NAMES = ['user', 'username', 'usr', 'login', 'loginuse', 'account'];
const PASSWORD_NAMES = ['password', 'passwd', 'pwd', 'pass', 'psw', 'pswd', 'loginpas'];

/** The placeholders a link keeps where its login was. */
export const USER_PLACEHOLDER = '{username}';
export const PASSWORD_PLACEHOLDER = '{password}';

function decode(text: string): string {
  try {
    return decodeURIComponent(text);
  } catch {
    return text;
  }
}

const nameOf = (pair: string) => {
  const equals = pair.indexOf('=');
  return equals <= 0 ? null : decode(pair.slice(0, equals)).toLowerCase();
};

/** The login a typed rtsp:// or rtsps:// link holds, taken out; null when it holds none, or one the server must refuse. */
export function takeLogin(typed: string): TakenLogin | null {
  const text = typed.trim();
  const match = /^(rtsps?):\/\//i.exec(text);
  if (!match) return null;
  const scheme = text.slice(0, match[0].length - 3);
  let rest = text.slice(match[0].length);
  let username: string | null = null;
  let password: string | null = null;
  let from: 'host' | 'query' | null = null;

  // The host starts after the last '@' before the path: '@' and ':' may stay in the password.
  const ends = ['/', '?', '#'].map((mark) => rest.indexOf(mark)).filter((index) => index >= 0);
  const authorityEnd = ends.length > 0 ? Math.min(...ends) : rest.length;
  const at = rest.lastIndexOf('@', authorityEnd - 1);
  if (at >= 0 && at < authorityEnd) {
    const login = rest.slice(0, at);
    const colon = login.indexOf(':');
    username = decode(colon < 0 ? login : login.slice(0, colon));
    password = colon < 0 ? '' : decode(login.slice(colon + 1));
    rest = rest.slice(at + 1);
    from = 'host';
  }

  // An '@' after the host is a password with a raw '/', '?' or '#': the server says how to write it.
  const pathStart = ['/', '?', '#']
    .map((mark) => rest.indexOf(mark))
    .filter((index) => index >= 0)
    .reduce((first, index) => Math.min(first, index), Infinity);
  if (pathStart !== Infinity && rest.indexOf('@', pathStart) >= 0) return null;

  const question = rest.indexOf('?');
  const hash = rest.indexOf('#');
  if (question >= 0 && (hash < 0 || question < hash)) {
    const query = hash < 0 ? rest.slice(question + 1) : rest.slice(question + 1, hash);
    const pairs = query.split('&');
    let queryUser: string | null = null;
    let queryPassword: string | null = null;
    let changed = false;
    for (let index = 0; index < pairs.length; index++) {
      const pair = pairs[index] ?? '';
      const name = nameOf(pair) ?? '';
      const isPassword = PASSWORD_NAMES.includes(name);
      if (!isPassword && !USER_NAMES.includes(name)) continue;
      const equals = pair.indexOf('=');
      const value = decode(pair.slice(equals + 1));
      const placeholder = isPassword ? PASSWORD_PLACEHOLDER : USER_PLACEHOLDER;
      if (value !== placeholder) {
        const known: string | null = isPassword ? queryPassword : queryUser;
        if (known !== null && known !== value) return null;
        if (isPassword) queryPassword = value;
        else queryUser = value;
      }
      pairs[index] = `${pair.slice(0, equals + 1)}${placeholder}`;
      changed = true;
    }
    if (changed && (queryUser !== null || queryPassword !== null)) {
      if (
        from === 'host' &&
        ((queryUser !== null && queryUser !== username) ||
          (queryPassword !== null && queryPassword !== password))
      ) {
        return null;
      }
      username ??= queryUser ?? '';
      password ??= queryPassword ?? '';
      from ??= 'query';
      rest = `${rest.slice(0, question + 1)}${pairs.join('&')}${hash < 0 ? '' : rest.slice(hash)}`;
    }
  }

  if (from === null) return null;
  return {
    address: `${scheme}://${rest}`,
    username: username ?? '',
    password: password ?? '',
    from,
  };
}

/** The note a form shows once it has taken a login out of a link. */
export function takenNote(from: TakenLogin['from']): string {
  return from === 'host'
    ? 'The login was taken out of the link and put in the login fields.'
    : 'The login was taken out of the link and put in the login fields. The link keeps {username} and {password} where it was; the server fills them in only when it connects.';
}

/**
 * Takes a login typed into one of a form's links into its login fields: the user name into the
 * draft, the password into its input (never into state). A login that differs from one already in
 * the fields is left for the server to refuse. Null when nothing was taken.
 */
export function takeLinkLogin<
  Draft extends { mainAddress: string; subAddress: string; username: string },
>(
  field: 'mainAddress' | 'subAddress',
  from: Draft,
  passwordInput: RefObject<HTMLInputElement | null>,
): { next: Draft; note: string } | null {
  const taken = takeLogin(from[field]);
  if (!taken) return null;
  const typedUser = from.username.trim();
  const typedPassword = passwordInput.current?.value ?? '';
  const same = typedUser === taken.username && typedPassword === taken.password;
  if (!same && (typedUser !== '' || typedPassword !== '')) return null;
  if (passwordInput.current) passwordInput.current.value = taken.password;
  return {
    next: { ...from, [field]: taken.address, username: taken.username },
    note: takenNote(taken.from),
  };
}
