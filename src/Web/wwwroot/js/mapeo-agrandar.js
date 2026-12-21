// 15/12/2026: en el Mapeo, las ventanitas (Novedades y el globito de una parada) se agrandaban con la rueda.
// 21/12/2026: la rueda molestaba (los primeros giros agrandaban en vez de bajar por la lista). Ahora:
//   · la rueda SOLO mueve la lista (lo normal del navegador, acá no se toca);
//   · Novedades: botones Normal / Grande / Todo el alto arriba + una rayita abajo para arrastrar.
//     Se acuerda del último tamaño (localStorage) y abre así la próxima vez.
//   · Globito de una parada: botón ⤢ / ⤡ arriba a la derecha.
// El "nivel" va de 0 (tamaño de siempre) a 1 (lo más grande). Vive en el elemento (o en
// window.__mapeoIwNivel para el globito), sin avisarle a Blazor: no se pierde lo que se está escribiendo.
(function () {
    const entre = (a, b, n) => a + (b - a) * n;
    const GUARDADO = 'mapeoIslaNivel';
    const TAMANOS = { normal: 0, grande: 0.5, alto: 1 };

    // ── Novedades ──
    const nivelIsla = isla => parseFloat(isla.getAttribute('data-grande')) || 0;

    // Cuánto puede crecer la lista hasta tocar el borde de abajo del mapa.
    function libreIsla(isla) {
        const lista = isla.querySelector('.isla-list'), mapa = isla.closest('.mapeo-map');
        if (!lista || !mapa) return null;
        const tope = Math.min(mapa.getBoundingClientRect().bottom, window.innerHeight);
        const pie = isla.querySelector('.isla-pie'), manija = isla.querySelector('.isla-manija');
        // Se mide desde lo de arriba y no desde la lista: con zoom, algunos navegadores dan otra posición.
        const arriba = (lista.previousElementSibling || isla).getBoundingClientRect().bottom;
        return Math.max(200, tope - arriba - (pie ? pie.offsetHeight : 0) - (manija ? manija.offsetHeight : 0) - 14);
    }

    function medirIsla(isla) {
        const n = nivelIsla(isla);
        if (!n) return;
        const libre = libreIsla(isla);
        if (libre === null) return;
        const z = entre(1, 1.15, n);
        isla.style.setProperty('--isla-n', n);
        isla.style.setProperty('--isla-z', z);
        isla.style.setProperty('--isla-alto', Math.round(entre(window.innerHeight * 0.46, libre, n) / z) + 'px');
    }

    // Marca qué botón queda prendido (cerca de un tamaño fijo; si arrastró a mano, ninguno).
    function marcarBoton(isla, n) {
        let cual = '';
        for (const k in TAMANOS) if (Math.abs(TAMANOS[k] - n) < 0.04) cual = k;
        isla.setAttribute('data-tam', cual);
    }

    function ponerNivel(isla, n, guardar) {
        n = Math.max(0, Math.min(1, n));
        if (n < 0.01) n = 0; else if (n > 0.99) n = 1;
        if (n) isla.setAttribute('data-grande', n); else isla.removeAttribute('data-grande');
        marcarBoton(isla, n);
        medirIsla(isla);
        if (guardar) try { localStorage.setItem(GUARDADO, String(n)); } catch (_) { }
    }

    function nivelGuardado() {
        try { return parseFloat(localStorage.getItem(GUARDADO)) || 0; } catch (_) { return 0; }
    }

    // Al abrirse (Blazor la vuelve a crear cada vez), arranca en el último tamaño elegido.
    function revisarIsla() {
        const isla = document.querySelector('.isla.open');
        if (!isla || isla.hasAttribute('data-tam')) return;
        ponerNivel(isla, nivelGuardado(), false);
    }
    new MutationObserver(revisarIsla).observe(document.documentElement, { childList: true, subtree: true, attributes: true, attributeFilter: ['class'] });

    // Botones de tamaño (el clic llega también con stopPropagation de Blazor: escuchamos en captura).
    document.addEventListener('click', function (e) {
        const b = e.target && e.target.closest && e.target.closest('.isla-tam[data-tam]');
        if (b) {
            const isla = b.closest('.isla.open');
            if (isla) ponerNivel(isla, TAMANOS[b.getAttribute('data-tam')] || 0, true);
            return;
        }
        const g = e.target && e.target.closest && e.target.closest('.mapeo-iw-tam');
        if (g) { e.preventDefault(); e.stopPropagation(); cambiarGlobito(g); }
    }, true);

    // Rayita de abajo: se arrastra para agrandar o achicar a gusto.
    let arrastre = null;
    document.addEventListener('pointerdown', function (e) {
        const m = e.target && e.target.closest && e.target.closest('.isla-manija');
        if (!m) return;
        const isla = m.closest('.isla.open'), libre = isla && libreIsla(isla);
        if (!isla || libre === null) return;
        e.preventDefault();
        const rango = Math.max(80, libre - window.innerHeight * 0.46);
        arrastre = { isla, y0: e.clientY, n0: nivelIsla(isla), rango };
        isla.classList.add('arrastrando');
        try { m.setPointerCapture(e.pointerId); } catch (_) { }
    });
    document.addEventListener('pointermove', function (e) {
        if (!arrastre) return;
        ponerNivel(arrastre.isla, arrastre.n0 + (e.clientY - arrastre.y0) / arrastre.rango, false);
    });
    function soltar() {
        if (!arrastre) return;
        arrastre.isla.classList.remove('arrastrando');
        ponerNivel(arrastre.isla, nivelIsla(arrastre.isla), true);
        arrastre = null;
    }
    document.addEventListener('pointerup', soltar);
    document.addEventListener('pointercancel', soltar);

    // ── Globito de una parada ──
    // Lo usa también wrapIw (mapeo-google.js) al volver a dibujarlo, para que no pierda el tamaño.
    window.__mapeoIwNivel = 0;
    window.__mapeoIwEstilo = function () {
        const n = window.__mapeoIwNivel || 0;
        if (!n) return '';
        const z = entre(1, 1.3, n);
        return 'zoom:' + z.toFixed(3) + ';max-width:' + Math.round(entre(300, 360, n)) + 'px;max-height:' + (entre(42, 68, n) / z).toFixed(2) + 'vh;';
    };
    window.__mapeoIwBoton = function () {
        const g = window.__mapeoIwNivel ? 1 : 0;
        return '<button type="button" class="mapeo-iw-tam" title="' + (g ? 'Achicar' : 'Agrandar') + '" style="float:right;margin:0 0 4px 6px;border:1px solid #d4d4d4;background:#fff;border-radius:6px;padding:0 6px;font-size:14px;line-height:20px;cursor:pointer;color:#404040;">' + (g ? '⤡' : '⤢') + '</button>';
    };

    // Si al agrandarse se sale del mapa, lo corre lo justo para que se vea entero.
    function acomodar(iw) {
        const caja = iw.querySelector('.gm-style-iw-c') || iw;
        const div = iw.closest('.mapeo-map');
        if (!div || !window.mapeoFlex || !window.mapeoFlex.correr) return;
        const c = caja.getBoundingClientRect(), m = div.getBoundingClientRect();
        let dx = 0, dy = 0;
        if (c.top < m.top + 70) dy = c.top - m.top - 70;
        if (c.left < m.left + 10) dx = c.left - m.left - 10;
        else if (c.right > m.right - 10) dx = c.right - m.right + 10;
        if (dx || dy) window.mapeoFlex.correr(dx, dy);
    }

    function cambiarGlobito(boton) {
        const cont = boton.closest('.mapeo-iw');
        if (!cont) return;
        window.__mapeoIwNivel = window.__mapeoIwNivel ? 0 : 1;
        cont.style.cssText = window.__mapeoIwEstilo();
        const g = window.__mapeoIwNivel ? 1 : 0;
        boton.textContent = g ? '⤡' : '⤢';
        boton.title = g ? 'Achicar' : 'Agrandar';
        const iw = cont.closest('.gm-style-iw-a') || cont.closest('.gm-style-iw');
        if (iw) setTimeout(() => acomodar(iw), 60);
    }

    window.addEventListener('resize', () => document.querySelectorAll('.isla.open[data-grande]').forEach(medirIsla));
})();
