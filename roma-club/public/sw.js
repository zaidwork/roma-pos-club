// ROMA Club Customer PWA Service Worker v4.10 (UTF-8 Fix + Badge Polish)
const CACHE_NAME = 'roma-club-v4.10';
const SHELL_ASSETS = ['/', '/index.html', '/manifest.json', '/icon.png', '/icon-192.png', '/logo.png', '/badge.png'];
const APP_URL = 'https://romaclub.netlify.app/';

self.addEventListener('install', (event) => {
  event.waitUntil(
    caches.open(CACHE_NAME)
      .then((cache) =>
        Promise.all(
          SHELL_ASSETS.map((assetUrl) =>
            fetch(assetUrl, { cache: 'reload' })
              .then((res) => (res && res.ok ? cache.put(assetUrl, res) : null))
              .catch(() => {})
          )
        )
      )
      .then(() => self.skipWaiting())
  );
});

self.addEventListener('activate', (event) => {
  event.waitUntil(
    caches.keys()
      .then((keys) => Promise.all(keys.filter((k) => k !== CACHE_NAME).map((k) => caches.delete(k))))
      .then(() => self.clients.claim())
      .then(() =>
        self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then((clients) => {
          for (const client of clients) {
            client.postMessage({ type: 'ROMA_SW_UPDATED', version: CACHE_NAME });
          }
        })
      )
  );
});

self.addEventListener('fetch', (event) => {
  if (event.request.method !== 'GET') return;
  const url = new URL(event.request.url);
  if (url.origin !== self.location.origin || url.pathname === '/sw.js') return;

  // Strict cache-first ONLY for immutable Vite content-hashed assets
  if (url.pathname.startsWith('/assets/')) {
    event.respondWith(
      caches.match(event.request).then((cached) => {
        if (cached) return cached;
        return fetch(event.request).then((res) => {
          if (res && res.status === 200 && res.type === 'basic') {
            const clone = res.clone();
            caches.open(CACHE_NAME).then((c) => c.put(event.request, clone).catch(() => {}));
          }
          return res;
        });
      })
    );
    return;
  }

  // Stale-while-revalidate for brand images, fonts, and manifest so updates roll out without clearing data
  const isRevalidatedAsset =
    url.pathname.endsWith('.png') ||
    url.pathname.endsWith('.svg') ||
    url.pathname.endsWith('.woff2') ||
    url.pathname === '/manifest.json';

  if (isRevalidatedAsset) {
    event.respondWith(
      caches.open(CACHE_NAME).then((cache) =>
        cache.match(event.request).then((cached) => {
          const networkRefresh = fetch(event.request, { cache: 'no-cache' })
            .then((res) => {
              if (res && res.status === 200 && res.type === 'basic') {
                cache.put(event.request, res.clone()).catch(() => {});
              }
              return res;
            })
            .catch(() => null);

          if (cached) {
            event.waitUntil(networkRefresh);
            return cached;
          }
          return networkRefresh.then((res) => res || Response.error());
        })
      )
    );
    return;
  }

  // Always bypass HTTP cache on navigations ('/' & '/index.html'), syncing both entries for offline cold-start
  const isNavigation =
    event.request.mode === 'navigate' ||
    url.pathname === '/' ||
    url.pathname === '/index.html' ||
    event.request.headers.get('accept')?.includes('text/html');

  event.respondWith(
    fetch(event.request, isNavigation ? { cache: 'no-store' } : undefined)
      .then((res) => {
        if (res && res.status === 200 && res.type === 'basic') {
          const cloneForReq = res.clone();
          const cloneForIndex = isNavigation ? res.clone() : null;
          const cloneForRoot = isNavigation ? res.clone() : null;
          const cloneForAssets = isNavigation ? res.clone() : null;

          caches.open(CACHE_NAME).then((c) => {
            if (!url.search) {
              c.put(event.request, cloneForReq).catch(() => {});
            }
            if (isNavigation) {
              if (cloneForIndex) c.put('/index.html', cloneForIndex).catch(() => {});
              if (cloneForRoot) c.put('/', cloneForRoot).catch(() => {});
              if (cloneForAssets) {
                cloneForAssets.text().then((html) => {
                  const assetMatches = html.match(/\/assets\/[^"'\s<>]+\.(?:js|css)/g) || [];
                  assetMatches.forEach((assetUrl) => {
                    c.match(assetUrl).then((hit) => {
                      if (!hit) {
                        fetch(assetUrl).then((ar) => {
                          if (ar && ar.status === 200 && ar.type === 'basic') {
                            c.put(assetUrl, ar.clone()).catch(() => {});
                          }
                        }).catch(() => {});
                      }
                    }).catch(() => {});
                  });
                }).catch(() => {});
              }
            }
          });
        }
        return res;
      })
      .catch(async () => {
        const cached = await caches.match(event.request);
        if (cached) return cached;
        if (isNavigation) {
          return (await caches.match('/index.html')) || (await caches.match('/')) || Response.error();
        }
        return Response.error();
      })
  );
});

// Real Web Push Handler (delivers notifications even when screen is locked + refreshes open app immediately!)
self.addEventListener('push', (event) => {
  let data = {
    title: 'ROMA Cafe ☕',
    body: 'لديك تحديث جديد في بطاقة ROMA Club!',
    url: APP_URL,
    icon: '/icon.png',
    badge: '/badge.png',
    tag: 'roma-club',
  };

  if (event.data) {
    try {
      const parsed = event.data.json();
      data = { ...data, ...parsed };
    } catch {
      data.body = event.data.text() || data.body;
    }
  }

  event.waitUntil(
    Promise.all([
      self.registration.showNotification(data.title, {
        body: data.body,
        icon: data.icon || '/icon.png',
        badge: data.badge || '/badge.png',
        tag: data.tag || 'roma-club',
        renotify: true,
        dir: 'rtl',
        lang: 'ar',
        vibrate: [150, 80, 150],
        data: { url: data.url || APP_URL },
      }),
      self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then((clients) => {
        for (const client of clients) {
          client.postMessage({ type: 'ROMA_PUSH_RECEIVED', payload: data });
        }
      }),
    ])
  );
});

self.addEventListener('notificationclick', (event) => {
  event.notification.close();
  const targetUrl = event.notification?.data?.url || APP_URL;
  event.waitUntil(
    self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then((clients) => {
      for (const client of clients) {
        if ('focus' in client) {
          client.focus();
          client.postMessage({ type: 'ROMA_PUSH_RECEIVED' });
          return;
        }
      }
      if (self.clients.openWindow) {
        return self.clients.openWindow(targetUrl);
      }
    })
  );
});
