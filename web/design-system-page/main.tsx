// The design system's page (design-system/index.html): built by `npm run ds:build`.
import '@fontsource/lato/400.css';
import '@fontsource/lato/700.css';
import '../src/styles/tokens.css';
import '../src/styles/base.css';

import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { DesignSystemPage } from '../src/designSystem/DesignSystemPage';

const root = document.getElementById('root');
if (root)
  createRoot(root).render(
    <StrictMode>
      <DesignSystemPage />
    </StrictMode>,
  );
