import { useState } from 'react';
import { Capacitor, CapacitorHttp } from '@capacitor/core';
import { BusyButton, ErrorNotice } from '../components/Feedback';
import { hostKey } from '../lib/host';

interface ConnectPageProps {
  onConnect: (host: string) => void;
}

async function probe(origin: string): Promise<number> {
  // The probe runs before a host is chosen, so it cannot use the same-origin
  // typed API client yet.
  const url = `${origin}/api/workflows`;
  if (Capacitor.isNativePlatform()) {
    const response = await CapacitorHttp.request({ url, method: 'GET' });
    return response.status;
  }

  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), 5000);
  try {
    const response = await fetch(url, { signal: controller.signal });
    return response.status;
  } finally {
    clearTimeout(timer);
  }
}

export function ConnectPage({ onConnect }: ConnectPageProps) {
  const [value, setValue] = useState('http://127.0.0.1:5180');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const connect = async () => {
    let url: URL;
    try {
      url = new URL(value.trim());
    } catch {
      setError('Enter a full host URL, for example http://127.0.0.1:5180.');
      return;
    }

    if (url.protocol !== 'http:' && url.protocol !== 'https:') {
      setError('The host URL must start with http:// or https://.');
      return;
    }

    setBusy(true);
    setError(null);
    try {
      // Probe the host before saving, so a wrong URL fails here with a message
      // instead of a blank WebView. The native shell uses CapacitorHttp: a
      // plain fetch would be blocked by the host origin, which sends no CORS
      // headers by design.
      const status = await probe(url.origin);
      if (status < 200 || status >= 300) {
        setError(`The host answered with status ${status}.`);
        return;
      }

      window.localStorage.setItem(hostKey, url.origin);
      onConnect(url.origin);
    } catch {
      setError('Cannot reach the host. Check the URL and that the host is running.');
    } finally {
      setBusy(false);
    }
  };

  return (
    <main className="connect auth-shell">
      <h1>StoryForge</h1>
      <p className="muted">
        Connect to the StoryForge host on your computer. The shell loads the
        host UI after it connects.
      </p>
      <form
        aria-busy={busy}
        onSubmit={(event) => {
          event.preventDefault();
          void connect();
        }}
      >
        <label className="field">
          <span>Host URL</span>
          <input
            type="url"
            inputMode="url"
            value={value}
            onChange={(event) => setValue(event.target.value)}
          />
        </label>
        {error && <ErrorNotice message={error} />}
        <BusyButton type="submit" className="primary" busy={busy} busyLabel="Connecting…">
          Connect
        </BusyButton>
      </form>
    </main>
  );
}
