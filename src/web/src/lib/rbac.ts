import type { Role } from '../api/types';

const ROLE_RANK: Record<Role, number> = {
  Viewer: 1,
  Editor: 2,
  Admin: 3,
};

export function hasRole(role: Role, minRole: Role): boolean {
  return ROLE_RANK[role] >= ROLE_RANK[minRole];
}

export function canCreateOrEditEntries(role: Role): boolean {
  return hasRole(role, 'Editor');
}

export function canEditEnvironment(role: Role, isProtected: boolean): boolean {
  if (isProtected) {
    return hasRole(role, 'Admin');
  }
  return hasRole(role, 'Editor');
}

export function canManageApiKeys(role: Role): boolean {
  return hasRole(role, 'Admin');
}
