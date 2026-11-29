// 2026-11-29: WhatsApp EN VIVO. Muestra la pantalla del Chrome del robot (fotos JPG que llegan por
// WebSocket) en un <canvas> y le manda el mouse y el teclado de la persona.
// Una sola conexion por pestana. Se reconecta solo si se corta.
// Teclado: un <textarea> invisible recibe lo que se escribe (asi andan tildes, ñ, emojis, el teclado
// del celu y pegar). Las teclas especiales (Enter, Borrar, flechas, atajos con Ctrl) van aparte.
window.waPantalla = (function () {
    var W = 1280, H = 800;
    var st = null;
    var ESPECIALES = {
        Enter: 1, Backspace: 1, Tab: 1, Escape: 1, Delete: 1, Insert: 1, Home: 1, End: 1, PageUp: 1, PageDown: 1,
        ArrowUp: 1, ArrowDown: 1, ArrowLeft: 1, ArrowRight: 1,
        F1: 1, F2: 1, F3: 1, F4: 1, F5: 1, F6: 1, F7: 1, F8: 1, F9: 1, F10: 1, F11: 1, F12: 1
    };

    function urlWs() {
        return (location.protocol === 'https:' ? 'wss://' : 'ws://') + location.host + '/api/hubs/wa-vivo/ws';
    }

    function mandar(o) {
        if (st && st.ws && st.ws.readyState === 1) st.ws.send(JSON.stringify(o));
    }

    function avisar(metodo, arg) {
        if (st && st.ref) st.ref.invokeMethodAsync(metodo, arg).catch(function () { });
    }

    function punto(e) {
        var r = st.canvas.getBoundingClientRect();
        return {
            x: Math.round((e.clientX - r.left) * W / r.width),
            y: Math.round((e.clientY - r.top) * H / r.height)
        };
    }

    function mods(e) { return { ctrl: !!e.ctrlKey, alt: !!e.altKey, shift: !!e.shiftKey, meta: !!e.metaKey }; }

    function dibujar(blob) {
        // Si llegan fotos mas rapido de lo que se dibujan, se queda solo con la ultima.
        st.pendiente = blob;
        if (st.dibujando) return;
        st.dibujando = true;
        var sig = function () {
            var b = st && st.pendiente;
            if (!b) { if (st) st.dibujando = false; return; }
            st.pendiente = null;
            createImageBitmap(b).then(function (bmp) {
                if (st && st.ctx) st.ctx.drawImage(bmp, 0, 0, W, H);
                if (bmp.close) bmp.close();
                if (st && !st.hayFoto) { st.hayFoto = true; avisar('HayFoto', true); }
                sig();
            }).catch(function () { sig(); });
        };
        sig();
    }

    function abrirWs() {
        if (!st || st.cerrado) return;
        var ws = new WebSocket(urlWs());
        ws.binaryType = 'blob';
        st.ws = ws;
        ws.onopen = function () { st.reintento = 0; avisar('Conexion', true); };
        ws.onmessage = function (ev) {
            if (typeof ev.data === 'string') { avisar('Estado', ev.data); return; }
            dibujar(ev.data);
        };
        ws.onclose = function () {
            if (!st || st.ws !== ws) return;
            avisar('Conexion', false);
            if (st.cerrado) return;
            var espera = Math.min(10000, 1000 * Math.pow(2, st.reintento++));
            st.timer = setTimeout(abrirWs, espera);
        };
        ws.onerror = function () { };
    }

    function armar(caja) {
        caja.innerHTML = '';
        var canvas = document.createElement('canvas');
        canvas.width = W; canvas.height = H;
        canvas.className = 'wap-canvas';
        canvas.tabIndex = -1;
        var ta = document.createElement('textarea');
        ta.className = 'wap-teclado';
        ta.setAttribute('autocomplete', 'off');
        ta.setAttribute('autocorrect', 'off');
        ta.setAttribute('autocapitalize', 'off');
        ta.setAttribute('spellcheck', 'false');
        ta.setAttribute('aria-label', 'Escribir en WhatsApp');
        caja.appendChild(canvas);
        caja.appendChild(ta);
        st.canvas = canvas;
        st.ctx = canvas.getContext('2d');
        st.ta = ta;

        // ---- mouse / dedo ----
        var ultimoClick = { t: 0, x: 0, y: 0, n: 0 };
        var apretado = false, ultimoMove = 0, toque = null;

        canvas.addEventListener('pointerdown', function (e) {
            e.preventDefault();
            ta.focus({ preventScroll: true });
            var p = punto(e);
            if (e.pointerType === 'touch') {
                // Con el dedo: si se arrastra es scroll, si no se mueve es un toque (click).
                toque = { x0: e.clientX, y0: e.clientY, ultY: e.clientY, ultX: e.clientX, p: p, movio: false };
                try { canvas.setPointerCapture(e.pointerId); } catch (x) { }
                return;
            }
            var ahora = Date.now();
            var n = (ahora - ultimoClick.t < 450 && Math.abs(p.x - ultimoClick.x) < 8 && Math.abs(p.y - ultimoClick.y) < 8)
                ? Math.min(3, ultimoClick.n + 1) : 1;
            ultimoClick = { t: ahora, x: p.x, y: p.y, n: n };
            apretado = e.button === 0;
            try { canvas.setPointerCapture(e.pointerId); } catch (x) { }
            var m = mods(e);
            mandar({ t: 'm', e: 'down', x: p.x, y: p.y, b: e.button, n: n, ctrl: m.ctrl, alt: m.alt, shift: m.shift, meta: m.meta });
        });
        canvas.addEventListener('pointermove', function (e) {
            if (e.pointerType === 'touch') {
                if (!toque) return;
                var dy = toque.ultY - e.clientY, dx = toque.ultX - e.clientX;
                if (Math.abs(e.clientY - toque.y0) > 8 || Math.abs(e.clientX - toque.x0) > 8) toque.movio = true;
                if (toque.movio && (Math.abs(dy) > 2 || Math.abs(dx) > 2)) {
                    var r = canvas.getBoundingClientRect();
                    mandar({ t: 'w', x: toque.p.x, y: toque.p.y, dx: dx * W / r.width * 1.5, dy: dy * H / r.height * 1.5 });
                    toque.ultY = e.clientY; toque.ultX = e.clientX;
                }
                return;
            }
            var ahora = Date.now();
            if (ahora - ultimoMove < 40) return; // no mandar 200 movimientos por segundo
            ultimoMove = ahora;
            var p = punto(e);
            mandar({ t: 'm', e: 'move', x: p.x, y: p.y, apretado: apretado });
        });
        var soltar = function (e) {
            if (e.pointerType === 'touch') {
                if (toque && !toque.movio) {
                    mandar({ t: 'm', e: 'move', x: toque.p.x, y: toque.p.y });
                    mandar({ t: 'm', e: 'down', x: toque.p.x, y: toque.p.y, b: 0, n: 1 });
                    mandar({ t: 'm', e: 'up', x: toque.p.x, y: toque.p.y, b: 0, n: 1 });
                }
                toque = null;
                return;
            }
            var p = punto(e);
            apretado = false;
            mandar({ t: 'm', e: 'up', x: p.x, y: p.y, b: e.button, n: ultimoClick.n });
        };
        canvas.addEventListener('pointerup', soltar);
        canvas.addEventListener('pointercancel', function () { toque = null; apretado = false; });
        canvas.addEventListener('contextmenu', function (e) { e.preventDefault(); });
        canvas.addEventListener('wheel', function (e) {
            e.preventDefault();
            var k = e.deltaMode === 1 ? 40 : e.deltaMode === 2 ? 800 : 1;
            var p = punto(e);
            mandar({ t: 'w', x: p.x, y: p.y, dx: e.deltaX * k, dy: e.deltaY * k });
        }, { passive: false });

        // ---- teclado ----
        ta.addEventListener('keydown', function (e) {
            if (e.isComposing || e.keyCode === 229) return;
            var k = e.key;
            var ctrlOMeta = e.ctrlKey || e.metaKey;
            var altGr = e.ctrlKey && e.altKey; // en Windows AltGr (la @ en teclado español) llega como Ctrl+Alt
            if (ctrlOMeta && !altGr && (k === 'v' || k === 'V')) return; // pegar: lo agarra el evento paste
            if (ESPECIALES[k]) {
                e.preventDefault();
                var m = mods(e);
                mandar({ t: 'k', tecla: k, ctrl: m.ctrl, alt: m.alt, shift: m.shift, meta: m.meta });
                return;
            }
            if (k && k.length === 1 && (ctrlOMeta || e.altKey) && !altGr) {
                e.preventDefault(); // atajo: Ctrl+A, Ctrl+F...
                var m2 = mods(e);
                mandar({ t: 'k', tecla: k, ctrl: m2.ctrl, alt: m2.alt, shift: m2.shift, meta: m2.meta });
            }
            // El resto (letras comunes) entra al textarea y sale por 'input'.
        });
        var vaciar = function () {
            var v = ta.value;
            if (v) { mandar({ t: 'txt', texto: v }); ta.value = ''; }
        };
        ta.addEventListener('input', function (e) { if (!e.isComposing) vaciar(); });
        ta.addEventListener('compositionend', vaciar);
        ta.addEventListener('paste', function (e) {
            e.preventDefault();
            var txt = (e.clipboardData || window.clipboardData).getData('text');
            if (txt) mandar({ t: 'txt', texto: txt });
        });
        ta.addEventListener('focus', function () { avisar('Teclado', true); });
        ta.addEventListener('blur', function () { avisar('Teclado', false); });
    }

    function alVolver() {
        if (document.visibilityState === 'visible') mandar({ t: 'foto' });
    }

    function conectar(caja, ref) {
        desconectar();
        st = { ref: ref, cerrado: false, reintento: 0, hayFoto: false };
        armar(caja);
        document.addEventListener('visibilitychange', alVolver);
        abrirWs();
    }

    function desconectar() {
        if (!st) return;
        st.cerrado = true;
        clearTimeout(st.timer);
        try { if (st.ws) st.ws.close(); } catch (x) { }
        document.removeEventListener('visibilitychange', alVolver);
        st = null;
    }

    function enfocar() { if (st && st.ta) st.ta.focus({ preventScroll: true }); }

    // Ventana emergente aparte (se puede pasar a otra pantalla y dejar siempre abierta).
    function ventana(query) {
        var w = window.open('/whatsapp-web/ventana' + (query || ''), 'wa_en_vivo', 'popup=yes,width=1320,height=900');
        if (w) w.focus();
        return !!w;
    }

    return { conectar: conectar, desconectar: desconectar, enfocar: enfocar, ventana: ventana };
})();
