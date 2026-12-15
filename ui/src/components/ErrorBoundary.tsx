import { Component, type ErrorInfo, type ReactNode } from 'react';

interface ErrorBoundaryProps {
  children: ReactNode;
}

interface ErrorBoundaryState {
  failed: boolean;
}

export class ErrorBoundary extends Component<ErrorBoundaryProps, ErrorBoundaryState> {
  state: ErrorBoundaryState = { failed: false };

  static getDerivedStateFromError(): ErrorBoundaryState {
    return { failed: true };
  }

  componentDidCatch(error: Error, info: ErrorInfo) {
    console.error('The StoryForge UI hit an unexpected error.', error, info);
  }

  render() {
    if (this.state.failed) {
      return (
        <main className="connect error-shell" role="alert">
          <h1>Something went wrong</h1>
          <p className="muted">
            The page could not be displayed. Reload to try again.
          </p>
          <div className="actions">
            <button
              type="button"
              className="primary"
              onClick={() => window.location.reload()}
            >
              Reload page
            </button>
            <a href="/">Go to workflows</a>
          </div>
        </main>
      );
    }

    return this.props.children;
  }
}
