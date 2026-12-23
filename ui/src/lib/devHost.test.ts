import { afterEach, describe, expect, it, vi } from 'vitest';
import { DEFAULT_DEV_HOST, resolveDevHost } from './devHost';

type ViteConfigWithProxy = {
  server?: { proxy?: Record<string, string> };
};

describe('resolveDevHost', () => {
  afterEach(() => {
    vi.unstubAllEnvs();
    vi.resetModules();
  });

  it('uses the legacy STORIVARA_HOST environment variable for the dev proxy', () => {
    vi.stubEnv('STORIVARA_HOST', 'http://127.0.0.1:5999');

    expect(resolveDevHost(process.env)).toBe('http://127.0.0.1:5999');
  });

  it('keeps the default host when STORIVARA_HOST is unset', () => {
    vi.stubEnv('STORIVARA_HOST', undefined);

    expect(resolveDevHost(process.env)).toBe(DEFAULT_DEV_HOST);
    expect(resolveDevHost({})).toBe(DEFAULT_DEV_HOST);
  });

  it('wires STORIVARA_HOST into the Vite proxy config', async () => {
    vi.resetModules();
    vi.stubEnv('STORIVARA_HOST', 'http://127.0.0.1:5999');

    const config = (await import('../../vite.config')).default as ViteConfigWithProxy;

    expect(config.server?.proxy?.['/api']).toBe('http://127.0.0.1:5999');
    expect(config.server?.proxy?.['/openapi.app.json']).toBe('http://127.0.0.1:5999');
  });
});
