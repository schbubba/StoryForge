import { useRef, useState } from 'react';
import { api } from '../api/client';
import { saveTextFile } from '../lib/download';
import { when } from '../lib/format';
import {
  adminPermissionText,
  hostSecurityModeLabel,
} from '../lib/hostOperations';
import { useSessionPermissions } from '../lib/sessionPermissions';
import { useAlive, useAsyncLoad } from '../lib/useAsyncLoad';
import {
  BusyButton,
  ErrorNotice,
  LoadingState,
  errorState,
  messageError,
  type ErrorState,
} from './Feedback';

export function HostTlsPanel() {
  const { scopes, permissions, can } = useSessionPermissions();
  const canRead = can('installation.read', 'read');
  const admin = can('installation.manage', 'admin');
  const { data, setData, error, busy } = useAsyncLoad(api.tlsStatus, canRead);
  const alive = useAlive();
  const busyRef = useRef(false);
  const submitting = useRef(false);
  const [busyKey, setBusyKey] = useState<string | null>(null);
  const [actionError, setActionError] = useState<ErrorState | null>(null);
  const [actionSuccess, setActionSuccess] = useState<string | null>(null);
  const [certificatePem, setCertificatePem] = useState('');
  const [privateKeyPem, setPrivateKeyPem] = useState('');

  const generate = async () => {
    if (busyRef.current || !alive.current) {
      return;
    }
    busyRef.current = true;
    setBusyKey('generate');
    setActionError(null);
    setActionSuccess(null);
    try {
      const updated = await api.generateHostCertificate();
      if (!alive.current) {
        return;
      }
      setData(updated);
      setActionSuccess(
        updated.restartRequired
          ? 'Certificate generated. Restart the host to use the new certificate.'
          : 'Certificate generated.',
      );
    } catch (cause) {
      if (alive.current) {
        setActionError(errorState(cause));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setBusyKey(null);
      }
    }
  };

  const downloadCa = async () => {
    if (busyRef.current || !alive.current) {
      return;
    }
    busyRef.current = true;
    setBusyKey('ca');
    setActionError(null);
    setActionSuccess(null);
    try {
      const pem = await api.downloadLocalCa();
      if (!alive.current) {
        return;
      }
      saveTextFile('storyforge-ca.crt', pem, 'application/x-pem-file');
      setActionSuccess('CA certificate downloaded.');
    } catch (cause) {
      if (alive.current) {
        setActionError(errorState(cause));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setBusyKey(null);
      }
    }
  };

  const importCertificate = async (event: React.FormEvent) => {
    event.preventDefault();
    if (submitting.current || busyRef.current) {
      return;
    }
    if (!certificatePem.trim() || !privateKeyPem.trim()) {
      setActionError(
        messageError('Enter the certificate PEM and private key PEM.'),
      );
      setActionSuccess(null);
      setPrivateKeyPem('');
      return;
    }
    submitting.current = true;
    busyRef.current = true;
    setBusyKey('import');
    setActionError(null);
    setActionSuccess(null);
    try {
      const updated = await api.importHostCertificate({
        certificatePem: certificatePem.trim(),
        privateKeyPem: privateKeyPem.trim(),
      });
      if (!alive.current) {
        return;
      }
      setCertificatePem('');
      setPrivateKeyPem('');
      setData(updated);
      setActionSuccess(
        updated.restartRequired
          ? 'Certificate imported. Restart the host to use the new certificate.'
          : 'Certificate imported.',
      );
    } catch (cause) {
      if (alive.current) {
        setActionError(errorState(cause));
      }
    } finally {
      submitting.current = false;
      busyRef.current = false;
      if (alive.current) {
        setPrivateKeyPem('');
        setBusyKey(null);
      }
    }
  };

  return (
    <section className="card" aria-labelledby="host-tls-heading">
      <h2 id="host-tls-heading" tabIndex={-1}>
        TLS and certificates
      </h2>
      {!canRead && (
        <p className="muted small">
          {adminPermissionText(
            'Certificate management',
            scopes,
            'installation.manage',
            permissions,
          )}
        </p>
      )}
      {canRead && busy && data === null && (
        <LoadingState label="Loading TLS status…" />
      )}
      {canRead && error !== null && <ErrorNotice error={error} />}
      {canRead && data !== null && (
        <>
          <dl className="facts">
            <dt>Mode</dt>
            <dd>{hostSecurityModeLabel(data.mode)}</dd>
            <dt>Certificate</dt>
            <dd>{data.hasCertificate ? 'Present' : 'None'}</dd>
            {data.hasCertificate && (
              <>
                {data.subject && (
                  <>
                    <dt>Subject</dt>
                    <dd>{data.subject}</dd>
                  </>
                )}
                {data.issuer && (
                  <>
                    <dt>Issuer</dt>
                    <dd>{data.issuer}</dd>
                  </>
                )}
                {data.notBefore && (
                  <>
                    <dt>Valid from</dt>
                    <dd>{when(data.notBefore)}</dd>
                  </>
                )}
                {data.notAfter && (
                  <>
                    <dt>Valid until</dt>
                    <dd>{when(data.notAfter)}</dd>
                  </>
                )}
                {data.fingerprint && (
                  <>
                    <dt>Fingerprint</dt>
                    <dd className="mono small">{data.fingerprint}</dd>
                  </>
                )}
                <dt>Days remaining</dt>
                <dd>{data.daysRemaining}</dd>
              </>
            )}
          </dl>
          {data.restartRequired && (
            <p className="notice notice-warning" role="status">
              Restart required to use the stored certificate.
            </p>
          )}
          <p className="muted small">
            Certificate changes need a host restart to take effect. No key
            material is shown here.
          </p>
          {!admin && (
            <p className="muted small">
              {adminPermissionText(
                'Certificate management',
                scopes,
                'installation.manage',
                permissions,
              )}
            </p>
          )}
          {admin && (
            <>
              <div className="actions">
                <BusyButton
                  className="primary"
                  busy={busyKey === 'generate'}
                  busyLabel="Generating…"
                  disabled={busyKey !== null}
                  onClick={() => void generate()}
                >
                  Generate certificate
                </BusyButton>
                <BusyButton
                  busy={busyKey === 'ca'}
                  busyLabel="Downloading…"
                  disabled={busyKey !== null}
                  onClick={() => void downloadCa()}
                >
                  Download CA certificate
                </BusyButton>
              </div>
              <form noValidate onSubmit={(event) => void importCertificate(event)}>
                <label className="field">
                  <span>Certificate PEM</span>
                  <textarea
                    rows={4}
                    autoComplete="off"
                    spellCheck={false}
                    value={certificatePem}
                    onChange={(event) => setCertificatePem(event.target.value)}
                  />
                </label>
                <label className="field">
                  <span>Private key PEM</span>
                  <textarea
                    rows={4}
                    autoComplete="off"
                    spellCheck={false}
                    value={privateKeyPem}
                    onChange={(event) => setPrivateKeyPem(event.target.value)}
                  />
                </label>
                <p className="muted small">
                  Import a matching certificate and private key in PEM form. The
                  private key is cleared after each attempt.
                </p>
                <BusyButton
                  type="submit"
                  busy={busyKey === 'import'}
                  busyLabel="Importing…"
                  disabled={busyKey !== null}
                >
                  Import certificate
                </BusyButton>
              </form>
            </>
          )}
          {actionError !== null && (
            <ErrorNotice title="Certificate action failed" error={actionError} />
          )}
          {actionSuccess !== null && (
            <p className="notice notice-success" role="status">
              {actionSuccess}
            </p>
          )}
        </>
      )}
    </section>
  );
}
