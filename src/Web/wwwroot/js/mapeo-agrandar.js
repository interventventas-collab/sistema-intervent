// 15/12/2026: en el Mapeo, las ventanitas (Novedades y el globito de una parada) se van agrandando DE A POCO
// al girar la rueda del mouse hacia abajo arriba de ellas, y se achican de a poco girándola hacia arriba.
// El "nivel" va de 0 (tamaño de siempre) a 1 (lo más grande). Recién en 1 la rueda baja por la lista.
// Vive en el elemento (o en window.__mapeoIwNivel para el globito, que se vuelve a dibujar cuando llega
// la foto de la calle), sin avisarle a Blazor: no se pierde lo que se está escribiendo.
(function () {
    const RECORRIDO = 600;   // cuánta rueda hace falta para ir de 0 a 1 (un giro de mouse común = 100 a 120)
    const entre = (a, b, n) => a + (b - a) * n;

    // Para achicar, el giro hacia arriba tiene que EMPEZAR con la lista ya arriba de todo: así, volver
    // rápido desde abajo no la achica de golpe.
    let ultimoGiro = 0, empezoArriba = true;
    function giroDesdeArriba(estaArriba) {
        const ahora = Date.now();
        if (ahora - ultimoGiro > 250) empezoArriba = estaArriba;
        ultimoGiro = ahora;
        return estaArriba && empezoArriba;
    }

    // Nivel nuevo según el giro, o null si este giro no cambia el tamaño (y entonces mueve la lista).
    function nivelNuevo(e, nivel, estaArriba) {
        const puedeAchicar = giroDesdeArriba(estaArriba);
        const px = e.deltaY * (e.deltaMode === 1 ? 33 : e.deltaMode === 2 ? 400 : 1);
        if (px > 0 ? nivel >= 1 : (nivel <= 0 || !puedeAchicar)) return null;
        const paso = Math.max(-0.25, Math.min(0.25, px / RECORRIDO));
        const n = Math.max(0, Math.min(1, nivel + paso));
        return n < 0.01 ? 0 : n > 0.99 ? 1 : n;
    }

    // ── Novedades ──
    const nivelIsla = isla => parseFloat(isla.getAttribute('data-grande')) || 0;

    function medirIsla(isla) {
        const n = nivelIsla(isla);
        const lista = isla.querySelector('.isla-list'), mapa = isla.closest('.mapeo-map');
        if (!n || !lista || !mapa) return;
        const tope = Math.min(mapa.getBoundingClientRect().bottom, window.innerHeight);
        const pie = isla.querySelector('.isla-pie');
        // Se mide desde lo de arriba y no desde la lista: con zoom, algunos navegadores dan otra posición.
        const arriba = (lista.previousElementSibling || isla).getBoundingClientRect().bottom;
        const libre = Math.max(200, tope - arriba - (pie ? pie.offsetHeight : 0) - 14);
        const z = entre(1, 1.15, n);
        isla.style.setProperty('--isla-n', n);
        isla.style.setProperty('--isla-z', z);
        isla.style.setProperty('--isla-alto', Math.round(entre(window.innerHeight * 0.46, libre, n) / z) + 'px');
    }

    function rueditaIsla(e, isla) {
        const lista = isla.querySelector('.isla-list');
        const n = nivelNuevo(e, nivelIsla(isla), !lista || lista.scrollTop <= 0);
        if (n === null) return;
        e.preventDefault();
        if (n) isla.setAttribute('data-grande', n); else isla.removeAttribute('data-grande');
        medirIsla(isla);
    }

    // ── Globito de una parada ──
    // Lo usa también wrapIw (mapeo-google.js) al volver a dibujarlo, para que no pierda el tamaño.
    window.__mapeoIwNivel = 0;
    window.__mapeoIwEstilo = function () {
        const n = window.__mapeoIwNivel || 0;
        if (!n) return '';
        const z = entre(1, 1.3, n);
        return 'zoom:' + z.toFixed(3) + ';max-width:' + Math.round(entre(300, 360, n)) + 'px;max-height:' + (entre(42, 68, n) / z).toFixed(2) + 'vh;';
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

    let esperaAcomodar = 0;
    function rueditaGlobito(e, cont) {
        // El que tiene scroll puede ser el contenido o alguna caja de Google que lo envuelve.
        let arriba = true;
        for (let x = cont; x && !x.classList.contains('gm-style-iw'); x = x.parentElement) if (x.scrollTop > 0) arriba = false;
        const n = nivelNuevo(e, window.__mapeoIwNivel || 0, arriba);
        if (n === null) return;
        e.preventDefault();
        window.__mapeoIwNivel = n;
        cont.style.cssText = window.__mapeoIwEstilo();
        const iw = cont.closest('.gm-style-iw-a') || cont.closest('.gm-style-iw');
        clearTimeout(esperaAcomodar);   // corre el mapa una sola vez, cuando la rueda se queda quieta
        if (iw) esperaAcomodar = setTimeout(() => acomodar(iw), 150);
    }

    // En captura: Google frena la rueda adentro de sus globitos y si no, no nos llegaría.
    document.addEventListener('wheel', function (e) {
        if (e.ctrlKey || !e.deltaY || !e.target || !e.target.closest) return;
        const isla = e.target.closest('.isla.open');
        if (isla) { rueditaIsla(e, isla); return; }
        const globo = e.target.closest('.gm-style-iw');
        const cont = globo && globo.querySelector('.mapeo-iw');
        if (cont) rueditaGlobito(e, cont);
    }, { capture: true, passive: false });

    window.addEventListener('resize', () => document.querySelectorAll('.isla.open[data-grande]').forEach(medirIsla));
})();
