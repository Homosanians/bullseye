import { createApiClient } from './client';

/*
 * A client over a fetch that answers from a table, for tests of the client. Not part of the app.
 */

export interface SentRequest {
  method: string;
  /** The address as the client built it, query included. */
  url: string;
}

/**
 * A client whose requests are answered from `answers`, keyed by route (`'GET search/events'`,
 * `'GET devices/{id}/footage/days'`); the body is sent as JSON with status 200. A request no key
 * matches is a 404. `requests` lists what was sent, in order.
 */
export function clientWithAnswers(answers: Record<string, unknown>) {
  const requests: SentRequest[] = [];
  const patterns = Object.entries(answers).map(([route, body]) => {
    const [method = '', template = ''] = route.split(' ');
    return {
      method,
      body,
      pattern: new RegExp(`^/api/v1/${template.replace(/\{\w+\}/g, '[^/]+')}$`),
    };
  });
  const api = createApiClient({
    baseUrl: '/api/v1',
    fetch: (input, init) => {
      const method = init?.method ?? 'GET';
      requests.push({ method, url: input });
      const path = new URL(input, 'https://box.example').pathname;
      const found = patterns.find((entry) => entry.method === method && entry.pattern.test(path));
      return Promise.resolve(
        found === undefined
          ? Response.json({ title: 'Not found', status: 404 }, { status: 404 })
          : Response.json(found.body),
      );
    },
  });
  return { api, requests };
}
