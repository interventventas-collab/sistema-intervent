// Prueba de grupo.js contra un WhatsApp Web SIMULADO (no toca ninguna cuenta). Correr dentro del
// contenedor de desarrollo, desde /app:  node pruebas/grupo.test.js
const assert = require('assert');
const { chromium } = require('playwright');
const { leerGrupo, reaccionarGrupo } = require('../grupo');
const { armarPagina, GRUPO } = require('./wa-simulado');

(async () => {
  const b = await chromium.launch();
  const page = await b.newPage({ viewport: { width: 1280, height: 800 } });
  page.on('pageerror', (e) => console.log('pageerror', e.message));
  await armarPagina(page);
  const desde = new Date(Date.now() - 5 * 86400000);
  const r = await leerGrupo(page, { nombre: GRUPO, desde });
  for (const m of r.mensajes) console.log(m.id, '|', m.cuando, '|', m.mio ? 'YO' : m.autor, '|', m.texto, '| fotos', m.fotos.length, m.documento || '', m.sinFoto ? 'SIN FOTO' : '');
  const por = (id) => r.mensajes.find((m) => m.id === id);
  assert.deepStrictEqual(r.mensajes.map((m) => m.id), r.mensajes.map((m) => m.id).slice().sort(), 'orden');
  assert(r.completo, 'llego hasta la fecha pedida');
  assert(!por('A001'), 'lo viejo no viene');
  assert.strictEqual(por('A040').fotos.length, 1); assert.strictEqual(por('A040').autor, 'Leandro');
  assert.strictEqual(por('A041').texto, 'Gas cartujano 900.000 (50 k especial)');
  assert.strictEqual(por('A041').autor, 'Leandro');
  assert.strictEqual(new Date(por('A040').cuando).getDate(), new Date(por('A041').cuando).getDate(), 'foto con el dia del texto');
  assert.strictEqual(por('A043').texto, 'Gas 279.200 abedul parte cash', 'respuesta: vale el texto, no el citado');
  assert(por('A044').mio && !por('A043').mio);
  assert.strictEqual(por('A046').fotos.length, 1, 'foto que habia que bajar');
  assert(por('A047').sinFoto, 'foto que no baja se avisa');
  assert.strictEqual(por('A048').documento, 'Factura 123.pdf');
  const r2 = await leerGrupo(page, { nombre: GRUPO, desde, conocidos: ['A040'] });
  assert.strictEqual(r2.mensajes.find((m) => m.id === 'A040').fotos.length, 0, 'no baja dos veces');
  await assert.rejects(leerGrupo(page, { nombre: 'Grupo que no existe', desde }), /No encontré/);
  const pausa = () => 50;
  let x = await reaccionarGrupo(page, { nombre: GRUPO, ids: ['A041', 'A040', 'NOESTA'] }, { pausa });
  console.log(x);
  assert.deepStrictEqual(x.map((y) => y.ok), [true, true, false]);
  x = await reaccionarGrupo(page, { nombre: GRUPO, ids: ['A041'] }, { pausa });
  assert.strictEqual(x[0].detalle, 'ya-estaba', 'no saca la reaccion al repetir');
  assert.deepStrictEqual(await page.evaluate(() => window.reacciones), { A041: '💰', A040: '💰' });
  // Con otro emoji tambien anda, y pisa al anterior.
  x = await reaccionarGrupo(page, { nombre: GRUPO, ids: ['A040'], emoji: '✅' }, { pausa });
  assert.strictEqual(x[0].detalle, 'ok');
  assert.strictEqual(await page.evaluate(() => window.reacciones.A040), '✅');
  // ❌ y ⏳ de los pedidos de Osmar: uno pisa al otro.
  for (const emoji of ['❌', '⏳']) {
    x = await reaccionarGrupo(page, { nombre: GRUPO, ids: ['A040'], emoji }, { pausa });
    assert.strictEqual(x[0].detalle, 'ok', 'pone ' + emoji);
    assert.strictEqual(await page.evaluate(() => window.reacciones.A040), emoji);
  }
  // Como en WhatsApp real: si la charla quedo muy arriba, lo nuevo no esta cargado hasta que se baja.
  await page.evaluate(() => {
    const sc = document.querySelector('#sc'), todas = Array.from(document.querySelectorAll('#filas > div'));
    const nuevas = todas.slice(-6); nuevas.forEach((n) => n.remove()); sc.scrollTop = 0;
    sc.addEventListener('scroll', function f() { if (sc.scrollTop + sc.clientHeight >= sc.scrollHeight - 5 && nuevas.length) { setTimeout(() => nuevas.splice(0, 2).forEach((n) => document.querySelector('#filas').append(n)), 300); } });
  });
  x = await reaccionarGrupo(page, { nombre: GRUPO, ids: ['A052'] }, { pausa });
  assert.strictEqual(x[0].detalle, 'ok', 'baja hasta lo ultimo aunque no este cargado');
  // Como en WhatsApp real: barrita de emojis con un "+" sin nombre.
  await page.evaluate(() => {
    const f = document.querySelector('#flota');
    document.addEventListener('click', (ev) => {
      if (!ev.target.closest('[data-r]')) return;
      f.innerHTML = '<div id="pop" style="display:flex">' + ['👍', '😢', '🙏'].map((x) => `<button style="width:34px;padding:0"><img alt="${x}" width="20" height="20"></button>`).join('') + '<div id="sinnombre" style="width:34px">+</div></div>';
      document.querySelector('#sinnombre').onclick = (z) => { z.stopPropagation(); f.innerHTML = '<div id="pop"><button aria-label="Más reacciones" id="truco">+</button></div>'; document.querySelector('#truco').click(); };
    });
  });
  x = await reaccionarGrupo(page, { nombre: GRUPO, ids: ['A044'] }, { pausa });
  assert.strictEqual(x[0].detalle, 'ok', 'encuentra el + aunque no tenga nombre');
  assert.strictEqual(await page.evaluate(() => window.mensajesEscritos), 0);
  // Con un filtro puesto (etiqueta "VER OSMAR"): ni la lista ni el buscador muestran el grupo hasta tocar "Todos".
  const p2 = await b.newPage({ viewport: { width: 1280, height: 800 } });
  await armarPagina(p2);
  await p2.evaluate(() => {
    const fila = document.createElement('div'); fila.innerHTML = '<button>Todos</button><button>VER OSMAR</button>';
    document.querySelector('#bus').after(fila); window.filtro = true;
    const tapar = () => { if (window.filtro) document.querySelectorAll('#pane-side [title]').forEach((e) => e.closest('[role=listitem]').remove()); };
    tapar(); new MutationObserver(tapar).observe(document.querySelector('#pane-side'), { childList: true });
    fila.firstChild.onclick = () => { window.filtro = false; };
  });
  const r3 = await leerGrupo(p2, { nombre: GRUPO, desde });
  assert.strictEqual(r3.mensajes.length, r.mensajes.length, 'lee igual con un filtro puesto');
  assert.strictEqual(await p2.evaluate(() => window.filtro), false);
  await b.close();
  console.log('TODO BIEN');
})().catch((e) => { console.error(e); process.exit(1); });
