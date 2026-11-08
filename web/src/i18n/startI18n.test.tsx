import { render, screen } from '@testing-library/react';
import { I18nextProvider } from 'react-i18next';
import { describe, expect, test, vi } from 'vitest';
import { mockCatalogResponse } from '../api/mockI18n';
import { ApiContext } from '../api/context';
import type { ApiClient, Fetch } from '../api/client';
import { SignIn } from '../screens/SignIn';
import { catalogUrl } from './backend';
import { chooseLocale, PSEUDO_LOCALE } from './locale';
import { startI18n } from './startI18n';

/** The mock box's catalog route, and the URLs asked of it. */
function catalogFetch() {
  const asked: string[] = [];
  const fetch: Fetch = (input) => {
    asked.push(input);
    const answer = mockCatalogResponse(input.replace(/^api\/v1\//, ''));
    return Promise.resolve(answer ?? new Response(null, { status: 404 }));
  };
  return { fetch, asked };
}

describe('chooseLocale', () => {
  test('takes the browser’s first well-formed language, else English', () => {
    expect(chooseLocale({ search: '', languages: ['de-DE', 'en'], allowQuery: false })).toBe(
      'de-DE',
    );
    expect(chooseLocale({ search: '', languages: [], allowQuery: false })).toBe('en');
    expect(chooseLocale({ search: '', languages: ['../x'], allowQuery: false })).toBe('en');
  });

  test('takes ?lang= only in a development or mock build, the pseudo-locale included', () => {
    const search = `?lang=${PSEUDO_LOCALE}`;
    expect(chooseLocale({ search, languages: ['fr'], allowQuery: true })).toBe(PSEUDO_LOCALE);
    expect(chooseLocale({ search, languages: ['fr'], allowQuery: false })).toBe('fr');
    expect(chooseLocale({ search: '?lang=../../etc', languages: ['fr'], allowQuery: true })).toBe(
      'fr',
    );
  });
});

describe('startI18n', () => {
  test('loads core over the API in the language and in English before it resolves', async () => {
    const { fetch, asked } = catalogFetch();
    const i18n = await startI18n({ fetch, locale: 'de' });
    expect(asked.sort()).toEqual([catalogUrl('de', 'core'), catalogUrl('en', 'core')].sort());
    expect(i18n.t('signIn.tooManyAttemptsSeconds', { seconds: 1 })).toBe(
      'Too many attempts. Try again in about 1 second.',
    );
    expect(i18n.t('signIn.tooManyAttemptsSeconds', { seconds: 30 })).toBe(
      'Too many attempts. Try again in about 30 seconds.',
    );
    // The box has no German and answered in English: the page says so, for a screen reader's voice.
    expect(document.documentElement.lang).toBe('en');
  });

  test('the page takes the language the server answered in', async () => {
    const fetch: Fetch = (input) =>
      Promise.resolve(
        new Response(JSON.stringify({ signIn: { title: 'Entrar' } }), {
          headers: { 'Content-Language': input.includes('/pt-BR/') ? 'pt' : 'en' },
        }),
      );
    const i18n = await startI18n({ fetch, locale: 'pt-BR' });
    expect(i18n.t('signIn.title')).toBe('Entrar');
    expect(document.documentElement.lang).toBe('pt');
  });

  test('the pseudo-locale is made from English, and the sign-in screen draws in it', async () => {
    const { fetch, asked } = catalogFetch();
    const i18n = await startI18n({ fetch, locale: PSEUDO_LOCALE });
    expect(asked).toContain(catalogUrl('en', 'core'));
    expect(asked).not.toContain(catalogUrl(PSEUDO_LOCALE, 'core'));
    render(
      <I18nextProvider i18n={i18n}>
        <ApiContext value={{} as ApiClient}>
          <SignIn firstRun={false} notice={null} onSignedIn={vi.fn()} onSetupDone={vi.fn()} />
        </ApiContext>
      </I18nextProvider>,
    );
    expect(screen.getByRole('heading', { name: '[Šîîĝñ îîñ]' })).toBeInTheDocument();
    expect(screen.getByLabelText('[ÛÛšééŕñååɱéé]')).toBeInTheDocument();
    expect(i18n.t('signIn.tooManyAttemptsMinutes', { minutes: 3 })).toMatch(/^\[.*3 .*\]$/);
    expect(document.documentElement.lang).toBe(PSEUDO_LOCALE);
  });

  test('a catalog the server cannot give leaves English, never the keys', async () => {
    const fetch: Fetch = (input) =>
      Promise.resolve(
        input.includes('/en/')
          ? (mockCatalogResponse(input.replace(/^api\/v1\//, '')) ?? new Response(null))
          : new Response(null, { status: 500 }),
      );
    const i18n = await startI18n({ fetch, locale: 'fr' });
    expect(i18n.t('signIn.title')).toBe('Sign in');
  });
});
