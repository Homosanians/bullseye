import type { Config } from '@docusaurus/types';
import type * as Preset from '@docusaurus/preset-classic';
import { themes as prismThemes } from 'prism-react-renderer';

// The documentation site. Docs-only mode: the docs are the site root and there is no blog.
// Nothing is loaded from another origin: no analytics, no external fonts or scripts, no hosted search.
const config: Config = {
  title: 'Bullseye',
  tagline: 'A self-hosted network video recorder',

  // The site is not deployed yet and has no address. This is a placeholder on a reserved
  // top-level domain; replace it when the site gets a home.
  url: 'https://bullseye.invalid',
  baseUrl: '/',
  // The banner is an inline script that warns about a wrong baseUrl; the site ships no inline diagnostics.
  baseUrlIssueBanner: false,

  onBrokenLinks: 'throw',
  onBrokenAnchors: 'throw',
  onDuplicateRoutes: 'throw',

  markdown: {
    // .md files are plain Markdown, so a brace or an angle bracket in prose is text; .mdx would be MDX.
    format: 'detect',
    hooks: {
      onBrokenMarkdownLinks: 'throw',
      onBrokenMarkdownImages: 'throw',
    },
  },

  i18n: {
    defaultLocale: 'en',
    locales: ['en'],
  },

  presets: [
    [
      'classic',
      {
        docs: {
          routeBasePath: '/',
          sidebarPath: './sidebars.ts',
        },
        blog: false,
      } satisfies Preset.Options,
    ],
  ],

  themeConfig: {
    // A text logo: the title, and no image.
    navbar: {
      title: 'Bullseye',
    },
    colorMode: {
      respectPrefersColorScheme: true,
    },
    prism: {
      theme: prismThemes.github,
      darkTheme: prismThemes.dracula,
      additionalLanguages: ['bash', 'json'],
    },
  } satisfies Preset.ThemeConfig,
};

export default config;
