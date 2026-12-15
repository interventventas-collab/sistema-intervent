// 15/12/2026: en el Mapeo, las ventanitas (Novedades y el globito de una parada) se agrandan al girar la
// rueda del mouse hacia abajo arriba de ellas, y vuelven a su tamaño girándola hacia arriba.
// El tamaño vive en el elemento (o en window.__mapeoIwGrande para el globito, que se vuelve a dibujar
// cuando llega la foto de la calle), sin avisarle a Blazor: no se pierde lo que se está escribiendo.
(function () {
    const ZOOM_LISTA = 1.15;

    // Para achicar, el giro hacia arriba tiene que EMPEZAR con la lista ya arriba de todo: así, volver
    // rápido desde abajo no la achica de golpe.
    let ultimoGiro = 0, empezoArriba = true;
    function giroDesdeArriba(estaArriba) {
        const ahora = Date.now();
        if (ahora - ultimoGiro > 250) empezoArriba = estaArriba;
        ultimoGiro = ahora;
        return estaArriba && empezoArriba;
    }

    function altoLista(isla) {
        const lista = isla.querySelector('.isla-list');
        const mapa = isla.closest('.mapeo-map');
        if (!lista || !mapa) return;
        const tope = Math.min(mapa.getBoundingClientRect().bottom, window.innerHeight);
        const pie = isla.querySelector('.isla-pie');
        // Se mide desde lo de arriba y no desde la lista: con zoom, algunos navegadores dan otra posición.
        const arriba = (lista.previousElementSibling || isla).getBoundingClientRect().bottom;
        const libre = tope - arriba - (pie ? pie.offsetHeight : 0) - 14;
        isla.style.setProperty('--isla-alto', Math.max(200, Math.round(libre / ZOOM_LISTA)) + 'px');
    }

    function rueditaIsla(e, isla) {
        const grande = isla.hasAttribute('data-grande');
        const lista = isla.querySelector('.isla-list');
        const puedeAchicar = giroDesdeArriba(!lista || lista.scrollTop <= 0);
        if (!grande && e.deltaY > 0) {
            e.preventDefault();
            isla.setAttribute('data-grande', '');
            altoLista(isla);
        } else if (grande && e.deltaY < 0 && puedeAchicar) {
            e.preventDefault();
            isla.removeAttribute('data-grande');
        }
    }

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

    function rueditaGlobito(e, cont) {
        const grande = cont.hasAttribute('data-grande');
        // El que tiene scroll puede ser el contenido o alguna caja de Google que lo envuelve.
        let arriba = true;
        for (let n = cont; n && !n.classList.contains('gm-style-iw'); n = n.parentElement) if (n.scrollTop > 0) arriba = false;
        const puedeAchicar = giroDesdeArriba(arriba);
        if (!grande && e.deltaY > 0) {
            window.__mapeoIwGrande = true;
            cont.setAttribute('data-grande', '');
        } else if (grande && e.deltaY < 0 && puedeAchicar) {
            window.__mapeoIwGrande = false;
            cont.removeAttribute('data-grande');
        } else return;
        e.preventDefault();
        const iw = cont.closest('.gm-style-iw-a') || cont.closest('.gm-style-iw');
        if (iw) setTimeout(() => acomodar(iw), 30);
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

    window.addEventListener('resize', () => document.querySelectorAll('.isla.open[data-grande]').forEach(altoLista));
})();
