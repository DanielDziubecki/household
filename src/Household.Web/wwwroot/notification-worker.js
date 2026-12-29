// Shows a generic alert and opens the item it is about. It caches nothing and handles no requests.
const itemPath = /^\/items\/[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;

function itemAddress(value) {
  try {
    const url = new URL(value, self.location.origin);
    return url.origin === self.location.origin && itemPath.test(url.pathname) ? url.origin + url.pathname : null;
  } catch {
    return null;
  }
}

self.addEventListener('push', event => {
  let itemUrl;
  try { itemUrl = event.data?.json()?.itemUrl; } catch { /* The alert is the same without a link. */ }
  event.waitUntil(self.registration.showNotification('Nowość we wspólnym kalendarzu', {
    body: 'Otwórz Household, aby zobaczyć szczegóły.',
    icon: '/household-192.png',
    lang: 'pl',
    data: { itemUrl },
  }));
});

self.addEventListener('notificationclick', event => {
  event.notification.close();
  const address = itemAddress(event.notification.data?.itemUrl);
  if (address) event.waitUntil(self.clients.openWindow(address));
});
