import { useEffect, useRef, useState } from 'react';
import { Link, NavLink, Outlet, useLocation } from 'react-router-dom';

const links = [
  { to: '/', label: 'Workflows', end: true },
  { to: '/projects', label: 'Projects' },
  { to: '/artifacts', label: 'Artifacts' },
  { to: '/runs', label: 'Runs' },
  { to: '/approvals', label: 'Approvals' },
  { to: '/batches', label: 'Batches' },
  { to: '/settings', label: 'Settings' },
];

export function Layout() {
  const location = useLocation();
  const mainRef = useRef<HTMLElement>(null);
  const previousPath = useRef(location.pathname);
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
          StoryForge
        </Link>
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
        <Outlet />
      </main>
    </div>
  );
}
