// @ts-check
import { defineConfig } from 'astro/config';
import starlight from '@astrojs/starlight';
import starlightLinksValidator from 'starlight-links-validator';
import remarkMdLinks from './src/plugins/remark-md-links.mjs';

// GitHub Pages under the repository, until the project has a domain of its own.
const site = 'https://homosanians.github.io';
const base = '/bullseye';

// English is the root locale: its pages live at the top of src/content/docs and have no prefix in the
// address. Every other language is a folder of the same name. A page not translated yet shows the English
// text with a notice.
const locales = {
  root: { label: 'English', lang: 'en' },
  ru: { label: 'Русский', lang: 'ru' },
};

// The documentation site. Nothing is loaded from another origin: no analytics, no external fonts or
// scripts, no hosted search (Pagefind builds the search index into the site).
export default defineConfig({
  site,
  base,
  // GitHub Pages serves page/index.html at page/ and redirects page to it; links end with the slash.
  trailingSlash: 'always',
  markdown: {
    remarkPlugins: [[remarkMdLinks, { base, contentDir: './src/content/docs', locales: Object.keys(locales) }]],
  },
  integrations: [
    starlight({
      title: 'Bullseye',
      description: 'A self-hosted network video recorder',
      defaultLocale: 'root',
      locales,
      customCss: ['./src/styles/theme.css'],
      // A broken link or anchor between pages fails the build. A translated page may link to a page not
      // translated yet: that address is the English text with a notice, and its anchors are the English ones.
      plugins: [starlightLinksValidator({ errorOnFallbackPages: false })],
      sidebar: [
        {
          label: 'Bullseye',
          items: ['index', 'hardware', 'installation', 'install-methods', 'proxmox', 'updating'],
        },
        {
          label: 'Using Bullseye',
          items: [
            'users',
            'preferences',
            'sound',
            'notifications',
            'modes',
            'api',
            'health',
            'cases',
            'network',
            'logs',
            'camera-time',
            'camera-events',
            'detection',
            'zones',
            'ptz',
            'autotrack',
            'modules',
            'background-analysis',
            'models',
            'plates',
            'faces',
            'face-coverage',
            'body-matching',
            'smart-search',
          ],
        },
        {
          label: 'Configuration',
          items: ['configuration', 'configuration/planned-settings'],
        },
        {
          label: 'Cameras',
          items: ['cameras', 'cameras/discovery', 'cameras/camera-notes'],
        },
        {
          label: 'Recording and storage',
          items: ['recording', 'recording/gapcheck'],
        },
        {
          label: 'Troubleshooting',
          items: ['troubleshooting/logging', 'troubleshooting/common-problems', 'troubleshooting/analysis-replay'],
        },
        {
          label: 'Development',
          items: [
            'development',
            'development/camera-simulator',
            'development/web-app',
            'development/measuring-faces',
          ],
        },
        {
          label: 'Roadmap',
          items: ['roadmap'],
        },
        {
          label: 'Credits',
          items: ['credits'],
        },
      ],
    }),
  ],
});
