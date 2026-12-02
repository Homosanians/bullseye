import { existsSync } from 'node:fs';
import path from 'node:path';
import { visit } from 'unist-util-visit';

// Pages link to each other by file, as `./models.md#the-face-models` or `../recording/index.md`, so a
// link works in an editor and on GitHub. This turns each such link into the page's address on the site:
// `/bullseye/models/#the-face-models`. A link to a file that does not exist fails the build.
//
// A translated page links by file too. When the target is not translated yet, the link still goes to the
// page in the reader's language, and Starlight shows the English text there with a notice.
export default function remarkMdLinks({ base, contentDir, locales }) {
  const root = path.resolve(contentDir);
  const prefix = base.replace(/\/$/, '');

  return (tree, file) => {
    const from = file.path ? path.resolve(file.path) : null;
    if (!from || !from.startsWith(root)) return;

    visit(tree, ['link', 'definition'], (node) => {
      const url = node.url;
      if (!url || /^[a-z][a-z0-9+.-]*:/i.test(url) || url.startsWith('#') || url.startsWith('/')) return;

      const [target, hash] = splitHash(url);
      if (!/\.mdx?$/.test(target)) return;

      const file_ = path.resolve(path.dirname(from), decodeURIComponent(target));
      const relative = path.relative(root, file_).split(path.sep).join('/');
      if (relative.startsWith('..')) throw new Error(`${from}: the link ${url} leaves the docs folder`);
      if (!existsSync(file_) && !existsSync(path.join(root, withoutLocale(relative, locales)))) {
        throw new Error(`${from}: the link ${url} names a page that does not exist`);
      }

      const slug = relative.replace(/\.mdx?$/, '').replace(/(^|\/)index$/, '');
      node.url = `${prefix}/${slug ? `${slug}/` : ''}${hash}`;
    });
  };
}

function splitHash(url) {
  const at = url.indexOf('#');
  return at < 0 ? [url, ''] : [url.slice(0, at), url.slice(at)];
}

// `ru/models.md` names the English `models.md` when the Russian page is not written yet.
function withoutLocale(relative, locales) {
  const [first, ...rest] = relative.split('/');
  return locales.includes(first) ? rest.join('/') : relative;
}
