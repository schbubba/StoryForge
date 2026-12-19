import { describe, expect, it } from 'vitest';
import {
  canUseSelfService,
  credentialAllowsScope,
  hasPermission,
} from './permissions';

describe('hasPermission', () => {
  it('requires the permission and the matching credential scope', () => {
    expect(
      hasPermission(
        ['project.archive'],
        ['read', 'run', 'admin'],
        'project.archive',
        'admin',
      ),
    ).toBe(true);
    expect(
      hasPermission(['project.archive'], ['read'], 'project.archive', 'admin'),
    ).toBe(false);
    expect(
      hasPermission([], ['read', 'run', 'admin'], 'project.archive', 'admin'),
    ).toBe(false);
  });

  it('falls back to the legacy scope when permissions are absent', () => {
    expect(hasPermission(undefined, ['run'], 'project.update', 'run')).toBe(true);
    expect(hasPermission(undefined, ['read'], 'project.update', 'run')).toBe(false);
  });

  it('keeps audit scopes separate from the admin scope', () => {
    expect(credentialAllowsScope(['admin'], 'read')).toBe(true);
    expect(credentialAllowsScope(['admin'], 'audit-read')).toBe(false);
    expect(credentialAllowsScope(['audit-admin'], 'audit-export')).toBe(true);
    expect(credentialAllowsScope(['audit-export'], 'audit-read')).toBe(true);
    expect(credentialAllowsScope(['audit-export'], 'audit-admin')).toBe(false);
  });

  it('does not fail open for unknown permissions', () => {
    expect(
      hasPermission(['unknown.permission'], ['admin'], 'unknown.permission'),
    ).toBe(false);
  });

  it('limits self-service to human principals with the admin scope', () => {
    expect(canUseSelfService('human', ['admin'])).toBe(true);
    expect(canUseSelfService(undefined, ['admin'])).toBe(true);
    expect(canUseSelfService('human', ['read', 'run'])).toBe(false);
    expect(canUseSelfService('service', ['admin'])).toBe(false);
  });
});
