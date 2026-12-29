// Shows a shared event alert or a day-before reminder and opens its item, or Home when it is about several entries. It caches nothing and handles no requests.
const itemPath = /^\/items\/[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;

function targetAddress(value) {
  if (value === '/') return `${self.location.origin}/`;
  try {
    const url = new URL(value, self.location.origin);
    return url.origin === self.location.origin && itemPath.test(url.pathname) ? url.origin + url.pathname : null;
  } catch {
    return null;
  }
}

self.addEventListener('push', event => {
  let payload;
  try { payload = event.data?.json(); } catch { /* An older or malformed payload gets the generic text. */ }
  const hasText = typeof payload?.title === 'string' && payload.title && typeof payload?.body === 'string' && payload.body;
  event.waitUntil(self.registration.showNotification(hasText ? payload.title : 'Nowość we wspólnym kalendarzu', {
    body: hasText ? payload.body : 'Otwórz Household, aby zobaczyć szczegóły.',
    icon: '/household-192.png',
    lang: 'pl',
    data: { itemUrl: payload?.itemUrl },
  }));
});

self.addEventListener('notificationclick', event => {
  event.notification.close();
  const address = targetAddress(event.notification.data?.itemUrl);
  if (address) event.waitUntil(self.clients.openWindow(address));
});
