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
  assert.deepStrictEqual(await page.evaluate(() => window.reacciones), { A041: '✅', A040: '✅' });
  assert.strictEqual(await page.evaluate(() => window.mensajesEscritos), 0);
  await b.close();
  console.log('TODO BIEN');
})().catch((e) => { console.error(e); process.exit(1); });
