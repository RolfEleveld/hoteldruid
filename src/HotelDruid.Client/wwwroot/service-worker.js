self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', event => event.waitUntil(self.clients.claim()));
self.addEventListener('fetch', () => { });
self.addEventListener('notificationclick', event => openDesk(event));

function openDesk(event) {
    event.notification.close();
    const target = event.notification.data && event.notification.data.url ? event.notification.data.url : '/messages';
    event.waitUntil(self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then(windows => {
        for (const client of windows) {
            if ('focus' in client) {
                if ('navigate' in client)
                    client.navigate(target);
                return client.focus();
            }
        }
        return self.clients.openWindow(target);
    }));
}
