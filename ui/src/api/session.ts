type SessionExpiredListener = () => void;

let currentScopes: string[] | null = null;
const sessionExpiredListeners = new Set<SessionExpiredListener>();

/** The scopes of the current session, or null before sign-in or after expiry. */
export const currentSessionScopes = () => currentScopes;

export const setSessionScopes = (scopes: string[] | null) => {
  currentScopes = scopes;
};

export const onSessionExpired = (listener: SessionExpiredListener) => {
  sessionExpiredListeners.add(listener);
  return () => {
    sessionExpiredListeners.delete(listener);
  };
};

/** True when the session has the needed scope or admin. */
export const hasScope = (scopes: string[] | null, needed: string) =>
  scopes !== null && (scopes.includes('admin') || scopes.includes(needed));

export const notifySessionExpired = () => {
  currentScopes = null;
  for (const listener of [...sessionExpiredListeners]) {
    listener();
  }
};
