// 16/12/2026 — GASTOS DEL GRUPO. Lee un grupo de WhatsApp Web (texto, quien, cuando y fotos) y
// reacciona a mensajes puntuales. Lo usa Gastos.com → "Del grupo". NUNCA escribe mensajes.
//
// Recibe la `page` por parametro (no toca el estado de index.js) para poder probarlo contra una
// pagina simulada: ver pruebas/grupo.test.js.
//
// WhatsApp cambia sus nombres internos seguido, por eso todo va con varios intentos, y SIEMPRE se
// confirma por el titulo de la charla que estamos en el grupo pedido antes de leer o reaccionar.

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const norm = (s) => String(s || '').normalize('NFD').replace(/[̀-ͯ]/g, '')
  .replace(/[‎‏‪-‮]/g, '').replace(/\s+/g, ' ').trim().toLowerCase();

class ErrorGrupo extends Error {
  constructor(status, message) { super(message); this.status = status; }
}

// Titulo de la charla abierta: alguno de los textos del encabezado es EXACTAMENTE el nombre.
async function estaAbierto(page, nombre) {
  const textos = await page.evaluate(() => {
    const h = document.querySelector('#main header');
    if (!h) return [];
    return Array.from(h.querySelectorAll('span')).flatMap((s) => [s.getAttribute('title') || '', s.textContent || '']);
  }).catch(() => []);
  return textos.some((t) => norm(t) === norm(nombre));
}

async function clickEnLista(page, nombre) {
  const idx = await page.evaluate(() =>
    Array.from(document.querySelectorAll('#pane-side span[title]')).map((s) => s.getAttribute('title') || '')
  ).catch(() => []);
  // Si hay dos charlas con el mismo nombre no se adivina cual es.
  const iguales = idx.map((t, i) => [t, i]).filter(([t]) => norm(t) === norm(nombre));
  if (iguales.length > 1) throw new ErrorGrupo(409, `Hay ${iguales.length} charlas que se llaman "${nombre}": cambiale el nombre a una`);
  if (iguales.length === 0) return false;
  await page.locator('#pane-side span[title]').nth(iguales[0][1]).click({ timeout: 10000 });
  return true;
}

async function buscador(page) {
  for (const sel of ['#side div[contenteditable="true"]', '#side input[type="text"]', '#side input', '#side [role="textbox"]']) {
    const l = page.locator(sel).first();
    if (await l.count().catch(() => 0)) return l;
  }
  return null;
}

async function escribirEnBuscador(page, texto) {
  const b = await buscador(page);
  if (!b) return false;
  await b.click({ timeout: 8000 });
  await page.keyboard.press('Control+A');
  await page.keyboard.press('Backspace');
  if (texto) await page.keyboard.insertText(texto);
  return true;
}

// Aprieta la pastilla "Todos" de arriba de la lista de chats. Nunca toca nada adentro de la charla.
async function verTodos(page) {
  const h = await page.evaluateHandle(() => {
    const lista = Array.from(document.querySelectorAll('button, [role="tab"], [role="button"]'))
      .filter((b) => !b.closest('#main') && !b.closest('#pane-side') && b.offsetParent !== null);
    return lista.find((b) => b.id === 'all-filter') || lista.find((b) => /^(todos|all)$/i.test((b.textContent || '').trim())) || null;
  }).catch(() => null);
  const el = h && h.asElement();
  if (!el) return false;
  return el.click({ timeout: 5000 }).then(() => true, () => false);
}

async function abrirGrupo(page, nombre, { latido = () => {}, cerrarCarteles = async () => {} } = {}) {
  await cerrarCarteles(page);
  if (await estaAbierto(page, nombre)) return;
  const esperar = async (ms) => {
    const fin = Date.now() + ms;
    while (Date.now() < fin) { if (await estaAbierto(page, nombre)) return true; await sleep(300); }
    return false;
  };
  if (await clickEnLista(page, nombre) && await esperar(10000)) return;
  latido();
  // 17/12/2026: con un filtro o etiqueta puesta (ej. "VER OSMAR") la lista y el buscador solo muestran esos chats.
  if (await verTodos(page)) { await sleep(1200); if (await clickEnLista(page, nombre) && await esperar(10000)) return; }
  // No esta a la vista: se busca por nombre y despues se limpia el buscador.
  let encontrado = false;
  if (await escribirEnBuscador(page, nombre)) {
    try {
      const fin = Date.now() + 10000;
      while (!encontrado && Date.now() < fin) { await sleep(700); encontrado = await clickEnLista(page, nombre); }
      if (encontrado) encontrado = await esperar(10000);
    } finally { await escribirEnBuscador(page, '').catch(() => {}); }
  }
  if (!encontrado || !await estaAbierto(page, nombre)) {
    throw new ErrorGrupo(404, `No encontré el grupo "${nombre}" en WhatsApp Web. Revisá que el nombre esté igual que en WhatsApp`);
  }
}

// Lo que hay dibujado ahora, en orden. WhatsApp solo dibuja un pedazo de la charla: se va juntando.
// Las fechas se convierten ACA porque WhatsApp muestra la hora del reloj del navegador del robot.
function leerPantalla() {
  const main = document.querySelector('#main');
  if (!main) return [];
  const limpio = (s) => (s || '').replace(/[‎‏]/g, '').replace(/[  ]/g, ' ').trim();
  const RE_HORA = /^(\d{1,2}):(\d{2})(?::\d{2})?\s*([ap])?\.?\s*m?\.?$/i;
  const hora = (s) => {
    const m = limpio(s).match(RE_HORA);
    if (!m) return null;
    let h = +m[1];
    if (m[3]) { h = h % 12; if (m[3].toLowerCase() === 'p') h += 12; }
    return [h, +m[2]];
  };
  // Orden de las fechas del celu que lee: si alguna tiene un numero mayor a 12 se sabe cual es el mes.
  let ordenFechas = null;
  for (const x of main.querySelectorAll('[data-pre-plain-text]')) {
    const f = limpio(x.getAttribute('data-pre-plain-text')).match(/,\s*(\d{1,2})\/(\d{1,2})\/\d{2,4}\]/);
    if (!f) continue;
    if (+f[1] > 12) { ordenFechas = 'dm'; break; }
    if (+f[2] > 12) { ordenFechas = 'md'; break; }
  }
  const DIAS = ['domingo', 'lunes', 'martes', 'miercoles', 'jueves', 'viernes', 'sabado'];
  const MESES = ['enero', 'febrero', 'marzo', 'abril', 'mayo', 'junio', 'julio', 'agosto', 'septiembre', 'octubre', 'noviembre', 'diciembre'];
  const dia = (s) => {
    const t = limpio(s).toLowerCase().normalize('NFD').replace(/[̀-ͯ]/g, '');
    const h = new Date(); const base = new Date(h.getFullYear(), h.getMonth(), h.getDate());
    const menos = (n) => new Date(base.getFullYear(), base.getMonth(), base.getDate() - n);
    if (t === 'hoy' || t === 'today') return base;
    if (t === 'ayer' || t === 'yesterday') return menos(1);
    const d = DIAS.indexOf(t);
    if (d >= 0) return menos(((base.getDay() - d + 7) % 7) || 7);
    let m = t.match(/^(\d{1,2})\/(\d{1,2})\/(\d{2,4})$/);
    if (m) {
      // Un celu en castellano pone dia/mes; uno en ingles, mes/dia. Se usa el orden que se vio en la charla.
      const y = +m[3] < 100 ? 2000 + +m[3] : +m[3];
      const dm = new Date(y, +m[2] - 1, +m[1]), md = new Date(y, +m[1] - 1, +m[2]);
      const ok = (x, a, b) => x.getMonth() === b - 1 && x.getDate() === a;
      const vDm = ok(dm, +m[1], +m[2]), vMd = ok(md, +m[2], +m[1]);
      if (vDm && !vMd) return dm;
      if (vMd && !vDm) return md;
      if (!vDm) return null;
      if (ordenFechas === 'dm') return dm;
      if (ordenFechas === 'md') return md;
      // Sin pista: la que no queda en el futuro y esta mas cerca de hoy.
      const fut = (x) => x > base;
      if (fut(dm) !== fut(md)) return fut(dm) ? md : dm;
      return Math.abs(base - dm) <= Math.abs(base - md) ? dm : md;
    }
    m = t.match(/^(\d{1,2}) de ([a-z]+)(?: de (\d{4}))?$/);
    if (m && MESES.includes(m[2])) return new Date(m[3] ? +m[3] : base.getFullYear(), MESES.indexOf(m[2]), +m[1]);
    return null;
  };
  const armar = (d, h) => new Date(d.getFullYear(), d.getMonth(), d.getDate(), h[0], h[1]);

  const items = [];
  let separador = null;
  for (const el of main.querySelectorAll('*')) {
    if (!el.hasAttribute('data-id')) {
      // Separador de dia ("lunes", "Ayer", "Hoy"): texto suelto que no es parte de un mensaje.
      if (el.children.length === 0 && !el.closest('header, footer, .copyable-text, [data-pre-plain-text]')) {
        const d = (el.textContent || '').length < 30 ? dia(el.textContent) : null;
        if (d) separador = d;
      }
      continue;
    }
    if (el.parentElement && el.parentElement.closest('[data-id]') && main.contains(el.parentElement.closest('[data-id]'))) continue;
    const id = el.getAttribute('data-id');
    const pre = el.querySelector('[data-pre-plain-text]');
    const fotos = Array.from(el.querySelectorAll('img')).filter((i) => {
      const r = i.getBoundingClientRect();
      return /^(blob:|data:image)/.test(i.src) && r.width >= 100 && r.height >= 70;
    });
    const porBajar = !!el.querySelector('[data-icon*="media-download"], [data-testid*="media-download"], [data-icon="download"]');
    const esVideo = !!el.querySelector('video, [data-icon*="video"], [data-icon="media-play"]');
    const doc = Array.from(el.querySelectorAll('span, [title]')).map((s) => limpio(s.getAttribute('title') || s.textContent))
      .map((t) => (t.match(/[^\n"“”]{1,150}\.(pdf|xlsx?|docx?)\b/i) || [])[0]).find(Boolean) || '';

    let cuando = null, autor = '', texto = '';
    if (pre) {
      const m = limpio(pre.getAttribute('data-pre-plain-text')).match(/^\[([^,\]]+),\s*([^\]]+)\]\s*(.*?):\s*$/);
      if (m) {
        const d = dia(m[2]), h = hora(m[1]);
        if (d && h) cuando = armar(d, h);
        autor = limpio(m[3]);
      }
      // Si respondio a otro mensaje, el citado viene primero: vale el ULTIMO texto.
      const sels = Array.from(pre.querySelectorAll('.selectable-text, [data-testid="selectable-text"]'))
        .filter((x) => !x.parentElement.closest('.selectable-text, [data-testid="selectable-text"]'));
      texto = limpio(sels.length ? sels[sels.length - 1].innerText : pre.innerText);
    }
    const lineas = (el.innerText || '').split('\n').map(limpio).filter(Boolean);
    if (!cuando) {
      const h = Array.from(el.querySelectorAll('*')).filter((x) => x.children.length === 0).map((x) => hora(x.textContent)).filter(Boolean).pop();
      if (h && separador) cuando = armar(separador, h);
      else if (h) cuando = { hora: h };   // el dia se completa despues con el mensaje vecino
    }
    const aria = Array.from(el.querySelectorAll('[aria-label]')).map((x) => limpio(x.getAttribute('aria-label')))
      .find((t) => t.length > 1 && t.length < 80 && t.endsWith(':'));
    if (!autor && aria) autor = aria.slice(0, -1).trim();

    // De que lado esta la burbuja: las nuestras van a la derecha.
    let mio = String(id).startsWith('true_') || el.classList.contains('message-out') || !!el.querySelector('.message-out');
    const ref = fotos[0] || el.querySelector('.copyable-text');
    if (ref) {
      const a = el.getBoundingClientRect(), b = ref.getBoundingClientRect();
      if (b.width < a.width - 2) mio = (b.left - a.left) > (a.right - b.right);
    }
    if (/^(tu|you|vos)$/i.test(autor.normalize('NFD').replace(/[̀-ͯ]/g, ''))) { mio = true; autor = ''; }
    // En una foto sin texto, el nombre (si esta) es el primer renglon.
    if (!autor && !mio && !pre && lineas.length > 1 && !hora(lineas[0]) && lineas[0].length < 80) autor = lineas[0];

    if (!texto && fotos.length === 0 && !porBajar && !doc) continue;
    items.push({
      id, texto, autor, mio,
      cuando: cuando instanceof Date ? cuando.toISOString() : null,
      horaSuelta: cuando && !(cuando instanceof Date) ? cuando.hora : null,
      fotos: fotos.length, porBajar, esVideo, doc,
    });
  }
  return items;
}

const porId = (page, id) => page.locator(`#main [data-id=${JSON.stringify(String(id))}]`).first();

// Baja las fotos de UN mensaje, como base64. Tres intentos: archivo original, copia por canvas y,
// si WhatsApp no deja ninguno, una captura de la foto como se ve.
async function bajarFotos(page, id, porBajar) {
  const fila = porId(page, id);
  await fila.scrollIntoViewIfNeeded({ timeout: 5000 }).catch(() => {});
  if (porBajar) {
    const b = fila.locator('[data-icon*="media-download"], [data-testid*="media-download"], [data-icon="download"]').first();
    await b.click({ timeout: 4000 }).catch(() => {});
  }
  // Mientras baja, WhatsApp muestra una version borrosa (data:image...): se espera la buena (blob:).
  const fin = Date.now() + (porBajar ? 12000 : 6000);
  let cant = 0;
  while (Date.now() < fin) {
    cant = await fila.evaluate((el) => {
      const gr = Array.from(el.querySelectorAll('img')).filter((i) => { const r = i.getBoundingClientRect(); return r.width >= 100 && r.height >= 70; });
      const listas = gr.filter((i) => i.src.startsWith('blob:') && i.complete && i.naturalWidth > 0);
      const faltan = gr.some((i) => !listas.includes(i)) && listas.length === 0;
      return faltan ? 0 : listas.length;
    }).catch(() => 0);
    if (cant > 0) break;
    await sleep(400);
  }
  if (!cant) return [];
  const datos = await fila.evaluate(async (el) => {
    const imgs = Array.from(el.querySelectorAll('img')).filter((i) => {
      const r = i.getBoundingClientRect(); return i.src.startsWith('blob:') && r.width >= 100 && r.height >= 70;
    });
    const vistos = new Set(), out = [];
    for (const i of imgs) {
      if (vistos.has(i.src)) continue;
      vistos.add(i.src);
      let url = null;
      try {
        const b = await (await fetch(i.src)).blob();
        if (b.size > 0 && b.size < 15 * 1024 * 1024) url = await new Promise((ok, no) => { const f = new FileReader(); f.onload = () => ok(f.result); f.onerror = no; f.readAsDataURL(b); });
      } catch {}
      if (!/^data:image\//.test(url || '')) {
        url = null;
        try {
          const c = document.createElement('canvas'); c.width = i.naturalWidth; c.height = i.naturalHeight;
          c.getContext('2d').drawImage(i, 0, 0); url = c.toDataURL('image/jpeg', 0.9);
        } catch {}
      }
      out.push(url);
    }
    return out;
  }).catch(() => []);
  const fotos = [];
  for (const d of datos) {
    const m = /^data:(image\/[a-z+.-]+);base64,(.+)$/i.exec(d || '');
    if (m) fotos.push({ mime: m[1].toLowerCase(), base64: m[2] });
  }
  if (fotos.length === 0) {
    const foto = await fila.locator('img[src^="blob:"]').first().screenshot({ type: 'jpeg', quality: 90, timeout: 5000 }).catch(() => null);
    if (foto) fotos.push({ mime: 'image/jpeg', base64: foto.toString('base64') });
  }
  return fotos;
}

// Sube por la charla. Devuelve false si ya no hay nada mas arriba.
async function subir(page) {
  const antes = await page.evaluate(() => (document.querySelector('#main [data-id]') || { getAttribute: () => '' }).getAttribute('data-id')).catch(() => '');
  for (let i = 0; i < 4; i++) {
    const movio = await page.evaluate(() => {
      let el = document.querySelector('#main [data-id]');
      while (el && el.id !== 'main') {
        if (el.scrollHeight > el.clientHeight + 20 && /(auto|scroll)/.test(getComputedStyle(el).overflowY)) {
          const t = el.scrollTop; el.scrollTop = Math.max(0, t - Math.round(el.clientHeight * 0.8)); return el.scrollTop !== t;
        }
        el = el.parentElement;
      }
      return false;
    }).catch(() => false);
    await sleep(movio ? 500 : 1200);
    const ahora = await page.evaluate(() => (document.querySelector('#main [data-id]') || { getAttribute: () => '' }).getAttribute('data-id')).catch(() => '');
    if (movio || ahora !== antes) return true;
  }
  return false;
}

// 17/12/2026: WhatsApp no tiene cargada toda la charla. Si quedo muy arriba (por ej. buscando un mensaje viejo),
// el final de lo cargado NO es el ultimo mensaje: hay que seguir bajando hasta que no aparezca nada mas nuevo.
async function irAlFinal(page) {
  let antes = '';
  for (let i = 0; i < 40; i++) {
    const r = await page.evaluate(() => {
      let el = document.querySelector('#main [data-id]');
      while (el && el.id !== 'main') {
        if (el.scrollHeight > el.clientHeight + 20 && /(auto|scroll)/.test(getComputedStyle(el).overflowY)) {
          el.scrollTop = el.scrollHeight;
          const filas = el.querySelectorAll('[data-id]');
          return `${el.scrollHeight}|${filas.length ? filas[filas.length - 1].getAttribute('data-id') : ''}`;
        }
        el = el.parentElement;
      }
      return 'sin';
    }).catch(() => 'sin');
    await sleep(i === 0 ? 600 : 800);
    if (r === 'sin' || r === antes) return;
    antes = r;
  }
}

/** Lee el grupo desde `desde` (Date). `conocidos`: ids ya leidos, no se les vuelve a bajar la foto. */
async function leerGrupo(page, { nombre, desde, conocidos = [], maxPantallas = 80, maxFotos = 80 }, op = {}) {
  const latido = op.latido || (() => {});
  await abrirGrupo(page, nombre, op);
  const fin = Date.now() + 20000;
  while (Date.now() < fin && !(await page.$('#main [data-id]').catch(() => null))) await sleep(400);
  await sleep(800);
  await irAlFinal(page);

  const sabidos = new Set(conocidos);
  let orden = [];                 // ids de mas viejo a mas nuevo
  const todo = new Map();
  let bajadas = 0, completo = false;
  for (let p = 0; p < maxPantallas; p++) {
    latido();
    const vista = await page.evaluate(leerPantalla);
    const nuevos = vista.filter((m) => !todo.has(m.id));
    // Cada pantalla se engancha con la anterior: lo que no estaba va antes del primero conocido.
    const corte = vista.findIndex((m) => todo.has(m.id));
    if (corte < 0) orden = [...vista.map((m) => m.id), ...orden];
    else {
      const ancla = orden.indexOf(vista[corte].id);
      orden = [...orden.slice(0, ancla), ...vista.slice(0, corte).map((m) => m.id), ...orden.slice(ancla)];
      for (const m of vista.slice(corte)) if (!todo.has(m.id) && !orden.includes(m.id)) orden.push(m.id);
    }
    for (const m of vista) {
      const v = todo.get(m.id);
      if (!v) todo.set(m.id, { ...m, archivos: [] });
      else if (!v.cuando && m.cuando) { v.cuando = m.cuando; v.horaSuelta = null; }
    }
    for (const m of nuevos) {
      if ((m.fotos === 0 && !m.porBajar) || m.esVideo || m.doc || sabidos.has(m.id)) continue;
      if (m.cuando && new Date(m.cuando) < desde) continue;
      const it = todo.get(m.id);
      if (bajadas >= maxFotos) { it.sinFoto = true; continue; }
      latido();
      it.archivos = await bajarFotos(page, m.id, m.porBajar);
      it.sinFoto = it.archivos.length === 0;
      bajadas++;
    }
    const primera = orden.map((id) => todo.get(id)).find((m) => m.cuando);
    if (primera && new Date(primera.cuando) < desde) { completo = true; break; }
    if (!await subir(page)) break;
  }
  await irAlFinal(page);
  if (!await estaAbierto(page, nombre)) throw new ErrorGrupo(409, 'Cambiaron de charla mientras se leía el grupo. Probá de nuevo');

  const lista = orden.map((id) => todo.get(id));
  // Foto sin dia a la vista: el dia del mensaje vecino.
  lista.forEach((m, i) => {
    if (m.cuando) return;
    const v = lista.slice(i + 1).find((x) => x.cuando) || lista.slice(0, i).reverse().find((x) => x.cuando);
    if (!v) return;
    // Sin hora legible vale la del vecino: es preferible a que el mensaje desaparezca de la lista.
    const d = new Date(v.cuando); if (m.horaSuelta) d.setHours(m.horaSuelta[0], m.horaSuelta[1], 0, 0);
    m.cuando = d.toISOString();
  });
  // WhatsApp pone el nombre solo en el primero de varios seguidos de la misma persona.
  let ultimo = '';
  for (const m of lista) {
    if (m.mio) { ultimo = ''; continue; }
    if (!m.autor) m.autor = ultimo; else ultimo = m.autor;
  }
  return {
    completo,
    mensajes: lista.filter((m) => m.cuando && new Date(m.cuando) >= desde).map((m) => ({
      id: m.id, texto: m.texto, autor: m.autor, mio: m.mio, cuando: m.cuando,
      documento: m.doc || null, esVideo: m.esVideo, sinFoto: !!m.sinFoto, fotos: m.archivos,
    })),
  };
}

const yaTiene = (fila, emoji) => fila.evaluate((el, e) => Array.from(el.querySelectorAll('button, [role="button"]'))
  .some((b) => (/reacci|reaction/i.test(b.getAttribute('aria-label') || ''))
    && ((b.getAttribute('aria-label') || '').includes(e) || Array.from(b.querySelectorAll('img')).some((i) => i.alt === e))), emoji).catch(() => false);

// Centro del "+" de la barrita de reacciones: mismo renglon que los emojis y un paso a la derecha del ultimo.
const lugarDelMas = (page) => page.evaluate(() => {
  const de = (e) => Array.from(document.querySelectorAll(`[data-emoji="${e}"], img[alt="${e}"], [aria-label="${e}"], [aria-label*="${e}"]`))
    .filter((x) => !x.closest('#side, #main footer, #main [data-id]')).map((x) => x.getBoundingClientRect()).filter((r) => r.width > 8 && r.width < 80);
  for (const u of de('🙏')) for (const t of de('😢')) {
    const paso = (u.x + u.width / 2) - (t.x + t.width / 2);
    if (Math.abs(u.y - t.y) > 6 || paso < 15 || paso > 90) continue;
    const x = u.x + u.width / 2 + paso, y = u.y + u.height / 2;
    const hay = document.elementFromPoint(x, y);
    if (hay && !hay.closest('#main [data-id], #main footer, #side')) return { x, y };
  }
  return null;
}).catch(() => null);

// Para el registro cuando falla: nombres de botones e iconos que flotan fuera de la charla. Sin textos de mensajes.
const queSeVe = (page) => page.evaluate(() => JSON.stringify(Array.from(document.querySelectorAll('button, [role="button"], [data-icon], [data-emoji], img[alt], input, [contenteditable="true"]'))
  .filter((x) => !x.closest('#side, #pane-side, #main, header') && x.getBoundingClientRect().width > 0).slice(0, 40)
  .map((x) => [x.tagName, x.getAttribute('role'), x.getAttribute('aria-label'), x.dataset.icon, x.dataset.emoji, x.getAttribute('alt')].map((v) => (v || '').slice(0, 25)).join('|')))).catch(() => '');

// Reacciona a UN mensaje. Devuelve 'ok' | 'ya-estaba' | motivo de la falla.
// Que escribir en el buscador de emojis de WhatsApp para que aparezca cada uno (WhatsApp en castellano o en ingles).
const PALABRAS = { '💰': ['dinero', 'bolsa', 'money'], '✅': ['marca', 'check', 'verificacion'], '💻': ['computadora', 'laptop', 'portátil'],
  '❌': ['cruz', 'equis', 'cross'], '⏳': ['reloj de arena', 'arena', 'hourglass'] };   // pedidos de Osmar: 💻 cargado (21/12), ❌ no se puede y ⏳ después (28/12)

async function reaccionarUno(page, id, emoji) {
  const fila = porId(page, id);
  for (let i = 0; i < 60 && !(await fila.count()); i++) if (!await subir(page)) break;
  if (!await fila.count()) return 'no se encontró el mensaje';
  await fila.scrollIntoViewIfNeeded({ timeout: 5000 }).catch(() => {});
  // Importante: tocar dos veces el mismo emoji lo SACA.
  if (await yaTiene(fila, emoji)) return 'ya-estaba';
  const burbuja = fila.locator('.copyable-text, img[src^="blob:"]').first();
  await ((await burbuja.count()) ? burbuja : fila).hover({ timeout: 5000 }).catch(() => {});
  await sleep(400);
  const boton = fila.locator('[aria-label="Reaccionar" i], [aria-label="React" i], [data-testid="reaction-entry-point"], [data-icon^="react"]').first();
  if (!await boton.count()) return 'no apareció el botón de reaccionar';
  await boton.click({ timeout: 5000 });
  await sleep(600);
  const FUERA = ':not(#main *):not(#side *)';   // la ventanita de emojis flota fuera de la charla
  const buscarEmoji = async () => {
    for (const s of [`[data-emoji="${emoji}"]${FUERA}`, `[aria-label="${emoji}"]${FUERA}`, `img[alt="${emoji}"]${FUERA}`]) {
      const l = page.locator(s).first();
      if (await l.count() && await l.isVisible()) return l;
    }
    return null;
  };
  let e = await buscarEmoji();
  if (!e) {
    const mas = page.locator('[aria-label*="más reacciones" i], [aria-label*="more reactions" i], [data-icon="plus"], [data-icon^="plus-"]').locator(`visible=true`);
    for (let i = 0; i < await mas.count() && !e; i++) {
      const dentro = await mas.nth(i).evaluate((x) => !!x.closest('#main footer, #side, header')).catch(() => true);
      if (dentro) continue;
      await mas.nth(i).click({ timeout: 4000 }).catch(() => {});
      await sleep(700);
      e = await buscarEmoji();
      const campo = page.locator(`input${FUERA}, [contenteditable="true"]${FUERA}`).locator('visible=true').first();
      for (const palabra of PALABRAS[emoji] || []) {
        if (e || !await campo.count()) break;
        await campo.fill(palabra).catch(() => {});
        await sleep(900);
        e = await buscarEmoji();
      }
    }
  }
  // 17/12/2026: en WhatsApp real el "+" no tiene ninguno de esos nombres: es lo que esta a la derecha del 🙏.
  let vio = '';
  if (!e) {
    const punto = await lugarDelMas(page);
    if (punto) {
      await page.mouse.click(punto.x, punto.y);
      await sleep(900);
      e = await buscarEmoji();
      const campo = page.locator(`input${FUERA}, [contenteditable="true"]${FUERA}`).locator('visible=true').first();
      for (const palabra of PALABRAS[emoji] || []) {
        if (e || !await campo.count()) break;
        await campo.fill(palabra).catch(() => {});
        await sleep(900);
        e = await buscarEmoji();
      }
    }
    if (!e) vio = `${punto ? 'con +' : 'sin +'} ${await queSeVe(page)}`;
  }
  if (!e) console.warn('[wa] grupo: menu de emojis no reconocido:', vio);
  if (!e) { await page.keyboard.press('Escape').catch(() => {}); return `no apareció el ${emoji} en la lista de emojis`; }
  await e.click({ timeout: 5000 });
  for (let i = 0; i < 10; i++) { await sleep(400); if (await yaTiene(fila, emoji)) return 'ok'; }
  return 'se tocó el emoji pero no se vio la reacción';
}

async function reaccionarGrupo(page, { nombre, ids, emoji = '💰' }, op = {}) {
  const latido = op.latido || (() => {});
  await abrirGrupo(page, nombre, op);
  await sleep(800);
  const res = [];
  for (let i = 0; i < ids.length; i++) {
    latido();
    if (!await estaAbierto(page, nombre)) throw new ErrorGrupo(409, 'Cambiaron de charla mientras se reaccionaba');
    await irAlFinal(page);
    let r;
    try { r = await reaccionarUno(page, ids[i], emoji); } catch (err) { r = (err.message || 'error').split('\n')[0]; await page.keyboard.press('Escape').catch(() => {}); }
    res.push({ id: ids[i], ok: r === 'ok' || r === 'ya-estaba', detalle: r });
    // Una por vez, con pausa despareja: nada de ráfagas.
    if (i < ids.length - 1) await sleep(op.pausa ? op.pausa() : 3000 + Math.random() * 4000);
  }
  await irAlFinal(page);
  return res;
}

module.exports = { leerGrupo, reaccionarGrupo, ErrorGrupo };
