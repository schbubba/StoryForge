import { Link, NavLink, Outlet } from 'react-router-dom';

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
  return (
    <div className="app">
      <a className="skip-link" href="#main-content">
        Skip to main content
      </a>
      <header className="topbar">
        <Link to="/" className="brand">
          StoryForge
        </Link>
        <nav aria-label="Primary navigation">
          {links.map((link) => (
            <NavLink
              key={link.to}
              to={link.to}
              end={link.end}
              className={({ isActive }) => (isActive ? 'nav-link active' : 'nav-link')}
            >
              {link.label}
            </NavLink>
          ))}
        </nav>
      </header>
      <main className="content" id="main-content" tabIndex={-1}>
        <Outlet />
      </main>
    </div>
  );
}
