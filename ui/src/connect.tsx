import React from 'react';
import ReactDOM from 'react-dom/client';
import { Capacitor } from '@capacitor/core';
import { ConnectPage } from './pages/ConnectPage';
import { hostKey, savedHost } from './lib/host';
import { connectFailureMessage, getJson, isHostInfo } from './lib/connect';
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
  if (!Capacitor.isNativePlatform()) {
    window.location.replace(host);
    return;
  }

  let reason = 'The saved host did not answer.';
  try {
    const reply = await getJson(`${host}/api/info`);
    if (reply.status >= 200 && reply.status < 300 && isHostInfo(reply.body)) {
      window.location.replace(host);
      return;
    }
    reason =
      reply.status >= 200 && reply.status < 300
        ? 'The saved host is not a StoryForge host.'
        : `The saved host answered with status ${reply.status}.`;
  } catch (cause) {
    reason = connectFailureMessage(cause);
  }

  window.localStorage.removeItem(hostKey);
  showConnect(host, `${reason} Check that it is running, then connect again.`);
}

const host = savedHost();
if (host) {
  void loadSavedHost(host);
} else {
  showConnect();
}
