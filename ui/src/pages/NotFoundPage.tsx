import { Link } from 'react-router-dom';
import { PageHeader } from '../components/PageHeader';

export function NotFoundPage() {
  return (
    <section className="page">
      <PageHeader
        title="Page not found"
        description="This page does not exist, or the link is out of date."
      />
      <p>
        <Link to="/">Go to workflows</Link>
      </p>
    </section>
  );
}
