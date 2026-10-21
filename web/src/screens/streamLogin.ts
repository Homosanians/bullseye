/*
 * A login typed into a stream link, taken out in the form as the server takes it
 * out: before the host (rtsp://user:password@host/…) it leaves the link; in the query
 * (?user=…&password=…) its values give way to {username} and {password}, which the box fills in
 * only when it connects. Either way the user name and password go into the login fields.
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

/** The login a typed rtsp:// or rtsps:// link holds, taken out; null when it holds none. */
export function takeLogin(typed: string): TakenLogin | null {
  const text = typed.trim();
  const match = /^(rtsps?):\/\//i.exec(text);
  if (!match) return null;
  const scheme = text.slice(0, match[0].length - 3);
  let rest = text.slice(match[0].length);

  // The host starts after the last '@' before the path: '@' and ':' may stay in the password.
  const ends = ['/', '?', '#'].map((mark) => rest.indexOf(mark)).filter((index) => index >= 0);
  const authorityEnd = ends.length > 0 ? Math.min(...ends) : rest.length;
  const at = rest.lastIndexOf('@', authorityEnd - 1);
  if (at >= 0 && at < authorityEnd) {
    const login = rest.slice(0, at);
    const colon = login.indexOf(':');
    return {
      address: `${scheme}://${rest.slice(at + 1)}`,
      username: decode(colon < 0 ? login : login.slice(0, colon)),
      password: colon < 0 ? '' : decode(login.slice(colon + 1)),
      from: 'host',
    };
  }

  const question = rest.indexOf('?');
  if (question < 0) return null;
  const hash = rest.indexOf('#', question);
  const query = hash < 0 ? rest.slice(question + 1) : rest.slice(question + 1, hash);
  const pairs = query.split('&');
  if (!pairs.some((pair) => PASSWORD_NAMES.includes(nameOf(pair) ?? ''))) return null;
  let username = '';
  let password = '';
  const kept = pairs.map((pair) => {
    const name = nameOf(pair) ?? '';
    const isPassword = PASSWORD_NAMES.includes(name);
    if (!isPassword && !USER_NAMES.includes(name)) return pair;
    const equals = pair.indexOf('=');
    const value = decode(pair.slice(equals + 1));
    const placeholder = isPassword ? PASSWORD_PLACEHOLDER : USER_PLACEHOLDER;
    if (value !== placeholder) {
      if (isPassword) password = value;
      else username = value;
    }
    return `${pair.slice(0, equals + 1)}${placeholder}`;
  });
  if (username === '' && password === '') return null;
  rest = `${rest.slice(0, question + 1)}${kept.join('&')}${hash < 0 ? '' : rest.slice(hash)}`;
  return { address: `${scheme}://${rest}`, username, password, from: 'query' };
}
