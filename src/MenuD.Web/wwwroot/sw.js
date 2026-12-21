// Aviso de pedido novo no celular/computador da loja, mesmo com o painel fechado (Web Push).
// Registrado só para /painel/: não mexe no cardápio dos clientes (não intercepta nenhuma página).

self.addEventListener("push", event => {
    let data = {};
    try { data = event.data ? event.data.json() : {}; }
    catch { data = { body: event.data ? event.data.text() : "" }; }

    event.waitUntil(self.registration.showNotification(data.title || "Novo pedido", {
        body: data.body || "Chegou um pedido pelo cardápio.",
        tag: data.tag || "menud-order",
        renotify: true,               // vibra/toca de novo mesmo se houver aviso parecido
        requireInteraction: true,     // no computador, fica na tela até alguém ver
        icon: "/apple-touch-icon.png",
        badge: "/favicon.png",
        vibrate: [200, 100, 200, 100, 400],
        data: { url: data.url || "/painel/pedidos" },
    }));
});

// Tocou no aviso: abre (ou traz para a frente) o painel de pedidos.
self.addEventListener("notificationclick", event => {
    event.notification.close();
    const url = (event.notification.data && event.notification.data.url) || "/painel/pedidos";
    event.waitUntil((async () => {
        const windows = await self.clients.matchAll({ type: "window", includeUncontrolled: true });
        for (const client of windows) {
            if (new URL(client.url).pathname.startsWith("/painel")) {
                if ("navigate" in client) { try { await client.navigate(url); } catch { /* outra origem */ } }
                return client.focus();
            }
        }
        return self.clients.openWindow(url);
    })());
});
