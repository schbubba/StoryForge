import type { Diagnostic } from '../api/client';

interface PackageDiagnosticsProps {
  diagnostics: Diagnostic[];
}

export function PackageDiagnostics({ diagnostics }: PackageDiagnosticsProps) {
  if (diagnostics.length === 0) {
    return null;
  }

  return (
    <section className="card">
      <h3>Package diagnostics</h3>
      <ul className="diagnostics">
        {diagnostics.map((diagnostic, index) => (
          <li key={`${diagnostic.code}-${index}`}>
            <code>{diagnostic.code}</code> {diagnostic.message}
            {diagnostic.file && (
              <span className="muted"> ({diagnostic.file})</span>
            )}
          </li>
        ))}
      </ul>
    </section>
  );
}
