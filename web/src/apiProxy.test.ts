import { expect, test } from 'vitest';
import { apiProxy } from '../apiProxy';

test('the dev server proxies /api only when an address is given', () => {
  expect(apiProxy(undefined)).toBeUndefined();
  expect(apiProxy('')).toBeUndefined();
  expect(apiProxy('http://127.0.0.1:8080')).toEqual({
    '/api': { target: 'http://127.0.0.1:8080', changeOrigin: false, ws: true },
  });
});

test('only a local address is accepted as the target', () => {
  expect(() => apiProxy('https://example.com')).toThrow(/local/);
  expect(() => apiProxy('not a url')).toThrow(/BULLSEYE_API_PROXY/);
  expect(apiProxy('http://localhost:5000')).toBeDefined();
});
