// 2026-11-26: "Plano del depósito" (/deposito/plano). Maneja el dedo / mouse sobre el dibujo:
//  - agrandar/achicar con Ctrl + ruedita (la ruedita sola baja la página), con los botones + / − o con dos dedos (cambia el viewBox);
//  - mover el plano arrastrando el fondo (un dedo en el celu);
//  - en modo editar, arrastrar una cosa del plano (los <g data-id>) y soltarla: avisa a Blazor
//    ElementoMovido(id, x, y) con las medidas del PLANO (metros, redondeado a 10 cm);
//  - tocar sin arrastrar: ElementoTocado(id) o FondoTocado().
// OJO con los ejes: en pantalla la calle queda a la izquierda, así que
//   X de pantalla = Y del plano (hacia el fondo)   ·   Y de pantalla = X del plano (a lo ancho).
window.planoDeposito = (function () {
  var estados = new WeakMap();
  var UMBRAL_PX = 5;

  function vb(svg) {
    var v = svg.viewBox && svg.viewBox.baseVal;
    if (v && v.width > 0) return { x: v.x, y: v.y, w: v.width, h: v.height };
    return { x: 0, y: 0, w: 44, h: 12 };
  }
  function setVb(svg, v) {
    svg.setAttribute('viewBox', v.x + ' ' + v.y + ' ' + v.w + ' ' + v.h);
    fijos(svg);
  }
  // 2026-12-02: cosas que se ven SIEMPRE del mismo tamaño en pantalla aunque se agrande o achique el
  // plano (la etiquetita de lo buscado, el pin al ubicar). Blazor dibuja <g class="pd-fijo" data-x data-y>
  // con el contenido en PÍXELES; acá se le pone translate(x y) scale(1/píxeles-por-metro).
  function fijos(svg) {
    if (!svg) return;
    var els = svg.querySelectorAll('.pd-fijo');
    if (!els.length) return;
    var m = svg.getScreenCTM();
    if (!m || !m.a) return;
    var k = 1 / m.a;
    els.forEach(function (g) {
      var x = parseFloat(g.getAttribute('data-x')), y = parseFloat(g.getAttribute('data-y'));
      if (isNaN(x) || isNaN(y)) return;
      g.setAttribute('transform', 'translate(' + x + ' ' + y + ') scale(' + k + ')');
    });
  }
  function aSvg(svg, cx, cy, m) {
    var pt = svg.createSVGPoint();
    pt.x = cx; pt.y = cy;
    var mat = m || svg.getScreenCTM().inverse();
    return pt.matrixTransform(mat);
  }
  function snap(v) { return Math.round(v * 10) / 10; }

  function zoomEn(svg, factor, px, py) {
    var v = vb(svg);
    var nw = v.w / factor, nh = v.h / factor;
    if (nw < 1.5 || nw > 400) return;
    setVb(svg, { x: px - (px - v.x) / factor, y: py - (py - v.y) / factor, w: nw, h: nh });
  }

  function init(svg, ref) {
    if (!svg) return;
    dispose(svg);
    var st = { ref: ref, editar: false, punteros: new Map(), modo: null, handlers: {} };
    estados.set(svg, st);
    svg.style.touchAction = 'none';
    // los .pd-fijo nuevos (o que Blazor movió de lugar) se acomodan apenas aparecen
    st.obs = new MutationObserver(function () { fijos(svg); });
    st.obs.observe(svg, { childList: true, subtree: true, attributes: true, attributeFilter: ['data-x', 'data-y'] });
    st.onResize = function () { fijos(svg); };
    window.addEventListener('resize', st.onResize);

    function down(e) {
      if (e.button !== undefined && e.button !== 0 && e.pointerType === 'mouse') return;
      // 2026-12-26: botones dibujados adentro del plano (🖨 Etiqueta): el toque es de ellos
      if (e.target && e.target.closest && e.target.closest('[data-boton]')) return;
      st.punteros.set(e.pointerId, { x: e.clientX, y: e.clientY });
      try { svg.setPointerCapture(e.pointerId); } catch (_) { }
      if (st.punteros.size === 2) {
        // dos dedos: pellizco para agrandar/achicar (se cancela cualquier arrastre)
        cancelarArrastre();
        var ps = Array.from(st.punteros.values());
        st.modo = { tipo: 'pinza', dist: Math.hypot(ps[0].x - ps[1].x, ps[0].y - ps[1].y) };
        return;
      }
      if (st.punteros.size > 2) return;
      var g = e.target && e.target.closest ? e.target.closest('[data-id]') : null;
      var mat = svg.getScreenCTM().inverse();
      var p0 = aSvg(svg, e.clientX, e.clientY, mat);
      // 2026-11-26: en modo editar, el NOMBRE de una zona/pasillo se arrastra solo (sin mover la zona)
      var lab = (st.editar && e.target && e.target.closest) ? e.target.closest('[data-etiqueta]') : null;
      if (lab) {
        st.modo = { tipo: 'etiqueta', g: lab, id: parseInt(lab.getAttribute('data-etiqueta'), 10),
          cx: e.clientX, cy: e.clientY, mat: mat, p0: p0, movio: false, dx: 0, dy: 0 };
        return;
      }
      st.modo = {
        tipo: (st.editar && g && g.getAttribute('data-fijo') !== '1') ? 'arrastre' : 'mover',
        g: g, id: g ? parseInt(g.getAttribute('data-id'), 10) : null,
        x0: g ? parseFloat(g.getAttribute('data-x')) : 0,
        y0: g ? parseFloat(g.getAttribute('data-y')) : 0,
        cx: e.clientX, cy: e.clientY, mat: mat, p0: p0, vb0: vb(svg), movio: false, dx: 0, dy: 0
      };
    }

    function move(e) {
      if (!st.punteros.has(e.pointerId)) return;
      st.punteros.set(e.pointerId, { x: e.clientX, y: e.clientY });
      var m = st.modo;
      if (!m) return;
      if (m.tipo === 'pinza') {
        var ps = Array.from(st.punteros.values());
        if (ps.length < 2) return;
        var d = Math.hypot(ps[0].x - ps[1].x, ps[0].y - ps[1].y);
        if (m.dist > 0 && d > 0) {
          var c = aSvg(svg, (ps[0].x + ps[1].x) / 2, (ps[0].y + ps[1].y) / 2);
          zoomEn(svg, d / m.dist, c.x, c.y);
        }
        m.dist = d;
        return;
      }
      if (!m.movio && Math.hypot(e.clientX - m.cx, e.clientY - m.cy) < UMBRAL_PX) return;
      m.movio = true;
      var p = aSvg(svg, e.clientX, e.clientY, m.mat);
      if (m.tipo === 'mover') {
        setVb(svg, { x: m.vb0.x - (p.x - m.p0.x), y: m.vb0.y - (p.y - m.p0.y), w: m.vb0.w, h: m.vb0.h });
      } else if (m.tipo === 'etiqueta' && m.g) {
        // corrimiento del nombre en metros de PANTALLA, de a 5 cm
        m.dx = Math.round((p.x - m.p0.x) * 20) / 20; m.dy = Math.round((p.y - m.p0.y) * 20) / 20;
        m.g.setAttribute('transform', 'translate(' + m.dx + ' ' + m.dy + ')');
      } else if (m.tipo === 'arrastre' && m.g) {
        // pantalla X = plano Y ; pantalla Y = ancho − plano X (la pared izquierda va abajo).
        // Se acomoda a la cuadrícula de 10 cm.
        var ny = snap(m.y0 + (p.x - m.p0.x));
        var nx = snap(m.x0 - (p.y - m.p0.y));
        m.dx = ny - m.y0; m.dy = nx - m.x0;
        m.g.setAttribute('transform', 'translate(' + m.dx + ' ' + (-m.dy) + ')');
        m.g.classList.add('pd-arrastrando');
      }
    }

    function up(e) {
      var habia = st.punteros.has(e.pointerId);
      st.punteros.delete(e.pointerId);
      try { svg.releasePointerCapture(e.pointerId); } catch (_) { }
      var m = st.modo;
      if (!habia || !m) return;
      if (m.tipo === 'pinza') {
        if (st.punteros.size === 0) st.modo = null;
        else st.modo = null; // con un dedo que queda no seguimos moviendo (evita saltos)
        return;
      }
      st.modo = null;
      if (e.type === 'pointercancel') { cancelarArrastre(m); return; }
      if (!m.movio) {
        // 2026-11-30: también el punto tocado (en metros de pantalla), para "llevar" productos al piso de una calle
        st.ref.invokeMethodAsync('PuntoTocado', (m.id != null && !isNaN(m.id)) ? m.id : 0, m.p0 ? m.p0.x : 0, m.p0 ? m.p0.y : 0);
        return;
      }
      if (m.tipo === 'etiqueta' && m.g) {
        var gl = m.g;
        if (m.dx === 0 && m.dy === 0) { gl.removeAttribute('transform'); return; }
        st.ref.invokeMethodAsync('EtiquetaMovida', m.id, m.dx, m.dy)
          .then(function () { gl.removeAttribute('transform'); }, function () { gl.removeAttribute('transform'); });
        return;
      }
      if (m.tipo === 'arrastre' && m.g) {
        var g = m.g;
        var nx = snap(m.x0 + m.dy), ny = snap(m.y0 + m.dx);
        if (nx === m.x0 && ny === m.y0) { limpiar(g); return; }
        st.ref.invokeMethodAsync('ElementoMovido', m.id, nx, ny)
          .then(function () { limpiar(g); }, function () { limpiar(g); });
      }
    }

    function limpiar(g) { g.removeAttribute('transform'); g.classList.remove('pd-arrastrando'); }
    function cancelarArrastre(m) {
      m = m || st.modo;
      if (m && m.tipo === 'arrastre' && m.g) limpiar(m.g);
      if (m && m.tipo === 'etiqueta' && m.g) m.g.removeAttribute('transform');
    }

    // 2026-12-26: la ruedita SOLA baja la página (antes el plano se la quedaba y no se llegaba al panel del rack)
    function wheel(e) {
      if (!e.ctrlKey && !e.metaKey) return;
      e.preventDefault();
      var p = aSvg(svg, e.clientX, e.clientY);
      zoomEn(svg, e.deltaY < 0 ? 1.15 : 1 / 1.15, p.x, p.y);
    }

    st.handlers = { pointerdown: down, pointermove: move, pointerup: up, pointercancel: up, wheel: wheel };
    svg.addEventListener('pointerdown', down);
    svg.addEventListener('pointermove', move);
    svg.addEventListener('pointerup', up);
    svg.addEventListener('pointercancel', up);
    svg.addEventListener('wheel', wheel, { passive: false });
  }

  function setEditar(svg, on) {
    var st = estados.get(svg);
    if (st) st.editar = !!on;
  }

  // Encuadra el rectángulo (en coordenadas de PANTALLA del SVG) respetando la forma del recuadro,
  // así el zoom alrededor del mouse no se corre.
  function encuadrar(svg, x, y, w, h) {
    if (!svg) return;
    var r = svg.getBoundingClientRect();
    var asp = (r.width > 0 && r.height > 0) ? r.width / r.height : (w / h);
    var nw = w, nh = h;
    if (w / h > asp) nh = w / asp; else nw = h * asp;
    setVb(svg, { x: x - (nw - w) / 2, y: y - (nh - h) / 2, w: nw, h: nh });
  }

  function zoom(svg, factor) {
    if (!svg) return;
    var v = vb(svg);
    zoomEn(svg, factor, v.x + v.w / 2, v.y + v.h / 2);
  }

  // Centro de lo que se ve: [Y de pantalla, X de pantalla] (la página lo pasa a metros del plano).
  function centro(svg) {
    var v = vb(svg);
    return [snap(v.y + v.h / 2), snap(v.x + v.w / 2)];
  }

  function dispose(svg) {
    var st = svg && estados.get(svg);
    if (!st) return;
    Object.keys(st.handlers).forEach(function (k) { svg.removeEventListener(k, st.handlers[k]); });
    if (st.obs) st.obs.disconnect();
    if (st.onResize) window.removeEventListener('resize', st.onResize);
    estados.delete(svg);
  }

  return { init: init, setEditar: setEditar, encuadrar: encuadrar, zoom: zoom, centro: centro, dispose: dispose, fijos: fijos };
})();
