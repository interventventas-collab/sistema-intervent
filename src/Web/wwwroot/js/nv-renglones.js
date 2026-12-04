// 2026-12-03: Nueva venta (versión nueva) — la lista tipo Excel se llena de renglones vacíos hasta abajo.
// Blazor dibuja de más y acá se esconden los que no entran. Se reacomoda solo si cambia el tamaño o el zoom.
(function () {
    var ALTO = 41, mirada = null, obs = null;
    function acomodar() {
        var l = document.querySelector('.nvx-lista');
        if (!l) return;
        // el encabezado y el renglón de carga dejan el mismo lugar que la barrita de desplazamiento
        if (l.parentElement) l.parentElement.style.setProperty('--nvx-barra', Math.max(0, l.offsetWidth - l.clientWidth - 2) + 'px');
        var vac = l.querySelectorAll('tr.nvx-vacia');
        if (!vac.length || !l.clientHeight) return;
        var usado = 0;
        l.querySelectorAll('tr:not(.nvx-vacia)').forEach(function (r) { usado += r.getBoundingClientRect().height; });
        var libre = Math.floor(l.clientHeight - usado - 2);
        var n = Math.min(vac.length, Math.max(1, Math.floor(libre / ALTO)));
        var alto = Math.max(ALTO, Math.floor(libre / n));   // lo que sobra se reparte: no queda franja blanca
        var resto = Math.max(0, libre - alto * n);
        vac.forEach(function (r, i) {
            var d = i < n ? '' : 'none', h = (alto + (i < resto ? 1 : 0)) + 'px';
            if (r.style.display !== d) r.style.display = d;
            if (i < n && r.style.height !== h) r.style.height = h;
        });
    }
    window.nvRenglones = function () {
        var l = document.querySelector('.nvx-lista');
        if (l !== mirada) {
            if (obs) obs.disconnect();
            mirada = l;
            if (l && window.ResizeObserver) {
                obs = new ResizeObserver(function () { requestAnimationFrame(acomodar); });
                obs.observe(l);
                var t = l.querySelector('table'); if (t) obs.observe(t);
            }
        }
        acomodar();
    };
})();
