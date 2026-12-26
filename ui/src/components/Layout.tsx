import { useEffect, useRef, useState } from 'react';
import { Link, Navigate, NavLink, Outlet, useLocation } from 'react-router-dom';
import { errorMessage } from '../lib/format';
import { useOrganization } from '../lib/organizationContext';
import { BrandMark } from './BrandMark';

const links = [
  { to: '/', label: 'Workflows', end: true },
  { to: '/projects', label: 'Projects' },
  { to: '/artifacts', label: 'Artifacts' },
  { to: '/runs', label: 'Runs' },
  { to: '/approvals', label: 'Approvals' },
  { to: '/operations', label: 'Operations' },
  { to: '/calendar', label: 'Calendar' },
  { to: '/reporting', label: 'Reports' },
  { to: '/batches', label: 'Batches' },
  { to: '/organizations', label: 'Organizations' },
  { to: '/settings', label: 'Settings' },
];

function organizationDetailBasePath(pathname: string): string | null {
  const workItem = /^\/operations\/work-items\/[^/]+/.exec(pathname);
  if (workItem) {
    return '/operations/work-items';
  }
  const queue = /^\/operations\/queues\/[^/]+/.exec(pathname);
  if (queue) {
    return '/operations/queues';
  }
  const operation = /^\/operations\/([^/]+)$/.exec(pathname);
  if (
    operation &&
    !['work-items', 'queues', 'decisions', 'definitions', 'calendars', 'resources', 'integrations'].includes(
      operation[1],
    )
  ) {
    return '/operations';
  }
  const match = /^\/(projects|runs|batches)\/[^/]+/.exec(pathname);
  return match ? `/${match[1]}` : null;
}

export function Layout() {
  const location = useLocation();
  const organization = useOrganization();
  const [organizationError, setOrganizationError] = useState<string | null>(
    null,
  );
  const mainRef = useRef<HTMLElement>(null);
  const previousPath = useRef(location.pathname);
  const activeOrganizationId = organization.activeOrganizationId ?? null;
  const renderedOrganizationId = useRef(activeOrganizationId);
  const detailBasePath = organizationDetailBasePath(location.pathname);
  // Pages keep their data in component state. Remount the outlet when the
  // active organization changes so catalog, draft and version views refetch
  // from an empty state instead of showing the previous organization's data.
  const outletKey =
    location.pathname.replace(/\/+$/, '') === '/organizations'
      ? 'organizations'
      : (activeOrganizationId ?? 'no-organization');
  const navMenuRef = useRef<HTMLDivElement>(null);
  const menuButtonRef = useRef<HTMLButtonElement>(null);
  const [menuOpen, setMenuOpen] = useState(false);
  const activeLabel =
    links.find((link) =>
      link.end
        ? location.pathname === link.to
        : location.pathname === link.to ||
          location.pathname.startsWith(`${link.to}/`),
    )?.label ?? null;
  const [online, setOnline] = useState(
    () => typeof navigator === 'undefined' || navigator.onLine !== false,
  );

  const closeMenu = (restoreFocus: boolean) => {
    setMenuOpen(false);
    if (restoreFocus) {
      menuButtonRef.current?.focus();
    }
  };

  useEffect(() => {
    const onOnline = () => setOnline(true);
    const onOffline = () => setOnline(false);
    window.addEventListener('online', onOnline);
    window.addEventListener('offline', onOffline);
    return () => {
      window.removeEventListener('online', onOnline);
      window.removeEventListener('offline', onOffline);
    };
  }, []);

  useEffect(() => {
    if (previousPath.current === location.pathname) {
      return;
    }
    previousPath.current = location.pathname;
    setMenuOpen(false);
    mainRef.current?.focus();
  }, [location.pathname]);

  useEffect(() => {
    renderedOrganizationId.current = activeOrganizationId;
  }, [activeOrganizationId]);

  useEffect(() => {
    if (typeof window.matchMedia !== 'function') {
      return;
    }
    const mediaQuery = window.matchMedia('(max-width: 800px)');
    if (typeof mediaQuery.addEventListener !== 'function') {
      return;
    }
    const onViewportChange = (event: MediaQueryListEvent) => {
      if (!event.matches) {
        setMenuOpen(false);
      }
    };
    mediaQuery.addEventListener('change', onViewportChange);
    return () => {
      mediaQuery.removeEventListener('change', onViewportChange);
    };
  }, []);

  useEffect(() => {
    if (!menuOpen) {
      return;
    }
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        event.preventDefault();
        closeMenu(true);
      }
    };
    const onClick = (event: MouseEvent) => {
      const target = event.target;
      if (target instanceof Node && navMenuRef.current?.contains(target)) {
        return;
      }
      closeMenu(true);
    };
    document.addEventListener('keydown', onKeyDown);
    document.addEventListener('click', onClick);
    return () => {
      document.removeEventListener('keydown', onKeyDown);
      document.removeEventListener('click', onClick);
    };
  }, [menuOpen]);

  return (
    <div className="app">
      <a
        className="skip-link"
        href="#main-content"
        onClick={(event) => {
          event.preventDefault();
          mainRef.current?.focus();
        }}
      >
        Skip to main content
      </a>
      <header className="topbar">
        <Link to="/" className="brand">
          <BrandMark framed="sm" />
          <span>StoryForge</span>
        </Link>
        {organization.organizations.length > 0 && (
          <div className="organization-switcher">
            <label htmlFor="active-organization">Organization</label>
            <select
              id="active-organization"
              aria-label="Active organization"
              value={organization.activeOrganizationId ?? ''}
              disabled={organization.switching !== null}
              onChange={(event) => {
                const next = event.target.value;
                if (!next || next === organization.activeOrganizationId) {
                  return;
                }
                setOrganizationError(null);
                void organization.switchOrganization(next).catch((cause) => {
                  setOrganizationError(errorMessage(cause));
                });
              }}
            >
              {!organization.activeOrganizationId && (
                <option value="" disabled>
                  No active organization
                </option>
              )}
              {organization.organizations.map((item) => (
                <option
                  key={item.organizationId}
                  value={item.organizationId}
                >
                  {item.name}
                  {item.status && item.status !== 'active'
                    ? ` (${item.status})`
                    : ''}
                </option>
              ))}
            </select>
            {organizationError && (
              <span className="field-error" role="alert">
                {organizationError}
              </span>
            )}
          </div>
        )}
        <div className="primary-nav" ref={navMenuRef}>
          <button
            ref={menuButtonRef}
            type="button"
            className="nav-menu-toggle"
            aria-expanded={menuOpen}
            aria-controls="primary-navigation"
            onClick={() => {
              if (menuOpen) {
                closeMenu(true);
              } else {
                setMenuOpen(true);
              }
            }}
          >
            <span>Menu</span>
            {activeLabel && (
              <span className="nav-menu-current" aria-hidden="true">
                {activeLabel}
              </span>
            )}
          </button>
          <nav
            id="primary-navigation"
            aria-label="Primary navigation"
            data-open={menuOpen ? 'true' : 'false'}
          >
            {links.map((link) => (
              <NavLink
                key={link.to}
                to={link.to}
                end={link.end}
                className={({ isActive }) =>
                  isActive ? 'nav-link active' : 'nav-link'
                }
                onClick={() => {
                  if (menuOpen && location.pathname === link.to) {
                    closeMenu(true);
                  } else {
                    setMenuOpen(false);
                  }
                }}
              >
                {link.label}
              </NavLink>
            ))}
          </nav>
        </div>
      </header>
      {!online && (
        <div className="notice notice-warning offline-notice" role="status">
          You are offline. Check your connection; actions will fail until it
          returns.
        </div>
      )}
      <main className="content" id="main-content" tabIndex={-1} ref={mainRef}>
        {renderedOrganizationId.current !== activeOrganizationId &&
        detailBasePath !== null ? (
          <Navigate to={detailBasePath} replace />
        ) : (
          <Outlet key={outletKey} />
        )}
      </main>
    </div>
  );
}
