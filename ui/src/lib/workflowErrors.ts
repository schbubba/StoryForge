import { ApiError } from '../api/client';
import { errorState, type ErrorState } from '../components/Feedback';

export function workflowErrorState(
  cause: unknown,
  retry?: () => void,
  resource: 'package' | 'draft' = 'package',
): ErrorState {
  if (cause instanceof ApiError && cause.status === 404) {
    return {
      message:
        resource === 'draft'
          ? 'This workflow draft was not found in the active organization.'
          : 'This workflow package was not found in the active organization.',
      requestId: cause.requestId,
      retry,
    };
  }
  return errorState(cause, retry);
}
