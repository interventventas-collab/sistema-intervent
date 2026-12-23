/*
 * 2026-06-05: Service Worker minimalista para hacer instalables las PWAs
 * (Mis Pedidos y Fichador). Chrome exige un SW con fetch handler para
 * mostrar el prompt "Instalar app".
 *
 * Solo guarda la página de fichaje sin conexión; todo lo demás va directo a la red.
 */

async function guardarOffline() {
    try {
        const c = await caches.open('fichaje-offline');
        for (const u of ['/fichar-offline.html', '/js/fichaje-cola.js']) {
            const r = await fetch(u, { cache: 'no-store' });
            if (r.ok) await c.put(u, r);
        }
    } catch (_) { /* sin red: queda lo que había */ }
}

self.addEventListener('install', (event) => {
    // Activa el SW nuevo inmediatamente sin esperar a que se cierren las pestañas viejas.
    self.skipWaiting();
    // 23/12/2026: página de fichaje sin conexión. Si no se puede bajar ahora, el SW se instala igual.
    event.waitUntil(guardarOffline());
});

self.addEventListener('activate', (event) => {
    // Toma control de todas las pestañas abiertas inmediatamente.
    event.waitUntil(self.clients.claim());
});

self.addEventListener('fetch', (event) => {
    // Pass-through en todo, salvo el fichaje (23/12/2026): si /fichador o /he/... no cargan porque no hay
    // conexión, o piden ?sinconexion=1, se muestra la página de fichaje guardada. Con conexión SIEMPRE va a la red.
    const req = event.request;
    const url = new URL(req.url);
    if (url.origin !== self.location.origin) return;
    if (url.pathname === '/js/fichaje-cola.js') {
        event.respondWith(fetch(req).catch(() => caches.match('/js/fichaje-cola.js', { ignoreSearch: true }).then(r => r || Response.error())));
        return;
    }
    if (req.mode !== 'navigate' || !/^\/(fichador|he\/)/.test(url.pathname)) return;
    const guardada = () => caches.match('/fichar-offline.html');
    event.respondWith((async () => {
        if (url.searchParams.has('sinconexion')) { const g = await guardada(); if (g) return g; }
        try {
            // no-store: sin red, la copia vieja del navegador abre la página pero se queda en "Cargando…".
            const r = await fetch(req, { cache: 'no-store' });
            if (r.status < 500) { guardarOffline(); return r; }
            return (await guardada()) || r;
        } catch (e) { return (await guardada()) || Response.error(); }
    })());
});

/* ════════════════════════════════════════════════════════════════════════
 * 2026-08-18: AVISOS DE WHATSAPP CON LA PANTALLA CERRADA (Web Push).
 *
 * El servidor manda un empujón VACÍO (sin texto adentro) — ver
 * Api/Services/WaPushService.cs para el motivo. El aviso lo armamos acá:
 * al recibirlo le preguntamos al sistema quién escribió último (la sesión
 * del usuario viaja sola, es el mismo dominio) y mostramos su nombre.
 *
 * Si esa consulta falla (sin señal, sesión vencida), igual mostramos un
 * aviso genérico: es preferible a que no suene nada.
 * ════════════════════════════════════════════════════════════════════════ */

self.addEventListener('push', (event) => {
    event.waitUntil((async () => {
        let titulo = 'WhatsApp';
        let cuerpo = 'Tenés un mensaje nuevo';
        try {
            const r = await fetch('/api/whatsapp/twilio/conversaciones', { credentials: 'include' });
            if (r.ok) {
                const convs = await r.json();
                const entrantes = (convs || [])
                    .filter(c => c.ultimoDireccion === 'INCOMING' && !c.archivado)
                    .sort((a, b) => new Date(b.ultimoAt) - new Date(a.ultimoAt));
                if (entrantes.length > 0) {
                    const c = entrantes[0];
                    titulo = c.clienteNombre || c.nombrePerfil || (c.numero || '').replace('whatsapp:', '');
                    cuerpo = c.ultimoMensaje || (c.ultimoMediaUrl ? '📷 Te mandaron un archivo' : 'Mensaje nuevo');
                    if (cuerpo.length > 120) cuerpo = cuerpo.slice(0, 120) + '…';
                }
            }
        } catch (e) { /* sin datos: queda el aviso genérico */ }

        await self.registration.showNotification(titulo, {
            body: cuerpo,
            icon: '/img/frisaap-icon.png',
            badge: '/img/frisaap-icon.png',
            tag: 'wa-nuevo',       // los avisos seguidos se pisan, no se apilan de a 20
            renotify: true,
            data: { url: '/wa' }
        });
    })());
});

/* Al tocar el aviso: si la pantalla ya está abierta en alguna pestaña, la trae al frente;
   si no, la abre. */
self.addEventListener('notificationclick', (event) => {
    event.notification.close();
    event.waitUntil((async () => {
        const url = (event.notification.data && event.notification.data.url) || '/wa';
        const abiertas = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
        for (const c of abiertas) {
            if (c.url.includes('/wa') && 'focus' in c) return c.focus();
        }
        if (self.clients.openWindow) return self.clients.openWindow(url);
    })());
});
