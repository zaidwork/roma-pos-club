import React from 'react';
import ReactDOM from 'react-dom/client';
import App from './App.jsx';
import './index.css';

if ('serviceWorker' in navigator) {
  const hadController = Boolean(navigator.serviceWorker.controller);
  const RELOAD_KEY = 'roma_reloaded_sw';
  const RELOAD_AT_KEY = 'roma_reloaded_sw_at';
  const RELOAD_COOLDOWN_MS = 15000;
  let lastUpdateCheck = 0;

  const reloadOnceForUpdate = (marker = 'sw-update') => {
    if (!hadController) return;
    try {
      const now = Date.now();
      const prevAt = Number(sessionStorage.getItem(RELOAD_AT_KEY) || 0);
      const prevMarker = sessionStorage.getItem(RELOAD_KEY);
      if (prevAt && now - prevAt < RELOAD_COOLDOWN_MS) return;
      if (prevMarker === marker && prevAt && now - prevAt < 60000) return;
      sessionStorage.setItem(RELOAD_KEY, marker);
      sessionStorage.setItem(RELOAD_AT_KEY, String(now));
    } catch {
      // sessionStorage may be blocked in strict privacy contexts; still reload safely
    }
    window.location.reload();
  };

  navigator.serviceWorker.addEventListener('controllerchange', () => {
    reloadOnceForUpdate('controllerchange');
  });

  navigator.serviceWorker.addEventListener('message', (event) => {
    if (event.data?.type === 'ROMA_SW_UPDATED') {
      reloadOnceForUpdate(String(event.data.version || 'ROMA_SW_UPDATED'));
    }
  });

  window.addEventListener('load', () => {
    navigator.serviceWorker
      .register('/sw.js', { updateViaCache: 'none' })
      .then((reg) => {
        const triggerUpdate = () => {
          const now = Date.now();
          if (now - lastUpdateCheck < 60000) return;
          lastUpdateCheck = now;
          reg.update().catch(() => {});
        };

        lastUpdateCheck = Date.now();
        reg.update().catch(() => {});

        document.addEventListener('visibilitychange', () => {
          if (document.visibilityState === 'visible') {
            triggerUpdate();
          }
        });
      })
      .catch(() => {});
  });
}

ReactDOM.createRoot(document.getElementById('root')).render(
  <React.StrictMode>
    <App />
  </React.StrictMode>
);
