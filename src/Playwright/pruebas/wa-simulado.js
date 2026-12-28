// WhatsApp Web de mentira: misma estructura que usa grupo.js (lista, buscador, charla que carga de a
// pedazos al subir, separadores de dia, fotos blob:, boton de reaccionar que aparece al pasar el mouse).
const GRUPO = 'Gastos. Importe y M.Dpago';

async function armarPagina(page) {
  await page.setContent(`<style>
    body{margin:0;display:flex;height:800px;font:14px Arial} #side{width:400px} #main{flex:1;display:flex;flex-direction:column}
    #sc{flex:1;overflow-y:auto} .fila{display:flex;padding:6px 60px} .yo{justify-content:flex-end} .bur{position:relative;background:#eee;padding:6px;max-width:380px}
    .re{position:absolute;right:-34px;top:4px;display:none} .yo .re{right:auto;left:-34px} .fila:hover .re{display:block} .sep{text-align:center}
    #pop{position:fixed;left:500px;top:300px;background:#fff;border:1px solid}</style>
    <div id="side"><div contenteditable="true" role="textbox" id="bus" style="height:24px;border:1px solid"></div><div id="pane-side"></div></div>
    <div id="main"></div><div id="flota"></div>`);
  await page.evaluate(async (GRUPO) => {
    window.reacciones = {}; window.mensajesEscritos = 0;
    const foto = async (t) => { const c = document.createElement('canvas'); c.width = 600; c.height = 800; const x = c.getContext('2d'); x.fillStyle = '#fdf6e3'; x.fillRect(0, 0, 600, 800); x.fillStyle = '#222'; x.font = '44px Arial'; x.fillText(t, 50, 120); return URL.createObjectURL(await new Promise((r) => c.toBlob(r, 'image/jpeg'))); };
    const hace = (d, h, m) => { const n = new Date(); return new Date(n.getFullYear(), n.getMonth(), n.getDate() - d, h, m); };
    const H = (d) => `${(d.getHours() % 12) || 12}:${String(d.getMinutes()).padStart(2, '0')} ${d.getHours() < 12 ? 'a' : 'p'}. m.`;
    const F = (d) => `${d.getDate()}/${d.getMonth() + 1}/${d.getFullYear()}`;
    const M = [];
    for (let i = 1; i <= 39; i++) M.push({ id: 'A' + String(i).padStart(3, '0'), d: hace(40 - i > 12 ? 20 : 3, 8, i), a: i % 2 ? 'Miguel' : 'German', t: 'charla ' + i });
    M.push({ id: 'A040', d: hace(2, 14, 44), a: 'Leandro', f: await foto('TICKET CARTUJANO') });
    M.push({ id: 'A041', d: hace(2, 14, 45), a: 'Leandro', t: 'Gas cartujano 900.000 (50 k especial)', seguido: 1 });
    M.push({ id: 'A042', d: hace(1, 13, 13), a: 'Miguel Palanica Transpoiting', t: '20000 supermercado' });
    M.push({ id: 'A043', d: hace(1, 13, 23), a: 'Gabriel Frikaf Personal', t: 'Gas 279.200 abedul parte cash', cita: '20000 supermercado' });
    M.push({ id: 'A044', d: hace(1, 13, 30), yo: 1, a: 'Frikaf', t: 'GAS LOGISTICA $545190' });
    M.push({ id: 'A045', d: hace(0, 0, 1), yo: 1, a: 'Frikaf', t: 'Gas mascardi 1.123.760' });
    M.push({ id: 'A046', d: hace(0, 0, 2), yo: 1, a: 'Frikaf', bajar: await foto('REMITO MASCARDI') });
    M.push({ id: 'A047', d: hace(0, 0, 3), a: 'German', bajar: 'nunca' });
    M.push({ id: 'A048', d: hace(0, 0, 4), a: 'German', pdf: 'Factura 123.pdf' });
    M.push({ id: 'A049', d: hace(0, 0, 5), yo: 1, a: 'Frikaf', t: 'Gas mascardi 144960' });
    M.push({ id: 'A050', d: hace(0, 0, 6), a: 'German', t: 'Cuelgue moreno 6134' });
    M.push({ id: 'A051', d: hace(0, 0, 7), a: 'Miguel Palanica Transpoiting', t: '35000 hamburguesas' });
    M.push({ id: 'A052', d: hace(0, 0, 8), yo: 1, a: 'Frikaf', t: 'dlk 2.368.000' });
    M.push({ id: 'A053', d: hace(0, 0, 9), yo: 1, a: 'Frikaf', t: 'ya lo retiro' });
    const sep = (d) => { const dias = Math.round((hace(0, 0, 0) - new Date(d.getFullYear(), d.getMonth(), d.getDate())) / 864e5); return dias === 0 ? 'Hoy' : dias === 1 ? 'Ayer' : dias < 7 ? ['domingo', 'lunes', 'martes', 'miércoles', 'jueves', 'viernes', 'sábado'][d.getDay()] : F(d); };
    const borrosa = 'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==';
    let desde = M.length - 14;
    const pintar = () => {
      let h = '', ult = '';
      M.slice(desde).forEach((m) => {
        const s = sep(m.d); if (s !== ult) { h += `<div class="sep"><span>${s}</span></div>`; ult = s; }
        const pre = `[${H(m.d)}, ${F(m.d)}] ${m.a}: `;
        h += `<div data-id="${m.id}"><div class="fila ${m.yo ? 'yo' : ''}"><div class="bur">`
          + (!m.yo && !m.seguido ? `<div><span dir="auto">${m.a}</span></div>` : '')
          + (m.t ? `<div class="copyable-text" data-pre-plain-text="${pre}">${m.cita ? `<div><span class="selectable-text">${m.cita}</span></div>` : ''}<span class="selectable-text"><span>${m.t}</span></span></div>` : '')
          + (m.f ? `<img src="${m.f}" width="200" height="210">` : '')
          + (m.bajar ? `<img src="${borrosa}" width="200" height="210"><button data-baja="${m.id}"><span data-icon="media-download">v</span></button>` : '')
          + (m.pdf ? `<span title="Descargar &quot;${m.pdf}&quot;">${m.pdf}</span>` : '')
          + `<span>${H(m.d)}</span><button class="re" aria-label="Reaccionar" data-r="${m.id}">:)</button>`
          + (reacciones[m.id] ? `<button aria-label="reacción ${reacciones[m.id]}. Ver reacciones"><img alt="${reacciones[m.id]}"></button>` : '')
          + '</div></div></div>';
      });
      document.querySelector('#filas').innerHTML = h;
    };
    const abrir = (n) => {
      document.querySelector('#main').innerHTML = `<header><span dir="auto" title="${n}">${n}</span><span title="Gabriel, German, Leandro, Miguel, Tú">Gabriel, German</span></header><div id="sc"><div id="filas"></div></div><footer><div contenteditable="true"></div></footer>`;
      if (n !== GRUPO) return;
      pintar(); const sc = document.querySelector('#sc'); sc.scrollTop = 1e6;
      let cargando = false;
      sc.addEventListener('scroll', () => { if (sc.scrollTop < 30 && desde > 0 && !cargando) { cargando = true; setTimeout(() => { const a = sc.scrollHeight; desde = Math.max(0, desde - 10); pintar(); sc.scrollTop = sc.scrollHeight - a; cargando = false; }, 300); } });
      document.querySelector('footer div').addEventListener('input', () => window.mensajesEscritos++);
    };
    const lista = (q) => { document.querySelector('#pane-side').innerHTML = (q ? [GRUPO, 'Gaston Medical'] : ['GASTOS LINEA FIJA', 'Cartujano']).filter((n) => !q || n.toLowerCase().includes(q.toLowerCase())).map((n) => `<div role="listitem"><span title="${n}">${n}</span></div>`).join(''); };
    lista('');
    document.querySelector('#bus').addEventListener('input', (e) => setTimeout(() => lista(e.target.textContent.trim()), 200));
    const flota = document.querySelector('#flota'); let para = null;
    document.addEventListener('click', (e) => {
      const c = e.target.closest('#pane-side [title]'); if (c) return abrir(c.title);
      const d = e.target.closest('[data-baja]'); if (d) { const m = M.find((x) => x.id === d.dataset.baja); if (m.bajar !== 'nunca') setTimeout(() => { m.f = m.bajar; m.bajar = null; pintar(); }, 500); return; }
      const r = e.target.closest('[data-r]'); if (r) { para = r.dataset.r; flota.innerHTML = '<div id="pop"><button aria-label="👍">👍</button><button aria-label="Más reacciones"><span data-icon="plus">+</span></button></div>'; return; }
      if (e.target.closest('[aria-label="Más reacciones"]')) { flota.innerHTML = '<div id="pop"><input type="text"><div id="res"></div></div>'; flota.querySelector('input').addEventListener('input', (ev) => { document.querySelector('#res').innerHTML = ev.target.value === 'check' ? '<span data-emoji="✅">✅</span>' : ev.target.value === 'cruz' ? '<span data-emoji="❌">❌</span>' : ev.target.value === 'reloj de arena' ? '<span data-emoji="⏳">⏳</span>' : ev.target.value === 'dinero' ? '<span data-emoji="🤑">🤑</span><span data-emoji="💸">💸</span><span data-emoji="💰">💰</span>' : ''; }); return; }
      const em = e.target.closest('[data-emoji]'); if (em) { const v = em.dataset.emoji; if (reacciones[para] === v) delete reacciones[para]; else reacciones[para] = v; flota.innerHTML = ''; pintar(); }
    });
  }, GRUPO);
}
module.exports = { armarPagina, GRUPO };
