// The design system's page (design-system/index.html): built by `npm run ds:build`.
import '@fontsource/lato/400.css';
import '@fontsource/lato/700.css';
import '../src/styles/tokens.css';
import '../src/styles/base.css';

import i18next from 'i18next';
import ICU from 'i18next-icu';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { initReactI18next } from 'react-i18next';
import { DesignSystemPage } from '../src/designSystem/DesignSystemPage';
import { english } from '../src/i18n/generated/english';
import { SHARED_OPTIONS } from '../src/i18n/startI18n';

// The page has no box to load catalogs from: the core's English, bundled, as the app draws it first.
void i18next
  .use(ICU)
  .use(initReactI18next)
  .init({
    ...SHARED_OPTIONS,
    lng: 'en',
    resources: { en: english },
    initAsync: false,
    react: { useSuspense: false },
  });

const root = document.getElementById('root');
if (root)
  createRoot(root).render(
    <StrictMode>
      <DesignSystemPage />
    </StrictMode>,
  );
