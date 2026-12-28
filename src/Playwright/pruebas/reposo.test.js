// 28/12/2026 — Prueba de que WhatsApp Web se cierra solo sin uso y se vuelve a abrir al usarlo.
// Usa una pagina de mentira: no toca ninguna cuenta ni sale a internet. Dentro del contenedor:
//   WA_REPOSO_MIN=0.1 PORT=3999 node pruebas/reposo.test.js     (con /data vacio, NUNCA el de verdad)
const fs = require('fs');
const path = require('path');
const { chromium } = require('playwright');
const DIR = '/data/whatsapp-session';
if (fs.existsSync(path.join(DIR, 'perfil-chrome'))) { console.error('Hay un perfil real en /data: no corro'); process.exit(2); }
fs.mkdirSync(DIR, { recursive: true });
fs.writeFileSync(path.join(DIR, 'storage-state.json'), '{}');

let modo = 'chats', aperturas = 0;
const html = () => modo === 'qr' ? '<div data-ref="x"><canvas aria-label="Scan this QR code" width=200 height=200></canvas></div>'
  : `<div id=cargando>Cargando</div><script>setTimeout(()=>{document.body.innerHTML='<div id="side"><div id="pane-side">chats</div></div><div id="main"><footer><div contenteditable="true" data-tab="10"></div></footer></div>'},7000)</script>`;
const original = chromium.launchPersistentContext.bind(chromium);
chromium.launchPersistentContext = async (...a) => {
  aperturas++;
  const c = await original(...a);
  await c.route('**/*', (r) => r.fulfill({ contentType: 'text/html', body: `<html><body>${html()}</body></html>` }));
  return c;
};
require('../index.js');

const B = `http://localhost:${process.env.PORT}`;
const dormir = (ms) => new Promise((r) => setTimeout(r, ms));
const estado = async () => (await fetch(B + '/whatsapp/status')).json();
const pedir = async (ruta, body) => { const r = await fetch(B + ruta, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) }); return { s: r.status, t: (await r.text()).slice(0, 160) }; };
let mal = 0;
const ver = (ok, que, dato) => { if (!ok) mal++; console.log(`${ok ? 'BIEN' : 'MAL '} ${que}${dato === undefined ? '' : ' -> ' + JSON.stringify(dato)}`); };
async function hasta(cond, seg) { for (let i = 0; i < seg; i++) { const e = await estado(); if (cond(e)) return e; await dormir(1000); } return estado(); }

(async () => {
  await dormir(1500);
  let e = await hasta((x) => x.linked, 30);
  ver(e.linked && !e.enReposo, 'arranca y queda vinculado', e.linked);
  e = await hasta((x) => x.enReposo, 40);
  ver(e.enReposo && e.linked, 'sin uso se cierra y sigue figurando vinculado', { reposo: e.enReposo, linked: e.linked });
  const antes = aperturas; await estado(); await dormir(1000);
  ver(aperturas === antes, 'preguntar el estado no lo despierta');

  const envio = pedir('/whatsapp/send-bulk', { recipients: [{ phone: '5491100000000' }], message: 'prueba' });
  await dormir(3500);
  e = await estado();
  ver(e.linked && !e.enReposo, 'mientras carga no dice desvinculado', e.linked);
  const r = await envio;
  ver(r.s === 200 && aperturas === antes + 1, 'un envio lo abre solo y espera a que cargue', r);

  await hasta((x) => x.enReposo, 40);
  modo = 'qr';
  const c = await pedir('/whatsapp/vivo/preparar', { fileBase64: 'eA==', fileName: 'x.pdf' });
  ver(c.s === 409, 'si pide QR lo avisa', c);
  await estado(); e = await estado();
  ver(!e.linked, 'con QR figura desvinculado', e.linked);
  await dormir(24000); e = await estado();
  const q = await fetch(B + '/whatsapp/qr');
  ver(!e.linked && !e.enReposo && q.status === 404, 'con QR y sin uso tambien se cierra', { linked: e.linked, qr: q.status });
  console.log(mal ? `FALLARON ${mal}` : 'TODO BIEN');
  process.exit(mal ? 1 : 0);
})().catch((err) => { console.error(err); process.exit(1); });
