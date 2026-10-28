/*
 * The words of the network page that the settings search also holds (catalog.ts): the (i) texts.
 * Ports, host names and proxy settings are set at start, in the .env file; the page only shows
 * them, and each tip names the variable to change (decision Q14).
 */

export const PUBLIC_ADDRESS_INFO =
  'Share links and invites are built from this address. Leave it empty to use the address you opened Bullseye by.';

/** The (i) of a fact that only the start settings change: names the variable, never offers an edit. */
export const startTip = (variable: string, what: string) =>
  `${what} Set at start, not here: change the ${variable} line in the .env file and restart Bullseye.`;

export const HOST_NAME_INFO =
  "The name the server has on its network. In a container this is the container's id, not a name you chose.";

export const HTTPS_PORT_INFO =
  'The port Bullseye serves HTTPS on. Set at start, not here: change the BULLSEYE_HTTPS_PORT line in the .env file and restart Bullseye. When Docker maps it to another port on the host, BULLSEYE_PUBLIC_HTTPS_PORT names the port people use.';

export const HTTP_PORT_INFO = startTip(
  'BULLSEYE_HTTP_PORT',
  'The plain HTTP port. Reached directly it only sends people to HTTPS; behind a proxy it is the one port served.',
);

export const PROXY_INFO = startTip(
  'BULLSEYE_PROXY',
  'On when a reverse proxy in front of Bullseye ends HTTPS.',
);

export const BASE_PATH_INFO = startTip(
  'BULLSEYE_BASE_PATH',
  'The path a proxy serves Bullseye under, such as /bullseye.',
);

export const TRUSTED_PROXIES_INFO = startTip(
  'BULLSEYE_TRUSTED_PROXIES',
  'The proxies whose forwarded headers Bullseye believes.',
);

export const HOSTNAMES_INFO = startTip(
  'BULLSEYE_HOSTNAMES',
  'The names Bullseye answers to, besides its addresses.',
);

export const CERT_ADDRESSES_INFO = startTip(
  'BULLSEYE_CERT_ADDRESSES',
  'The addresses put in the certificate Bullseye makes for itself. Only private addresses can be in it.',
);

export const PHONE_CERTIFICATE_INFO =
  'Install this certificate on a phone so that it trusts this server: push notifications need it. Bullseye made it for itself, and it vouches only for private addresses and local names (.local, .lan, .home.arpa, .internal). Compare the fingerprint with the one the phone shows before you trust it. It is local-ca.pfx in the key directory: back it up, or every phone has to install a new one.';
