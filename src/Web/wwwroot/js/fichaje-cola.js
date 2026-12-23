/* 23/12/2026: fichajes que se guardan en el celular y se mandan solos cuando vuelve la conexión.
   Lo usan el fichador, la página del empleado y fichar-offline.html. */
(function () {
    const K = 'fichaje-cola', KR = 'fichaje-rechazados';
    const leer = k => { try { return JSON.parse(localStorage.getItem(k) || '[]'); } catch (_) { return []; } };
    const guardar = (k, v) => localStorage.setItem(k, JSON.stringify(v));
    let mandando = null;

    async function mandarUno(it) {
        const c = new AbortController(), t = setTimeout(() => c.abort(), 15000);
        try {
            const r = await fetch('/api/fichaje/excepcional', {
                method: 'POST', headers: { 'Content-Type': 'application/json' }, signal: c.signal,
                body: JSON.stringify(Object.assign({}, it, { enviadoMs: Date.now() }))
            });
            if (!r.ok) return null;             // el sistema no anda: se reintenta después
            const j = await r.json();
            return typeof j.ok === 'boolean' ? j : null;
        } catch (_) { return null; } finally { clearTimeout(t); }
    }

    window.fichajeCola = {
        agregar(it) { const q = leer(K); q.push(it); guardar(K, q); },
        cantidad() { return leer(K).length; },
        rechazados() { return leer(KR); },
        limpiarRechazados() { guardar(KR, []); },
        /* Manda lo guardado. Devuelve {enviados, quedan, ultimo}. Lo que el servidor rechaza (PIN mal) pasa a
           "rechazados" para mostrarlo: nunca se pierde en silencio. */
        enviar() {
            if (mandando) return mandando;
            mandando = (async () => {
                let enviados = 0, ultimo = null;
                for (const it of leer(K)) {
                    const r = await mandarUno(it);
                    if (!r) break;
                    ultimo = r;
                    guardar(K, leer(K).filter(x => x.clienteId !== it.clienteId));
                    if (r.ok) enviados++;
                    else { const m = leer(KR); m.push({ nombre: it.nombre || '', tipo: it.tipo, horaMs: it.horaMs, mensaje: r.mensaje }); guardar(KR, m); }
                }
                return { enviados, quedan: leer(K).length, ultimo };
            })().finally(() => { mandando = null; });
            return mandando;
        },
        guardarEmpleados(lista) {
            try { localStorage.setItem('fichaje-empleados', JSON.stringify({ dia: new Date().toDateString(), lista })); } catch (_) { }
        }
    };
    window.addEventListener('online', () => window.fichajeCola.enviar());
    setInterval(() => { if (leer(K).length) window.fichajeCola.enviar(); }, 30000);
    if (leer(K).length) window.fichajeCola.enviar();
})();
