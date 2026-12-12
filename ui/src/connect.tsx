import React from 'react';
import ReactDOM from 'react-dom/client';
import { Capacitor, CapacitorHttp } from '@capacitor/core';
import { ConnectPage } from './pages/ConnectPage';
import { hostKey, savedHost } from './lib/host';
import './styles.css';

const root = document.getElementById('root')!;

function showConnect() {
  ReactDOM.createRoot(root).render(
    <React.StrictMode>
      <ConnectPage onConnect={(value) => window.location.assign(value)} />
    </React.StrictMode>,
  );
}

async function loadSavedHost(host: string) {
  if (!Capacitor.isNativePlatform()) {
    window.location.replace(host);
    return;
  }

  try {
    const response = await CapacitorHttp.request({
      url: `${host}/api/workflows`,
      method: 'GET',
    });
    if (response.status >= 200 && response.status < 300) {
      window.location.replace(host);
      return;
    }
  } catch {
    // The saved host moved or is down; ask for it again.
  }

  window.localStorage.removeItem(hostKey);
  showConnect();
}

const host = savedHost();
if (host) {
  void loadSavedHost(host);
} else {
  showConnect();
}
