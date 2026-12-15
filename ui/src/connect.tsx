import React from 'react';
import ReactDOM from 'react-dom/client';
import { ConnectPage } from './pages/ConnectPage';
import { savedHost } from './lib/host';
import { resumeSavedHost } from './lib/savedHost';
import { nativePlatform } from './lib/native';
import './styles.css';

const root = document.getElementById('root')!;

function showConnect(initialHost?: string, initialError?: string) {
  ReactDOM.createRoot(root).render(
    <React.StrictMode>
      <ConnectPage
        initialHost={initialHost}
        initialError={initialError}
        onConnect={(value) => window.location.assign(value)}
      />
    </React.StrictMode>,
  );
}

async function loadSavedHost(host: string) {
  if (!nativePlatform()) {
    window.location.replace(host);
    return;
  }

  const result = await resumeSavedHost(host);
  if (result.ok) {
    window.location.replace(host);
    return;
  }
  showConnect(host, result.reason);
}

const host = savedHost();
if (host) {
  void loadSavedHost(host);
} else {
  showConnect();
}
