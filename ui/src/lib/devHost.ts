export const DEFAULT_DEV_HOST = 'http://127.0.0.1:5180';

/** Resolve the Vite dev proxy target, including the legacy STORIVARA_HOST key. */
export function resolveDevHost(env: { STORIVARA_HOST?: string }): string {
  return env.STORIVARA_HOST ?? DEFAULT_DEV_HOST;
}
