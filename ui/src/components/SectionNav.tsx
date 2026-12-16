import type { MouseEvent } from 'react';
import { useLocation, useNavigate } from 'react-router-dom';
import { focusDetailElement } from '../lib/detailFocus';

export interface SectionNavItem {
  id: string;
  label: string;
}

interface SectionNavProps {
  label: string;
  items: SectionNavItem[];
}

export function SectionNav({ label, items }: SectionNavProps) {
  const location = useLocation();
  const navigate = useNavigate();
  if (items.length === 0) {
    return null;
  }

  const followSection = (event: MouseEvent<HTMLAnchorElement>, id: string) => {
    if (
      event.defaultPrevented ||
      event.button !== 0 ||
      event.metaKey ||
      event.ctrlKey ||
      event.shiftKey ||
      event.altKey
    ) {
      return;
    }
    const target = document.getElementById(id);
    if (!target) {
      return;
    }
    event.preventDefault();
    if (location.hash !== `#${id}`) {
      navigate(
        {
          pathname: location.pathname,
          search: location.search,
          hash: `#${id}`,
        },
        { preventScrollReset: true },
      );
    }
    focusDetailElement(target, false);
  };

  return (
    <nav className="section-nav" aria-label={label}>
      <ul className="section-nav-list">
        {items.map((item) => (
          <li key={item.id}>
            <a
              href={`#${item.id}`}
              onClick={(event) => followSection(event, item.id)}
            >
              {item.label}
            </a>
          </li>
        ))}
      </ul>
    </nav>
  );
}
