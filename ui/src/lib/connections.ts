import { errorState } from '../components/Feedback';

export const connectionOperations = (serviceKind: string) => {
  if (serviceKind.startsWith('inference:')) {
    return ['chat', 'list_models', 'health'];
  }
  if (serviceKind.startsWith('media:')) {
    return ['generate'];
  }
  return [];
};

export const connectionStatusLabel = (status: string) =>
  status === 'active' ? 'Active' : 'Disabled';

export const toggleOperation = (
  operations: string[],
  operation: string,
  checked: boolean,
) =>
  checked
    ? Array.from(new Set([...operations, operation]))
    : operations.filter((item) => item !== operation);

export const redactSecrets = (message: string, secrets: string[]) =>
  secrets
    .filter((secret) => secret.length > 0)
    .sort((left, right) => right.length - left.length)
    .reduce((text, secret) => text.split(secret).join('[redacted]'), message);

export function credentialError(cause: unknown, secrets: string[]) {
  const state = errorState(cause);
  return { ...state, message: redactSecrets(state.message, secrets) };
}
