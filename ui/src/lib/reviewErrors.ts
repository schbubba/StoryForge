import { ApiError } from '../api/client';
import { hasScope } from '../api/session';
import { hasPermission } from './permissions';
import type { ErrorState } from '../components/Feedback';
import { errorMessage } from './format';

export type ReviewFailure = {
  title: string;
  error: ErrorState;
};

export function reviewFailure(
  cause: unknown,
  titles: {
    fallback: string;
    conflict: string;
    missing: string;
    timeout?: string;
    gateway?: string;
  },
): ReviewFailure {
  const error: ErrorState = {
    message: errorMessage(cause),
    requestId: cause instanceof ApiError ? cause.requestId : null,
  };
  if (cause instanceof ApiError) {
    if (cause.status === 409) {
      return { title: titles.conflict, error };
    }
    if (cause.status === 404) {
      return { title: titles.missing, error };
    }
    if (cause.status === 504 && titles.timeout) {
      return { title: titles.timeout, error };
    }
    if (cause.status === 502 && titles.gateway) {
      return { title: titles.gateway, error };
    }
  }
  return { title: titles.fallback, error };
}

export function permissionMessage(
  action: string,
  scope: string,
  scopes: string[] | null,
  actor: string | null,
  permission?: string,
  permissions?: string[] | null,
) {
  if (
    permission &&
    Array.isArray(permissions) &&
    !permissions.includes(permission)
  ) {
    return `${action} needs the ${permission} permission.`;
  }
  if (scopes === null) {
    return `${action} needs a signed-in session with the ${scope} scope.`;
  }
  if (!hasScope(scopes, scope)) {
    return `${action} needs the ${scope} scope. This session has: ${
      scopes.join(', ') || 'none'
    }.`;
  }
  if (!actor?.trim()) {
    return `${action} needs a signed-in actor name.`;
  }
  return `${action} is not available for this session.`;
}

export function canUsePermission(
  permissions: string[] | null | undefined,
  scopes: string[] | null,
  actor: string | null,
  permission: string,
  fallbackScope: string,
) {
  return (
    Boolean(actor?.trim()) &&
    hasPermission(permissions, scopes, permission, fallbackScope)
  );
}

export function revisionStatusLabel(status: string) {
  if (status === 'requested') {
    return 'Pending';
  }
  if (status === 'accepted') {
    return 'Accepted';
  }
  if (status === 'rejected') {
    return 'Rejected';
  }
  if (status === 'rolled_back') {
    return 'Rolled back';
  }
  return status;
}
