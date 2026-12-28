// WhatsApp Web automation service (single-session) via Playwright
// Expone un API HTTP minimalista para que la API .NET pueda: vincular, obtener QR,
// chequear estado, desvincular y enviar mensajes.

const express = require('express');
const fs = require('fs');
const path = require('path');
const { chromium } = require('playwright');
const AdmZip = require('adm-zip');
const { leerGrupo, reaccionarGrupo } = require('./grupo');

const PORT = parseInt(process.env.PORT || '3001', 10);
const DATA_DIR = '/data/whatsapp-session';
const STORAGE_STATE_PATH = path.join(DATA_DIR, 'storage-state.json');
// 2026-08-29: carpeta del PERFIL de Chrome. Ver el comentario largo en launchContext:
// storage-state.json solo guarda cookies + localStorage, y las llaves de WhatsApp viven en
// IndexedDB, que ahi NO entra. Por eso la sesion se perdia en cada reinicio del container.
const PROFILE_DIR = path.join(DATA_DIR, 'perfil-chrome');

if (!fs.existsSync(DATA_DIR)) {
  fs.mkdirSync(DATA_DIR, { recursive: true });
}

const app = express();
// Aumentamos el limite a 15 MB para que entren PDFs en base64 (comprobantes con QR + logos).
// 15 MB en JSON ≈ 11 MB en bytes reales (base64 = 4/3 del binario).
app.use(express.json({ limit: '15mb' }));

// 28/12/2026 — cada pedido que usa WhatsApp Web cuenta como 'uso'. Preguntar el estado no cuenta
// (las pantallas lo hacen solas cada minuto), y los grupos tampoco si los lee el otro celu.
const RUTAS_QUE_NO_USAN = new Set(['/whatsapp/status', '/whatsapp/check-linked', '/whatsapp/qr']);
app.use(async (req, res, next) => {
  if (!req.path.startsWith('/whatsapp/') || RUTAS_QUE_NO_USAN.has(req.path)) return next();
  if (req.path.startsWith('/whatsapp/grupo/') && celuActivo()) return next();
  state.usos++;
  state.ultimoUso = Date.now();
  res.on('close', () => { state.usos--; state.ultimoUso = Date.now(); });
  if (state.cerrando) await state.cerrando.catch(() => {});
  next();
});

// --- Estado en memoria (single-session) ---
const state = {
  browser: null,
  context: null,
  page: null,
  linked: false,
  isLinking: false,
  linkingTimeout: null,
  linkingCheckInterval: null,
  lastInfo: null,
  // 2026-06-23: contador de fallos consecutivos del detector "estas linked".
  // Si llega a 2 con el heartbeat -> declaramos desconectado.
  consecutiveLinkedFails: 0,
  lastHeartbeatAt: null,
  lastDisconnectedAt: null,
  // 28/12/2026 — REPOSO: WhatsApp Web se cierra solo si nadie lo usa (ver 'Reposo' mas abajo).
  dormido: false,          // cerrado a proposito, con la cuenta vinculada
  despertandoHasta: 0,     // recien reabierto: mientras cargan los chats no es 'desvinculado'
  cerrando: null,          // promesa del cierre en curso
  usos: 0,                 // pedidos en curso que usan WhatsApp Web
  ultimoUso: Date.now(),
};

// --- Utilidades ---
function normalizePhone(phone) {
  return String(phone || '').replace(/\D/g, '');
}

function sleep(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

function randomDelay(minMs, maxMs) {
  const delta = maxMs - minMs;
  return sleep(minMs + Math.floor(Math.random() * delta));
}

async function closeBrowserSafely() {
  try {
    if (state.page) await state.page.close().catch(() => {});
  } catch {}
  try {
    if (state.context) await state.context.close().catch(() => {});
  } catch {}
  try {
    if (state.browser) await state.browser.close().catch(() => {});
  } catch {}
  state.page = null;
  state.context = null;
  state.browser = null;
}

function stopLinkingPolling() {
  if (state.linkingCheckInterval) {
    clearInterval(state.linkingCheckInterval);
    state.linkingCheckInterval = null;
  }
  if (state.linkingTimeout) {
    clearTimeout(state.linkingTimeout);
    state.linkingTimeout = null;
  }
  state.isLinking = false;
}

async function saveStorageState() {
  try {
    if (!state.context) return;
    const stateObj = await state.context.storageState();
    fs.writeFileSync(STORAGE_STATE_PATH, JSON.stringify(stateObj));
    console.log('[wa] storage-state guardado');
  } catch (err) {
    console.error('[wa] error guardando storage state:', err.message);
  }
}

// 2026-08-29 — POR QUE LA SESION SE PERDIA EN CADA REINICIO.
// Antes: chromium.launch() + newContext({ storageState }). storageState() de Playwright guarda
// SOLO cookies + localStorage. Las llaves con las que WhatsApp reconoce el dispositivo vinculado
// viven en IndexedDB, que ahi NO entra. Al reiniciar restauraba media llave, WhatsApp no la
// reconocia y el log decia "storage-state invalido, cerrando" -> a escanear el QR de nuevo.
// Como el container se recrea en cada publicacion, la linea se caia todo el tiempo.
//
// Ahora: launchPersistentContext(PROFILE_DIR). Chrome guarda su PERFIL ENTERO en esa carpeta
// (IndexedDB incluido) y la carpeta vive en el volume, asi que sobrevive reinicios y rebuilds.
//
// storage-state.json se sigue escribiendo, pero YA NO ES la sesion: queda como MARCA de
// "hay una cuenta vinculada". Varios endpoints preguntan por ese archivo para decidir si
// intentan restaurar o responden "WhatsApp no esta vinculado"; se deja para no tocarlos.
async function launchContext(useStorageState) {
  if (!fs.existsSync(PROFILE_DIR)) fs.mkdirSync(PROFILE_DIR, { recursive: true });
  const context = await chromium.launchPersistentContext(PROFILE_DIR, {
    headless: true,
    args: [
      '--no-sandbox',
      '--disable-dev-shm-usage',
      '--disable-blink-features=AutomationControlled',
    ],
    userAgent:
      'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36',
    viewport: { width: 1280, height: 800 },
  });
  const page = context.pages()[0] || (await context.newPage());
  // En un contexto persistente no hay objeto browser aparte: cerrando el context se cierra todo.
  return { browser: null, context, page };
}

// Borra el perfil de Chrome = olvidar la cuenta vinculada. OJO: el navegador tiene que estar
// CERRADO antes de llamar a esto, si no Chrome reescribe los archivos que acabamos de borrar.
function borrarPerfilChrome() {
  try {
    if (fs.existsSync(PROFILE_DIR)) fs.rmSync(PROFILE_DIR, { recursive: true, force: true });
    console.log('[wa] perfil de Chrome borrado (cuenta olvidada)');
  } catch (err) {
    console.error('[wa] no se pudo borrar el perfil:', err.message);
  }
}

async function isLinkedOnPage(page) {
  // Estrategia robusta multi-fallback porque WhatsApp Web cambia selectores muy seguido.
  // 1) Selectores históricos
  // 2) Cualquier indicio de la app abierta (lista de chats, footer compose, header)
  // 3) Fallback negativo: si hay <canvas> visible del QR, NO está linkeado
  try {
    const positives = [
      '#pane-side',
      '[role="grid"]',
      '#side',
      'div[aria-label="Lista de chats"]',
      'div[aria-label="Chat list"]',
      '[data-testid="chat-list"]',
      'header[data-testid="chatlist-header"]',
      'footer div[contenteditable="true"]',
      'div[data-testid="conversation-panel-wrapper"]'
    ];
    for (const sel of positives) {
      const el = await page.$(sel).catch(() => null);
      if (el) return true;
    }
    // Fallback negativo: si hay un canvas QR visible, no está linkeado
    const qrCanvas = await page.$('canvas[aria-label*="QR" i], canvas[aria-label*="código" i], div[data-ref] canvas').catch(() => null);
    if (qrCanvas) return false;

    // Último fallback: evaluar el DOM y buscar palabras que indiquen sesión activa
    const looksLikeApp = await page.evaluate(() => {
      // Si vemos "Mensaje nuevo", "Nuevo chat" o el ícono de search es señal de sesión activa
      const txt = (document.body.innerText || '').slice(0, 4000);
      // 2026-11-29: la pantalla de "Ingresa el numero de telefono" dice "Tus mensajes personales
      // estan cifrados" y se colaba como vinculada. Cualquier pantalla de inicio de sesion = NO.
      return /mensaje|chat|conversaci/i.test(txt)
        && !/escan(é|e)alo|escanea el código|iniciar sesi(ó|o)n|ingresa el n(ú|u)mero|log in|scan to/i.test(txt);
    }).catch(() => false);
    if (looksLikeApp) return true;
  } catch {}
  return false;
}

// 2026-08-29 — LA CAUSA REAL de que no se pudiera abrir ningun chat ni adjuntar nada.
// WhatsApp Web muestra carteles ("What's new on WhatsApp Web", avisos de novedades) que TAPAN
// la aplicacion entera. El robot no los cerraba nunca, asi que:
//   - LEER la lista seguia andando (leer el DOM atraviesa el cartel), por eso parecia medio sano;
//   - CLICKEAR cualquier cosa no, porque el cartel se come el click. De ahi el 504 al abrir un
//     chat y el "subtree intercepts pointer events" al adjuntar, que reintentaba 60 veces.
// WhatsApp saca carteles nuevos seguido, asi que esto hay que correrlo antes de cada click, no
// una sola vez al arrancar.
async function cerrarCartelesBloqueantes(page) {
  let cerrados = 0;
  for (let i = 0; i < 3; i++) {   // pueden venir encadenados
    const cerro = await page.evaluate(() => {
      const TEXTOS = /^(continuar|continue|ok|aceptar|entendido|got it|listo|empezar|start|no gracias|not now|ahora no|omitir|skip|mas tarde|later)$/i;
      const dialogos = Array.from(document.querySelectorAll(
        'div[role="dialog"], [data-animate-modal-body], [data-testid="popup-contents"]'
      ));
      for (const d of dialogos) {
        if (d.getClientRects().length === 0) continue;   // no esta visible
        const botones = Array.from(d.querySelectorAll('button, div[role="button"], [role="button"]'));
        const b = botones.find((x) => TEXTOS.test((x.innerText || '').trim()));
        if (b) { b.click(); return true; }
        const x = d.querySelector('[aria-label="Close"], [aria-label="Cerrar"], [data-icon="x"], [data-icon="close"]');
        if (x) { (x.closest('button, [role="button"]') || x).click(); return true; }
      }
      return false;
    }).catch(() => false);
    if (!cerro) break;
    cerrados++;
    await sleep(600);
  }
  if (cerrados > 0) console.log(`[wa] cerre ${cerrados} cartel(es) de WhatsApp que tapaban la pantalla`);
  return cerrados;
}

async function startSession({ useStorageState }) {
  const dormia = useStorageState && state.dormido;
  await closeBrowserSafely();
  const { browser, context, page } = await launchContext(useStorageState);
  state.dormido = false;
  state.despertandoHasta = dormia ? Date.now() + 90000 : 0;
  state.ultimoUso = Date.now();
  state.browser = browser;
  state.context = context;
  state.page = page;

  await page.goto('https://web.whatsapp.com', {
    waitUntil: 'domcontentloaded',
    timeout: 60000,
  });
  await sleep(1500);
  await cerrarCartelesBloqueantes(page);
  return page;
}

async function ensureSessionAlive() {
  if (!state.page || state.page.isClosed()) return false;
  try {
    return await isLinkedOnPage(state.page);
  } catch {
    return false;
  }
}

// ---------- Reposo (28/12/2026) ----------
// Pedido del dueño: WhatsApp Web gastaba ~2 GB abierto todo el dia y hay dias que ni se mira. Se abre
// solo cuando alguien lo usa (ventana en vivo o un envio) y se cierra a los 10 minutos sin uso. La
// cuenta queda guardada en el perfil de Chrome: no pide QR al volver.
const REPOSO_MS = (Number(process.env.WA_REPOSO_MIN) || 10) * 60 * 1000;
const paginaAbierta = () => !!(state.page && !state.page.isClosed());

async function hayQrALaVista() {
  if (!paginaAbierta()) return false;
  const q = await state.page.$('canvas[aria-label*="QR" i], canvas[aria-label*="Scan" i], canvas[aria-label*="Escane" i], div[data-ref] canvas').catch(() => null);
  return !!q && await q.isVisible().catch(() => false);
}

// Lo que hay que contestar cuando preguntan si esta vinculado: en reposo SI lo esta, y mientras
// vuelven a cargar los chats tambien (salvo que aparezca el QR).
async function vinculadoAhora() {
  if (!paginaAbierta()) return state.dormido && !state.isLinking;
  if (await isLinkedOnPage(state.page).catch(() => false)) { state.despertandoHasta = 0; return true; }
  return Date.now() < state.despertandoHasta && !await hayQrALaVista();
}

// Recien abierto: con muchos chats tarda. Espera hasta que carguen, o corta si aparece el QR.
async function esperarVinculado(ms = 60000) {
  const hasta = Date.now() + ms;
  let qr = 0;
  while (Date.now() < hasta && paginaAbierta()) {
    if (waBusy) waBusyAt = Date.now();
    if (await isLinkedOnPage(state.page).catch(() => false)) { state.linked = true; state.despertandoHasta = 0; return true; }
    qr = await hayQrALaVista() ? qr + 1 : 0;
    if (qr >= 3) return false;
    await sleep(1000);
  }
  return false;
}

async function reposoVigilar() {
  if (vivo.clientes.size > 0 || state.usos > 0 || waBusy || state.isLinking || vivo.abriendo) {
    state.ultimoUso = Date.now();
    return;
  }
  if (!paginaAbierta() || state.cerrando || Date.now() - state.ultimoUso < REPOSO_MS) return;
  if (!acquireWaLock('reposo')) return;
  state.cerrando = (async () => {
    const vinculado = await isLinkedOnPage(state.page).catch(() => false);
    if (state.usos > 0 || vivo.clientes.size > 0) return;   // justo lo pidieron
    state.dormido = vinculado;
    state.linked = vinculado;
    state.consecutiveLinkedFails = 0;
    await closeBrowserSafely();
    console.log(`[wa] reposo: cierro WhatsApp Web por falta de uso (${vinculado ? 'sigue vinculado' : 'sin vincular'})`);
  })();
  try { await state.cerrando; } catch (err) { console.warn('[wa] reposo:', err.message); }
  finally { state.cerrando = null; releaseWaLock(); }
}
setInterval(reposoVigilar, 15000);

// ---------- Endpoints ----------

// POST /whatsapp/link - Inicia el flujo de vinculación (QR)
app.post('/whatsapp/link', async (req, res) => {
  try {
    if (state.isLinking) {
      return res.json({ ok: true, isLinking: true, info: 'Ya en progreso' });
    }

    stopLinkingPolling();
    state.linked = false;
    state.dormido = false;
    state.isLinking = true;
    state.lastInfo = 'Abriendo WhatsApp Web...';

    // Siempre empezar desde cero para mostrar QR.
    // 2026-08-29: con perfil persistente NO alcanza con borrar storage-state.json — Chrome
    // restauraria la cuenta anterior desde el perfil y no apareceria ningun QR. Hay que cerrar
    // el navegador y borrar el perfil, en ese orden (con Chrome vivo, reescribe lo borrado).
    if (fs.existsSync(STORAGE_STATE_PATH)) {
      try { fs.unlinkSync(STORAGE_STATE_PATH); } catch {}
    }
    await closeBrowserSafely();
    borrarPerfilChrome();

    await startSession({ useStorageState: false });

    // Responder inmediato, seguir polling en background
    res.json({ ok: true });

    // Polling en background esperando que aparezcan chats (usuario escaneó QR)
    const startedAt = Date.now();
    const TIMEOUT_MS = 2 * 60 * 1000; // 2 minutos

    state.linkingCheckInterval = setInterval(async () => {
      try {
        if (!state.page || state.page.isClosed()) {
          stopLinkingPolling();
          return;
        }
        const linked = await isLinkedOnPage(state.page);
        if (linked) {
          state.linked = true;
          state.lastInfo = 'Vinculado';
          stopLinkingPolling();
          await saveStorageState();
          console.log('[wa] cuenta vinculada correctamente');
        } else if (Date.now() - startedAt > TIMEOUT_MS) {
          console.log('[wa] timeout esperando vinculación');
          stopLinkingPolling();
          state.lastInfo = 'Timeout esperando escaneo';
          await closeBrowserSafely();
        }
      } catch (err) {
        console.error('[wa] error en polling de linking:', err.message);
      }
    }, 2000);
  } catch (err) {
    console.error('[wa] error en /link:', err);
    state.isLinking = false;
    if (!res.headersSent) {
      res.status(500).json({ ok: false, error: err.message });
    }
  }
});

// GET /whatsapp/qr - Screenshot del QR actual
app.get('/whatsapp/qr', async (req, res) => {
  try {
    if (!state.page || state.page.isClosed()) {
      return res.status(404).send('No hay sesión activa');
    }

    // Intentar localizar el contenedor del QR
    let target = null;
    try {
      target = await state.page.waitForSelector('canvas[aria-label*="Scan"], canvas[aria-label*="Escanear"], div[data-ref]', {
        timeout: 5000,
        state: 'visible',
      });
    } catch {}

    let buffer;
    if (target) {
      buffer = await target.screenshot({ type: 'png' });
    } else {
      buffer = await state.page.screenshot({ type: 'png', fullPage: false });
    }

    res.set('Content-Type', 'image/png');
    res.set('Cache-Control', 'no-cache, no-store, must-revalidate');
    res.set('Pragma', 'no-cache');
    res.set('Expires', '0');
    res.send(buffer);
  } catch (err) {
    console.error('[wa] error en /qr:', err.message);
    res.status(500).send('Error obteniendo QR');
  }
});

// GET /whatsapp/status
// 2026-06-23 — Antes el codigo "mentia" diciendo linked=true cuando el detector real decia no
// (mantenia el flag previo "por las dudas"). Eso causaba que la integracion apareciera conectada
// horas despues de haberse caido, sin que nadie se entere. Ahora: si el detector dice no,
// reportamos no. Toleramos UN unico fallo transitorio antes de declarar desconectado.
app.get('/whatsapp/status', async (req, res) => {
  try {
    let linked = false;
    if (!paginaAbierta()) {
      linked = await vinculadoAhora();
    } else {
      const liveCheck = await vinculadoAhora().catch(() => null);
      if (liveCheck === true) {
        linked = true;
        state.consecutiveLinkedFails = 0;
      } else {
        // Fallo o false. Si ya estabamos linked, toleramos 1 fallo antes de marcar como desconectado.
        state.consecutiveLinkedFails = (state.consecutiveLinkedFails || 0) + 1;
        if (state.linked && state.consecutiveLinkedFails < 2 && !state.isLinking) {
          // Glitch transitorio: el detector fallo una vez, pero la pagina sigue abierta.
          linked = true;
        } else {
          linked = false;
        }
      }
    }
    if (state.linked && !linked) {
      console.log(`[wa] status: linked -> desconectado (fails=${state.consecutiveLinkedFails})`);
      state.lastDisconnectedAt = new Date().toISOString();
    }
    state.linked = linked;
    res.json({
      linked,
      isLinking: state.isLinking,
      info: state.lastInfo,
      lastHeartbeatAt: state.lastHeartbeatAt || null,
      lastDisconnectedAt: state.lastDisconnectedAt || null,
      enReposo: state.dormido && !paginaAbierta(),
      // 2026-08-31: "hay una cuenta escaneada guardada en el disco", que NO es lo mismo que
      // "la sesion esta viva en este momento". Al reiniciar el container el navegador todavia
      // no abrio, asi que linked da false por unos segundos aunque la cuenta siga vinculada.
      // El menu del sistema usa ESTE dato para decidir si muestra la pantalla: si usara
      // linked, la entrada aparecería y desaparecería sola en cada reinicio.
      hayCuenta: fs.existsSync(PROFILE_DIR) && fs.existsSync(STORAGE_STATE_PATH),
    });
  } catch (err) {
    res.status(500).json({ error: err.message });
  }
});

// GET /whatsapp/check-linked - version ligera para polling
app.get('/whatsapp/check-linked', async (req, res) => {
  try {
    const linked = await vinculadoAhora().catch(() => false);
    state.linked = linked;
    if (!linked) state.consecutiveLinkedFails = (state.consecutiveLinkedFails || 0) + 1;
    else state.consecutiveLinkedFails = 0;
    res.json({ linked });
  } catch {
    res.json({ linked: false });
  }
});

// 2026-06-23 — Heartbeat real cada 90s. Independiente del polling del frontend.
// Si la sesion se cayo (cliente WhatsApp cerro, otro celu se logueo, sesion expirada),
// nos enteramos aunque nadie tenga la pantalla de Integraciones abierta.
const HEARTBEAT_INTERVAL_MS = 90000;
async function whatsappHeartbeat() {
  try {
    if (!paginaAbierta()) {
      if (state.linked && !state.dormido) {
        console.log('[wa] heartbeat: pagina cerrada -> marcando desconectado');
        state.linked = false;
        state.lastDisconnectedAt = new Date().toISOString();
      }
      state.lastHeartbeatAt = new Date().toISOString();
      return;
    }
    const ok = await vinculadoAhora().catch(() => false);
    if (ok) {
      if (!state.linked) console.log('[wa] heartbeat: reconectado');
      state.linked = true;
      state.consecutiveLinkedFails = 0;
    } else {
      state.consecutiveLinkedFails = (state.consecutiveLinkedFails || 0) + 1;
      if (state.linked && state.consecutiveLinkedFails >= 2) {
        console.log(`[wa] heartbeat: ${state.consecutiveLinkedFails} fallas seguidas -> desconectado`);
        state.linked = false;
        state.lastDisconnectedAt = new Date().toISOString();
      }
    }
    state.lastHeartbeatAt = new Date().toISOString();
  } catch (err) {
    console.warn('[wa] heartbeat error:', err.message);
  }
}
setInterval(whatsappHeartbeat, HEARTBEAT_INTERVAL_MS);

// POST /whatsapp/unlink - Cierra browser y borra sesión
app.post('/whatsapp/unlink', async (req, res) => {
  try {
    stopLinkingPolling();
    await closeBrowserSafely();
    state.linked = false;
    state.dormido = false;
    state.lastInfo = null;
    if (fs.existsSync(STORAGE_STATE_PATH)) {
      try { fs.unlinkSync(STORAGE_STATE_PATH); } catch {}
    }
    // 2026-08-29: la sesion real vive en el perfil de Chrome, asi que desvincular es borrarlo.
    // (closeBrowserSafely ya corrio arriba, el navegador esta cerrado.)
    borrarPerfilChrome();
    res.json({ ok: true });
  } catch (err) {
    res.status(500).json({ error: err.message });
  }
});

// POST /whatsapp/cancel-link - aborta el proceso de linking pero deja browser
app.post('/whatsapp/cancel-link', async (req, res) => {
  try {
    stopLinkingPolling();
    await closeBrowserSafely();
    state.linked = false;
    state.dormido = false;
    state.lastInfo = 'Linking cancelado';
    res.json({ ok: true });
  } catch (err) {
    res.status(500).json({ error: err.message });
  }
});

// POST /whatsapp/send-bulk - Body: { recipients: [{phone, name, message?}], message: string }
app.post('/whatsapp/send-bulk', async (req, res) => {
  // Esperar a que cualquier accion WA en curso termine (mutex global).
  const waitDeadline = Date.now() + 60000;
  while (waBusy && Date.now() < waitDeadline) {
    await sleep(250);
  }
  if (!acquireWaLock('send-bulk')) {
    return res.status(429).json({ error: 'busy', message: 'Otra operacion de WhatsApp en curso' });
  }
  try {
    const { recipients, message } = req.body || {};
    if (!Array.isArray(recipients) || recipients.length === 0) {
      releaseWaLock();
      return res.status(400).json({ error: 'recipients vacío' });
    }

    // Restaurar sesión desde storage si no hay browser
    if (!state.page || state.page.isClosed()) {
      if (!fs.existsSync(STORAGE_STATE_PATH)) {
        releaseWaLock();
        return res.status(400).json({ error: 'WhatsApp no esta vinculado' });
      }
      await startSession({ useStorageState: true });
      const linked = await esperarVinculado();
      if (!linked) {
        releaseWaLock();
        return res.status(400).json({ error: 'WhatsApp no esta vinculado' });
      }
      state.linked = true;
    }

    const results = [];
    for (let i = 0; i < recipients.length; i++) {
      const r = recipients[i] || {};
      const phone = normalizePhone(r.phone);
      const text = (r.message || message || '').toString();
      if (!phone || phone.length < 8) {
        results.push({ phone: r.phone, name: r.name, success: false, message: 'Numero invalido' });
        continue;
      }
      if (!text) {
        results.push({ phone: r.phone, name: r.name, success: false, message: 'Mensaje vacio' });
        continue;
      }

      if (i > 0) {
        await randomDelay(2000, 3000);
      }

      const result = await sendWhatsAppMessage(phone, text);
      results.push({ phone: r.phone, name: r.name, success: result.success, message: result.message });
    }

    // Persistir sesión a disco si al menos una operación fue OK. Idempotente.
    if (results.some(r => r.success)) {
      try { await saveStorageState(); } catch {}
    }

    releaseWaLock();
    res.json(results);
  } catch (err) {
    releaseWaLock();
    console.error('[wa] error en /send-bulk:', err);
    res.status(500).json({ error: err.message });
  }
});

// POST /whatsapp/send-with-pdf - Body: { phone, caption, pdfBase64, pdfFilename }
// Manda UN mensaje a UN destinatario con un PDF adjunto + caption opcional.
// Distinto de /send-bulk: este es uno solo (para envio sincrono desde la API),
// y soporta archivo adjunto. Las selecciones de WhatsApp Web son fragiles —
// si la UI de WhatsApp cambia y dejan de andar, ajustar los selectores aca.
app.post('/whatsapp/send-with-pdf', async (req, res) => {
  try {
    const { phone, caption, pdfBase64, pdfFilename } = req.body || {};
    const normalized = normalizePhone(phone);
    if (!normalized || normalized.length < 8) {
      return res.status(400).json({ error: 'Numero invalido' });
    }
    if (!pdfBase64) {
      return res.status(400).json({ error: 'pdfBase64 vacio' });
    }

    // Restaurar sesion si el browser no esta abierto.
    if (!state.page || state.page.isClosed()) {
      if (!fs.existsSync(STORAGE_STATE_PATH)) {
        return res.status(400).json({ error: 'WhatsApp no esta vinculado' });
      }
      await startSession({ useStorageState: true });
      const linked = await esperarVinculado();
      if (!linked) {
        return res.status(400).json({ error: 'WhatsApp no esta vinculado' });
      }
      state.linked = true;
    }

    const buffer = Buffer.from(pdfBase64, 'base64');
    const fname = pdfFilename || 'comprobante.pdf';
    const cap = (caption || '').toString();

    const result = await sendWhatsAppMessageWithFile(normalized, cap, buffer, fname);
    if (result.success) {
      return res.json({ success: true, message: result.message });
    } else {
      return res.status(500).json({ success: false, error: result.message });
    }
  } catch (err) {
    console.error('[wa] error en /send-with-pdf:', err);
    res.status(500).json({ error: err.message });
  }
});

// --- Logica de envio con archivo adjunto (PDF) ---
// Flujo: abre el chat, clickea el clip (Adjuntar), busca el input[type=file] que acepta
// documentos, hace setInputFiles, espera el preview, escribe la caption en el caption-box
// y manda. Selectores defensivos con multiples fallbacks porque WhatsApp Web cambia seguido.
// 2026-08-31: adjuntar un archivo al chat que YA ESTA ABIERTO en pantalla.
// Se separo de sendWhatsAppMessageWithFile para poder usarlo tambien desde la pantalla del
// sistema, donde no hay telefono a mano: la lista de la izquierda da NOMBRES, no numeros, y
// los grupos directamente no tienen numero.
//
// Devuelve { success, message, retryable }. retryable = true significa "todavia NO tocamos
// Enviar", y ahi el que llama puede reintentar tranquilo. Una vez apretado Enviar NUNCA es
// retryable: un reintento podria mandarle el mismo comprobante dos veces al cliente.
async function adjuntarEnChatAbierto(page, { caption, fileBuffer, fileName, mimeType, soloPreparar }) {
  const tipo = mimeType || 'application/octet-stream';

  // 1) Tocar el clip (Adjuntar). WhatsApp tiene varias variantes del selector.
  // Solo cuenta como clickeado si el click funciono de verdad: antes hacia .catch(() => {})
  // y seguia igual, creyendo que el menu estaba abierto cuando no lo estaba.
  const clipSelectors = [
    'div[title="Attach"]',
    'div[title="Adjuntar"]',
    'div[title="Anexar"]',
    'span[data-icon="clip"]',
    'span[data-icon="plus"]',
    'button[aria-label="Attach"]',
    'button[aria-label="Adjuntar"]',
  ];
  let clipClicked = false;
  for (const sel of clipSelectors) {
    try {
      const el = await page.$(sel);
      if (!el) continue;
      await el.click({ timeout: 8000 });
      clipClicked = true;
      break;
    } catch { /* tapado o se movio: probamos el siguiente selector */ }
  }
  if (!clipClicked) return { success: false, message: 'No se pudo tocar el boton Adjuntar', retryable: true };
  await sleep(800); // que se despliegue el menu

  // Diagnostico barato (2 lineas). Fue lo que destrabo todo esto: mostro que hoy existe UN
  // SOLO input de archivos y es el de fotos. Si WhatsApp vuelve a cambiar, el log lo canta.
  try {
    const diag = await page.evaluate(() => ({
      inputs: Array.from(document.querySelectorAll('input[type="file"]'))
        .map((i) => i.getAttribute('accept') || '(sin accept)'),
      menu: Array.from(document.querySelectorAll('[role="menuitem"], [role="menu"] li'))
        .map((m) => (m.innerText || '').trim()).filter(Boolean).slice(0, 10),
    }));
    console.log('[wa] adjuntar — inputs:', JSON.stringify(diag.inputs), '| menu:', JSON.stringify(diag.menu));
  } catch { /* el diagnostico nunca debe romper el envio */ }

  // 2) Marcar los cuadros de texto que YA existen: cuando abra la vista previa, el de la
  // caption sera el unico SIN marca. Antes se lo buscaba por descarte ("el que no esta en el
  // footer") y fallo, porque WhatsApp saco del footer al cuadro del chat y le escribiamos a el.
  // De paso se limpia texto colgado de un intento anterior: esto es un envio automatico, no
  // hay borradores de nadie que respetar.
  await page.evaluate(() => {
    const cajas = Array.from(document.querySelectorAll('div[contenteditable="true"]'));
    for (const c of cajas) {
      if (!c.closest('#side') && (c.innerText || '').trim()) {
        c.textContent = '';
        c.dispatchEvent(new InputEvent('input', { bubbles: true }));
      }
      c.setAttribute('data-wa-previo', '1');
    }
  }).catch(() => {});

  // 3) Elegir "Documento" y entregar el archivo.
  // El input de documentos NO EXISTE hasta que se toca esa opcion: el unico input presente
  // antes es accept="image/*", y empujarle un PDF ahi no hace absolutamente nada (WhatsApp lo
  // descarta en silencio, la vista previa no abre y el envio termina sin archivo).
  // Se manda TODO como documento a proposito, tambien las fotos: asi el archivo llega tal cual,
  // sin que WhatsApp lo recomprima. Un comprobante tiene que llegar legible.
  const marcoDocumento = await page.evaluate(() => {
    const ES_DOC = /^(documento|document)$/i;
    const cands = Array.from(document.querySelectorAll('[role="menuitem"], li, [role="button"], div, span'))
      .filter((el) => ES_DOC.test((el.innerText || '').trim()));
    if (cands.length === 0) return false;
    cands.sort((a, b) => (a.innerText || '').length - (b.innerText || '').length);
    const fila = cands[0].closest('[role="menuitem"], li, [role="button"]') || cands[0];
    fila.setAttribute('data-wa-doc', '1');
    return true;
  }).catch(() => false);
  if (!marcoDocumento) {
    return { success: false, message: 'No aparecio la opcion Documento en el menu del clip', retryable: true };
  }

  try {
    // Click con el MOUSE de Playwright: React ignora los clicks sinteticos de JS (misma
    // leccion que al abrir un chat desde la lista).
    const [chooser] = await Promise.all([
      page.waitForEvent('filechooser', { timeout: 15000 }),
      page.locator('[data-wa-doc="1"]').first().click({ timeout: 10000 }),
    ]);
    await chooser.setFiles({ name: fileName, mimeType: tipo, buffer: fileBuffer });
  } catch (err) {
    // Plan B: un input que acepte documentos. NUNCA el de image/*: se traga el archivo.
    const inputs = await page.$$('input[type="file"]');
    let docInput = null;
    for (const inp of inputs) {
      const accept = (await inp.getAttribute('accept')) || '';
      if (!accept || accept === '*' || accept === '*/*' ||
          accept.includes('pdf') || accept.includes('application')) {
        docInput = inp;
        break;
      }
    }
    if (!docInput) {
      return {
        success: false,
        message: 'No se pudo entregar el archivo: ' + ((err && err.message) || 'sin file chooser'),
        retryable: true,
      };
    }
    await docInput.setInputFiles({ name: fileName, mimeType: tipo, buffer: fileBuffer });
  }

  // 4) Esperar la ventanita de vista previa y ubicar SU cuadro de texto: el unico sin marca.
  const previewDeadline = Date.now() + 20000;
  let captionReady = false;
  while (Date.now() < previewDeadline) {
    captionReady = await page.evaluate(() => {
      const nueva = Array.from(document.querySelectorAll('div[contenteditable="true"]'))
        .find((el) => !el.hasAttribute('data-wa-previo'));
      if (!nueva) return false;
      nueva.focus();
      return document.activeElement === nueva;
    }).catch(() => false);
    if (captionReady) break;
    await sleep(500);
  }

  // 5) Escribir el texto que acompaña al archivo.
  // Primero VACIAR la caja: al adjuntar, WhatsApp arrastra a la caption lo que hubiera en el
  // cuadro del chat, y asi salio un envio con el texto de un intento anterior pegado adelante.
  if (captionReady) {
    await page.keyboard.press('Control+A');
    await page.keyboard.press('Backspace');
    await sleep(150);
  }
  if (caption && captionReady) {
    await page.keyboard.type(caption, { delay: 10 });
    await sleep(300);
  } else if (caption && !captionReady) {
    console.warn('[wa] adjuntar: no aparecio el cuadro de la ventanita; mando el archivo sin texto');
  }

  // 2026-11-29: WhatsApp EN VIVO. Con soloPreparar el robot deja la vista previa abierta y NO
  // aprieta Enviar: la persona lo ve en la ventana en vivo, retoca el texto si quiere y manda
  // ella. Asi nunca mas un "enviado" que no salio.
  if (soloPreparar) {
    if (!captionReady) {
      return { success: false, retryable: false, message: 'No se abrio la vista previa del archivo. Mira la ventana: si el archivo aparece, mandalo a mano.' };
    }
    console.log(`[wa] adjuntar: "${fileName}" listo para enviar (lo manda la persona)`);
    return { success: true, retryable: false, message: 'Listo para enviar' };
  }

  // 6) Apretar Enviar. Desde aca ya NO se puede reintentar.
  const sendSelectors = [
    'span[data-icon="send"]',
    'span[data-testid="send"]',
    'button[aria-label="Send"]',
    'button[aria-label="Enviar"]',
    'div[role="button"][aria-label="Send"]',
    'div[role="button"][aria-label="Enviar"]',
  ];
  let sendClicked = false;
  for (const sel of sendSelectors) {
    try {
      const el = await page.$(sel);
      if (!el) continue;
      await el.click({ timeout: 8000 });
      sendClicked = true;
      break;
    } catch { /* probamos el siguiente */ }
  }
  if (!sendClicked) await page.keyboard.press('Enter'); // ultimo recurso

  // 7) VERIFICAR DE VERDAD que salio: que el nombre del archivo aparezca en la conversacion.
  // Lo de antes era mentira: buscaba las tildes de enviado en CUALQUIER parte de la pagina, y
  // un chat con historial siempre las tiene, asi que decia "Enviado" pasara lo que pasara.
  // Acotado a #main a proposito: el panel izquierdo tambien muestra el nombre del adjunto en
  // la vista previa del chat, y buscar en toda la pagina daria un falso positivo.
  const baseNombre = String(fileName).replace(/\.[^.]+$/, '');
  const aguja = baseNombre.slice(0, Math.min(15, baseNombre.length)).toLowerCase();
  const verifyDeadline = Date.now() + 30000;
  let confirmado = false;
  while (Date.now() < verifyDeadline) {
    confirmado = await page.evaluate((ag) => {
      const main = document.querySelector('#main');
      if (!main) return false;
      return (main.innerText || '').toLowerCase().includes(ag);
    }, aguja).catch(() => false);
    if (confirmado) break;
    await sleep(800);
  }

  if (!confirmado) {
    console.error('[wa] adjuntar: se apreto Enviar pero el archivo NO aparecio en la conversacion');
    return {
      success: false,
      retryable: false,
      message: 'No se pudo confirmar el envio: el archivo no aparecio en la conversacion. Revisar a mano antes de reenviar.',
    };
  }

  console.log(`[wa] adjuntar: confirmado, "${fileName}" aparece en la conversacion`);
  return { success: true, message: 'Enviado y confirmado en la conversacion', retryable: false };
}

// Adjuntar POR NUMERO: abre el chat de ese telefono y despues delega en adjuntarEnChatAbierto.
async function sendWhatsAppMessageWithFile(phone, caption, fileBuffer, fileName, mimeType) {
  const MAX_RETRIES = 2;
  const BACKOFFS = [3000, 8000];
  let lastError = 'Error desconocido';

  for (let attempt = 0; attempt < MAX_RETRIES; attempt++) {
    try {
      if (attempt > 0) await sleep(BACKOFFS[attempt - 1]);

      // 1) Abrir chat (sin texto en la URL: el texto va como caption del adjunto).
      const url = `https://web.whatsapp.com/send?phone=${encodeURIComponent(phone)}`;
      await state.page.goto(url, { waitUntil: 'domcontentloaded', timeout: 45000 });

      // 2) Esperar el cuadro de escribir (o el popup de numero invalido).
      const deadline = Date.now() + 25000;
      let composeBox = null;
      let invalidPopup = false;
      while (Date.now() < deadline) {
        const popup = await state.page.$('div[data-testid="popup-contents"], div[role="dialog"]');
        if (popup) {
          const txt = (await popup.innerText().catch(() => '')).toLowerCase();
          if (txt.includes('invalid') || txt.includes('inválido') || txt.includes('invalido') ||
              txt.includes('no válido') || txt.includes('phone number')) {
            invalidPopup = true;
            break;
          }
        }
        composeBox = await findComposeBox(state.page);
        if (composeBox) break;
        await sleep(500);
      }
      if (invalidPopup) return { success: false, message: 'Numero invalido o no tiene WhatsApp' };
      if (!composeBox) { lastError = 'Timeout abriendo chat'; continue; }

      // Cerrar carteles recien ACA, despues de descartar el popup de numero invalido: si no,
      // le apretariamos el "OK" a ese aviso y creeriamos que el numero es bueno cuando no lo es.
      await cerrarCartelesBloqueantes(state.page);

      const r = await adjuntarEnChatAbierto(state.page, { caption, fileBuffer, fileName, mimeType });
      if (r.success) return { success: true, message: r.message };
      if (!r.retryable) return { success: false, message: r.message };
      lastError = r.message;
    } catch (err) {
      lastError = err.message || 'Error';
      console.error(`[wa] send-with-pdf intento ${attempt + 1} fallo:`, lastError);
    }
  }
  return { success: false, message: lastError };
}
// --- Lógica de envío ---
async function sendWhatsAppMessage(phone, text) {
  const MAX_RETRIES = 3;
  const BACKOFFS = [2000, 5000, 10000];
  let lastError = 'Error desconocido';

  for (let attempt = 0; attempt < MAX_RETRIES; attempt++) {
    try {
      if (attempt > 0) {
        await sleep(BACKOFFS[attempt - 1]);
      }

      const url = `https://web.whatsapp.com/send?phone=${encodeURIComponent(phone)}&text=${encodeURIComponent(text)}`;
      await state.page.goto(url, { waitUntil: 'domcontentloaded', timeout: 45000 });

      // Esperar compose box o popup de error (20s)
      const deadline = Date.now() + 20000;
      let composeBox = null;
      let invalidPopup = false;

      while (Date.now() < deadline) {
        // Popup de número inválido / no tiene WhatsApp
        const popup = await state.page.$('div[data-testid="popup-contents"], div[role="dialog"]');
        if (popup) {
          const txt = (await popup.innerText().catch(() => '')).toLowerCase();
          if (txt.includes('invalid') || txt.includes('inválido') || txt.includes('invalido') ||
              txt.includes('no válido') || txt.includes('número de teléfono') ||
              txt.includes('phone number')) {
            invalidPopup = true;
            break;
          }
        }
        // Compose box (textarea para escribir)
        composeBox = await state.page.$('div[contenteditable="true"][data-tab="10"], footer div[contenteditable="true"]');
        if (composeBox) break;
        await sleep(500);
      }

      if (invalidPopup) {
        return { success: false, message: 'Numero invalido o no tiene WhatsApp' };
      }
      if (!composeBox) {
        lastError = 'Timeout';
        continue; // retry
      }

      // El mensaje ya viene en el URL; basta con Enter
      await composeBox.focus();
      await state.page.keyboard.press('Enter');

      // Verificar envío (hasta 12s)
      const sendDeadline = Date.now() + 12000;
      let sent = false;
      let delivered = false;
      while (Date.now() < sendDeadline) {
        const dbl = await state.page.$('span[data-icon="msg-dblcheck"], span[data-testid="msg-dblcheck"]');
        if (dbl) { delivered = true; sent = true; break; }
        const chk = await state.page.$('span[data-icon="msg-check"], span[data-testid="msg-check"]');
        if (chk) { sent = true; break; }
        // fallback: input quedó vacío
        const boxText = await composeBox.innerText().catch(() => '');
        if (!boxText || boxText.trim() === '') {
          // esperar un poco más para los checks, pero aceptar como enviado
          await sleep(1500);
          const dbl2 = await state.page.$('span[data-icon="msg-dblcheck"]');
          if (dbl2) { delivered = true; sent = true; }
          else {
            const chk2 = await state.page.$('span[data-icon="msg-check"]');
            if (chk2) sent = true;
            else sent = true; // fallback conservador
          }
          break;
        }
        await sleep(500);
      }

      if (sent) {
        return { success: true, message: delivered ? 'Enviado (delivered)' : 'Enviado (sent)' };
      }
      lastError = 'No se pudo verificar envío';
    } catch (err) {
      lastError = err.message || 'Error';
      console.error(`[wa] intento ${attempt + 1} falló:`, lastError);
    }
  }
  return { success: false, message: lastError };
}

// ============================================================
// LEER MENSAJES de un chat de WhatsApp (para pedidos del vendedor).
//
// POST /whatsapp/messages/list body: { phone: "5491155556666", sinceId?: "true_xxx" }
// Devuelve: { messages: [{ id, text, fromMe, timestamp }], total: N }
//
// Estrategia:
// - Navega al chat del teléfono pedido (open chat by URL).
// - Espera que cargue el pane derecho.
// - Lee los últimos N mensajes (scraping del DOM).
// - Filtra los que sean DESPUÉS de sinceId (si viene).
// El caller (C# background service) guarda el último id leído y lo usa como cursor.
// ============================================================

// 2026-06-23: MUTEX GLOBAL para TODA accion que toque la pagina de WhatsApp Web
// (messages/list, send-bulk, open-by-name, send-to-current, chats/list).
// Antes habia 3 flags separados que NO se respetaban entre si — el poller de pedidos y
// las acciones manuales del usuario peleaban por el mismo browser, navegando uno encima
// del otro → spam de "Execution context was destroyed" y timeouts del lado del usuario.
// Auto-release a 90s por si una request anterior colgo (Playwright a veces se traba).
let waBusy = false;
let waBusyAt = 0;
let waBusyOp = '';
// 2026-11-29: tareas de FONDO que navegan a otro chat. Si alguien esta usando la ventana en vivo
// (toco algo en los ultimos 3 min) no corren: le cambiarian el chat en la cara.
const WA_OPS_DE_FONDO = new Set(['messages/list', 'chats/list', 'open-by-name', 'open-by-index']);
function acquireWaLock(opName) {
  if (WA_OPS_DE_FONDO.has(opName) && vivo.clientes.size > 0 && Date.now() - vivo.humanoAt < 180000) {
    return false;
  }
  if (waBusy && (Date.now() - waBusyAt) > 90000) {
    console.warn(`[wa] lock: ocupado >90s, liberando para ${opName}`);
    waBusy = false;
  }
  if (waBusy) return false;
  waBusy = true;
  waBusyAt = Date.now();
  waBusyOp = opName;
  try { vivoAvisarEstado(false); } catch {}
  return true;
}
function releaseWaLock() {
  waBusy = false;
  waBusyOp = '';
  try { vivoAvisarEstado(false); } catch {}
}
// Variante que ESPERA al lock antes de fallar (uso para acciones del usuario:
// chats/list, open-by-name, send-to-current). El poller usa acquireWaLock directo.
async function acquireWaLockWait(opName, maxWaitMs = 30000) {
  const deadline = Date.now() + maxWaitMs;
  while (Date.now() < deadline) {
    if (acquireWaLock(opName)) return true;
    await sleep(300);
  }
  return false;
}

// Despues de clickear un chat en el sidebar, esperar el footer + esperar nodos de mensaje +
// scrollear al final + extraer mensajes del DOM. Devuelve { ok, messages, debug, error? }.
// Compartido entre open-by-name y open-by-index para no duplicar la logica de extraccion.
// 2026-08-29: el cuadro de escribir ya NO vive siempre dentro de <footer> — WhatsApp lo movio y
// 'footer div[contenteditable=true]' devolvia null, asi que abrir un chat moria con
// "Timeout abriendo chat (footer no encontrado)" aunque el click en la lista SI hubiera andado.
// Se prueba en cascada, de lo mas especifico a lo mas general.
// OJO: NUNCA usar 'div[contenteditable=true]' pelado — eso matchea el BUSCADOR del panel
// izquierdo (#side) y nos haria creer que hay un chat abierto cuando no lo hay. Todo lo de
// abajo esta acotado a #main / footer / data-tab=10, y el ultimo recurso descarta #side a mano.
const COMPOSE_SELECTORS = [
  'footer div[contenteditable="true"]',
  '#main footer div[contenteditable="true"]',
  '#main div[contenteditable="true"][data-tab="10"]',
  'div[contenteditable="true"][data-tab="10"]',
  '#main div[role="textbox"][contenteditable="true"]',
  '#main div[contenteditable="true"]',
];

async function findComposeBox(page) {
  for (const sel of COMPOSE_SELECTORS) {
    const el = await page.$(sel).catch(() => null);
    if (el) return el;
  }
  // Ultimo recurso: cualquier cuadro editable que no sea el buscador del panel izquierdo.
  const todos = await page.$$('div[contenteditable="true"]').catch(() => []);
  for (const el of todos) {
    const enSidebar = await el.evaluate((n) => !!n.closest('#side')).catch(() => true);
    if (!enSidebar) return el;
  }
  return null;
}

async function waitAndExtractMessagesFromPanel(page, label) {
  // 1) Esperar footer (chat abierto)
  let composeBox = null;
  const footerDeadline = Date.now() + 20000;
  while (Date.now() < footerDeadline) {
    composeBox = await findComposeBox(page);
    if (composeBox) break;
    await sleep(500);
  }
  if (!composeBox) {
    return { ok: false, status: 504, error: 'Timeout abriendo chat (footer no encontrado)' };
  }

  // 2) Esperar ACTIVAMENTE nodos de mensaje (no solo footer)
  const msgDeadline = Date.now() + 15000;
  let foundMessageNode = false;
  while (Date.now() < msgDeadline) {
    const n = await page.evaluate(() => {
      const sels = ['div[data-id]', '[role="row"]', '.copyable-text[data-pre-plain-text]', '[data-pre-plain-text]', '.message-in', '.message-out'];
      let total = 0;
      for (const s of sels) {
        try { total += document.querySelectorAll(s).length; } catch {}
      }
      return total;
    }).catch(() => 0);
    if (n > 0) { foundMessageNode = true; break; }
    await sleep(400);
  }
  if (!foundMessageNode) {
    console.warn(`[wa] ${label}: no aparecieron nodos de mensaje en 15s (chat puede estar vacio o WA cambio selectores)`);
  }
  await sleep(800);

  // 3) Scroll al final por las dudas
  try {
    await page.evaluate(() => {
      const main = document.querySelector('[role="application"] [role="main"]');
      if (main) main.scrollTop = main.scrollHeight;
    });
  } catch {}
  await sleep(600);

  // 4) Extraccion robusta multi-selector
  const result = await page.evaluate(() => {
    const SELECTORES = [
      'div[data-id]',
      'div[role="application"] div[data-id]',
      '[role="row"]',
      '[aria-rowindex]',
      '.message-in, .message-out',
      '[data-pre-plain-text]',
    ];

    const extractTextFromNode = (node) => {
      const copyableWithMeta = node.querySelector('.copyable-text[data-pre-plain-text]');
      if (copyableWithMeta) {
        const sel = copyableWithMeta.querySelector('span.selectable-text, .selectable-text');
        if (sel) {
          const t = (sel.innerText || sel.textContent || '').trim();
          if (t) return t;
        }
        const t = (copyableWithMeta.innerText || '').trim();
        if (t) return t;
      }
      const copy = node.querySelector('.copyable-text');
      if (copy) {
        const t = (copy.innerText || copy.textContent || '').trim();
        if (t) return t;
      }
      const selSpans = node.querySelectorAll('span.selectable-text, .selectable-text');
      for (let i = selSpans.length - 1; i >= 0; i--) {
        const t = (selSpans[i].innerText || selSpans[i].textContent || '').trim();
        if (t) return t;
      }
      const raw = (node.innerText || '').trim();
      if (raw) {
        const lines = raw.split('\n').map(l => l.trim()).filter(l => l && !/^\d{1,2}:\d{2}/.test(l));
        if (lines.length > 0) return lines.join(' ').trim();
        return raw;
      }
      return '';
    };

    const debug = { selectorTried: [], chosenSelector: null, foundCount: 0, mainHtmlSample: '' };
    try {
      const main = document.querySelector('[role="application"] [role="main"]');
      debug.mainHtmlSample = main ? (main.innerHTML || '').substring(0, 1500) : 'no main found';
    } catch {}

    let bestNodes = [];
    for (const sel of SELECTORES) {
      let nodes;
      try { nodes = document.querySelectorAll(sel); } catch { nodes = []; }
      debug.selectorTried.push({ sel, count: nodes.length });
      if (nodes.length > bestNodes.length) {
        bestNodes = Array.from(nodes);
        debug.chosenSelector = sel;
      }
      if (bestNodes.length >= 3 && sel === 'div[data-id]') break;
    }
    debug.foundCount = bestNodes.length;

    const items = [];
    bestNodes.forEach(node => {
      const id = node.getAttribute('data-id') || node.getAttribute('aria-rowindex') || `node_${items.length}`;
      const tag = (node.tagName || '').toLowerCase();
      if (tag === 'header' || tag === 'footer') return;
      const hasTextContent = node.querySelector('.copyable-text, span.selectable-text, [data-pre-plain-text], .message-in, .message-out')
                          || node.classList.contains('message-in') || node.classList.contains('message-out');
      // 2026-08-31 — DE QUIEN ES CADA MENSAJE.
      // Antes se miraba la clase 'message-out' y un id que empezaba con true_/false_. WhatsApp
      // dejo de usar las dos cosas: hoy las clases son codigos sin sentido (xa0aww2, xscbp6u) y
      // el id es hexadecimal pelado. Resultado: TODO venia como entrante y en la pantalla salia
      // todo del mismo lado, sin colores y sin saber quien hablaba.
      //
      // Ahora se mira DONDE ESTA PARADA la burbuja: las nuestras van pegadas a la derecha y las
      // del otro a la izquierda. Medido en vivo: un mensaje nuestro daba 485px libres a la
      // izquierda y 64 a la derecha; uno ajeno, 71 y 517. Eso es diseño de WhatsApp, no un
      // nombre interno, asi que sobrevive a que sigan ofuscando clases.
      let fromMe = node.classList.contains('message-out') || String(id).startsWith('true_');
      let llenaLaFila = false;
      try {
        const filaR = node.getBoundingClientRect();
        const burbuja = node.querySelector('.copyable-text') || node.firstElementChild;
        if (burbuja) {
          const bR = burbuja.getBoundingClientRect();
          const libreIzq = bR.left - filaR.left;
          const libreDer = filaR.right - bR.right;
          llenaLaFila = libreIzq <= 1 && libreDer <= 1;
          if (!llenaLaFila) fromMe = libreIzq > libreDer;
        }
      } catch {}

      // [18:11, 26/8/2026] osmar palanica:  ->  hora + fecha + quien lo mando.
      // En los grupos es la unica forma de saber quien hablo; sin esto todos los mensajes
      // parecian del mismo. Si el atributo no esta (fotos, audios) quedan vacios y no pasa nada.
      let hora = '', fecha = '', autor = '';
      const nodoPre = node.querySelector('[data-pre-plain-text]');
      if (nodoPre) {
        const pre = nodoPre.getAttribute('data-pre-plain-text') || '';
        const m = pre.match(/^\[([^,\]]+),\s*([^\]]+)\]\s*(.*?):\s*$/);
        if (m) { hora = m[1].trim(); fecha = m[2].trim(); autor = m[3].trim(); }
      }

      const text = extractTextFromNode(node);
      // Las filas de "hoy"/"ayer"/la hora suelta ocupan TODA la fila y no traen el dato de arriba:
      // son separadores, no mensajes. Antes se colaban como burbujas vacias.
      if (llenaLaFila && !nodoPre) return;
      if (!text && !hasTextContent) return;
      items.push({ id: String(id), text, fromMe, hora, fecha, autor });
    });

    return { messages: items, debug };
  });

  try {
    console.log(`[wa] ${label}: ${result.messages.length} mensajes. Selector usado: ${result.debug.chosenSelector}. Intentados: ${JSON.stringify(result.debug.selectorTried)}`);
    if (result.messages.length === 0) {
      console.log(`[wa] ${label} SAMPLE HTML main: ${result.debug.mainHtmlSample.substring(0, 600)}`);
    }
  } catch {}

  return { ok: true, messages: result.messages, debug: result.debug };
}

app.post('/whatsapp/messages/list', async (req, res) => {
  const phoneInput = (req.body && req.body.phone) || '';
  const sinceId = (req.body && req.body.sinceId) || '';
  if (!phoneInput) return res.status(400).json({ error: 'phone requerido' });

  const phone = normalizePhone(phoneInput);
  if (phone.length < 8) return res.status(400).json({ error: 'phone invalido' });

  if (!acquireWaLock('messages/list')) return res.status(429).json({ error: 'busy', message: 'Otro listado en curso' });

  try {
    // Asegurar sesión
    const alive = await ensureSessionAlive();
    if (!alive) {
      try { await startSession({ useStorageState: true }); await esperarVinculado(); } catch {}
      if (!state.page || state.page.isClosed()) {
        releaseWaLock();
        return res.status(503).json({ error: 'WhatsApp no vinculado' });
      }
    }

    // Navegar al chat
    const url = `https://web.whatsapp.com/send?phone=${encodeURIComponent(phone)}`;
    try {
      await state.page.goto(url, { waitUntil: 'load', timeout: 30000 });
    } catch (gotoErr) {
      // Tolerar timeouts de navegación menores — WA es SPA
      console.warn('[wa] goto warning:', gotoErr.message);
    }

    // Esperar que aparezca el footer (compose box) — señal de chat abierto
    let composeBox = null;
    let invalidPopup = false;
    const deadline = Date.now() + 25000;
    while (Date.now() < deadline) {
      try {
        const popup = await state.page.$('div[data-testid="popup-contents"], div[role="dialog"]');
        if (popup) {
          const txt = (await popup.innerText().catch(() => '')).toLowerCase();
          if (txt.includes('invalid') || txt.includes('inválido') || txt.includes('phone number')) {
            invalidPopup = true; break;
          }
        }
        composeBox = await state.page.$('footer div[contenteditable="true"]');
        if (composeBox) break;
      } catch (waitErr) {
        // Si fallo por navegación, esperar un poco y reintentar
        console.warn('[wa] wait warn:', waitErr.message);
      }
      await sleep(700);
    }
    if (invalidPopup) {
      releaseWaLock();
      return res.status(400).json({ error: 'Numero invalido o sin WhatsApp' });
    }
    if (!composeBox) {
      releaseWaLock();
      return res.status(504).json({ error: 'Timeout abriendo chat (footer no encontrado)' });
    }

    // Dejar que renderice los mensajes
    await sleep(2000);

    // Scroll al final por las dudas, así los más nuevos están visibles
    try {
      await state.page.evaluate(() => {
        const main = document.querySelector('[role="application"] [role="main"]');
        if (main) main.scrollTop = main.scrollHeight;
      });
    } catch {}
    await sleep(500);

    // Extraer mensajes del DOM
    // Estrategia robusta multi-fallback porque WhatsApp Web cambia clases seguido.
    const messages = await state.page.evaluate(() => {
      const items = [];
      const nodes = document.querySelectorAll('div[data-id]');

      const extractTextFromNode = (node) => {
        // 1) Preferido: contenedor .copyable-text con data-pre-plain-text
        //    Su innerText típicamente es solo el cuerpo del mensaje.
        const copyableWithMeta = node.querySelector('.copyable-text[data-pre-plain-text]');
        if (copyableWithMeta) {
          // El hijo selectable-text contiene el body limpio
          const sel = copyableWithMeta.querySelector('span.selectable-text, .selectable-text');
          if (sel) {
            const t = (sel.innerText || sel.textContent || '').trim();
            if (t) return t;
          }
          const t = (copyableWithMeta.innerText || '').trim();
          if (t) return t;
        }
        // 2) Cualquier .copyable-text dentro del nodo
        const copy = node.querySelector('.copyable-text');
        if (copy) {
          const t = (copy.innerText || copy.textContent || '').trim();
          if (t) return t;
        }
        // 3) Spans selectables
        const selSpans = node.querySelectorAll('span.selectable-text, .selectable-text');
        for (let i = selSpans.length - 1; i >= 0; i--) {
          const t = (selSpans[i].innerText || selSpans[i].textContent || '').trim();
          if (t) return t;
        }
        // 4) Último recurso: innerText completo del bubble, limpiando líneas de metadata
        const raw = (node.innerText || '').trim();
        if (raw) {
          const lines = raw.split('\n').map(l => l.trim()).filter(l => l && !/^\d{1,2}:\d{2}/.test(l));
          if (lines.length > 0) return lines.join(' ').trim();
          return raw;
        }
        return '';
      };

      nodes.forEach(node => {
        const id = node.getAttribute('data-id') || '';
        if (!id) return;
        // Filtrar quick-replies / divisores / etc — un mensaje real tiene .copyable-text o selectable-text
        const looksLikeMessage = node.querySelector('.copyable-text') !== null
                              || node.querySelector('span.selectable-text, .selectable-text') !== null
                              || node.querySelector('[data-pre-plain-text]') !== null
                              || node.classList.contains('message-in')
                              || node.classList.contains('message-out');
        if (!looksLikeMessage) return;

        const fromMe = node.classList.contains('message-out')
                    || id.startsWith('true_')
                    || /^[A-F0-9]+_true/i.test(id);

        const text = extractTextFromNode(node);
        const meta = node.querySelector('[data-pre-plain-text]');
        const metaAttr = meta ? meta.getAttribute('data-pre-plain-text') : '';
        items.push({ id, text, fromMe, meta: metaAttr });
      });
      return items;
    });
    try { console.log(`[wa] messages/list extracted ${messages.length} nodes (with text: ${messages.filter(m => m.text).length})`); } catch {}

    let filtered = messages;
    if (sinceId) {
      const idx = messages.findIndex(m => m.id === sinceId);
      if (idx >= 0) filtered = messages.slice(idx + 1);
    }

    // Si llegamos hasta acá la sesión está activa — guardar storage-state idempotente.
    // Esto asegura que aunque el container reinicie, la sesión sobrevive.
    if (messages.length > 0 || !fs.existsSync(STORAGE_STATE_PATH)) {
      try { await saveStorageState(); } catch {}
    }

    releaseWaLock();
    return res.json({ messages: filtered, total: messages.length, phone });
  } catch (err) {
    releaseWaLock();
    console.error('[wa] messages/list error:', err.message || err);
    return res.status(500).json({ error: err.message || 'error' });
  }
});

// ============================================================
// 16/12/2026 — GASTOS DEL GRUPO (ver grupo.js). Los llama Gastos.com -> "Del grupo".
// POST /whatsapp/grupo/leer        body: { nombre, desde: ISO, conocidos?: [id] }
// POST /whatsapp/grupo/reaccionar  body: { nombre, ids: [id], emoji? }
// Los pide una persona con un boton, pero la pantalla es una sola: si alguien la esta usando en
// este momento se espera a que la suelte (20 s sin tocarla) hasta 1 minuto.
// ============================================================
// 21/12/2026 — CELU APARTE PARA LOS GRUPOS. Si se vinculó otro celu (el personal del dueño), los grupos se leen y
// se les pone la 💰 con ESE celu, en un Chrome aparte con su propio perfil. El teléfono de la empresa sigue con todo lo
// demás (clientes, comprobantes, ventana en vivo) y ya no toca los grupos. Si ese celu se desconecta NO se vuelve solo
// al de la empresa: se avisa, para que la empresa no aparezca leyendo/reaccionando sin que nadie lo decida.
// El Chrome de los grupos se abre solo cuando hace falta y se cierra a los 3 minutos sin uso (la máquina anda justa).
// Los mensajes se reconocen por su código, que es el mismo lo lea el celu que lo lea: cambiar de celu no duplica nada.
const GRUPOS_DIR = '/data/whatsapp-grupos';
const GRUPOS_PERFIL = path.join(GRUPOS_DIR, 'perfil-chrome');
const GRUPOS_MARCA = path.join(GRUPOS_DIR, 'vinculado.json');
const celu = { context: null, page: null, ocupado: false, ocupadoAt: 0, vinculando: false, poll: null, info: null, cierre: null };
const celuActivo = () => fs.existsSync(GRUPOS_MARCA);
function celuMarca() { try { return JSON.parse(fs.readFileSync(GRUPOS_MARCA, 'utf8')); } catch { return {}; } }

async function celuCerrar() {
  if (celu.cierre) { clearTimeout(celu.cierre); celu.cierre = null; }
  const c = celu.context; celu.context = null; celu.page = null;
  if (c) await c.close().catch(() => {});
}
function celuCerrarEnUnRato() {
  if (celu.cierre) clearTimeout(celu.cierre);
  celu.cierre = setTimeout(() => {
    if (celu.ocupado || celu.vinculando) return celuCerrarEnUnRato();
    console.log('[grupos] cierro el Chrome del celu de los grupos (sin uso)');
    celuCerrar();
  }, 3 * 60 * 1000);
}
async function celuAbrir() {
  if (celu.page && !celu.page.isClosed()) return celu.page;
  await celuCerrar();
  fs.mkdirSync(GRUPOS_PERFIL, { recursive: true });
  celu.context = await chromium.launchPersistentContext(GRUPOS_PERFIL, {
    headless: true,
    args: ['--no-sandbox', '--disable-dev-shm-usage', '--disable-blink-features=AutomationControlled'],
    userAgent: 'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36',
    viewport: { width: 1280, height: 800 },
  });
  celu.page = celu.context.pages()[0] || (await celu.context.newPage());
  await celu.page.goto('https://web.whatsapp.com', { waitUntil: 'domcontentloaded', timeout: 60000 });
  await sleep(1500);
  return celu.page;
}
function celuPararVinculo() {
  if (celu.poll) { clearInterval(celu.poll); celu.poll = null; }
  celu.vinculando = false;
}

// Lee/reacciona con el celu de los grupos. Tiene su propio candado: no espera a la ventana en vivo ni a la empresa.
async function conCeluGrupos(op, res, hacer) {
  const fin = Date.now() + 45000;
  while (celu.ocupado && Date.now() - celu.ocupadoAt < 90000) {
    if (Date.now() > fin) return res.status(429).json({ error: 'El celu de los grupos está ocupado con otra lectura. Probá en un ratito' });
    await sleep(500);
  }
  if (celu.vinculando) return res.status(409).json({ error: 'Se está vinculando el celu de los grupos. Probá cuando termine' });
  celu.ocupado = true; celu.ocupadoAt = Date.now();
  const recien = !(celu.page && !celu.page.isClosed());   // recien abierto: los chats tardan en cargar
  try {
    const page = await celuAbrir();
    const hasta = Date.now() + 60000;
    while (Date.now() < hasta && !await isLinkedOnPage(page)) { celu.ocupadoAt = Date.now(); await sleep(1000); }
    if (!await isLinkedOnPage(page)) {
      console.warn('[grupos] el celu de los grupos no está conectado');
      return res.status(503).json({ error: 'El celu que lee los grupos se desconectó. Volvé a vincularlo en ⚙ → Grupos de WhatsApp' });
    }
    await cerrarCartelesBloqueantes(page);
    const op2 = { latido: () => { celu.ocupadoAt = Date.now(); }, cerrarCarteles: cerrarCartelesBloqueantes };
    for (let intento = 1; ; intento++) {
      try { return res.json(await hacer(op2, page)); } catch (err) {
        if (!recien || err.status !== 404 || intento > 3) throw err;
        console.log(`[grupos] ${op}: todavía cargan los chats, pruebo de nuevo en 15 s`);
        await sleep(15000); celu.ocupadoAt = Date.now();
      }
    }
  } catch (err) {
    console.error(`[grupos] ${op}:`, err.message || err);
    return res.status(err.status || 500).json({ error: err.status ? err.message : 'WhatsApp Web no respondió como se esperaba. Probá de nuevo' });
  } finally {
    celu.ocupado = false;
    celuCerrarEnUnRato();
  }
}

async function conGrupo(op, res, hacer) {
  if (celuActivo()) return conCeluGrupos(op, res, hacer);
  const limite = Date.now() + 60000;
  while (vivo.clientes.size > 0 && Date.now() - vivo.humanoAt < 20000) {
    if (Date.now() > limite) return res.status(409).json({ error: 'Alguien está usando la ventana de WhatsApp Web. Probá en un ratito' });
    await sleep(1000);
  }
  if (!await acquireWaLockWait(op, 45000)) return res.status(429).json({ error: 'WhatsApp Web está ocupado con otra tarea. Probá en un ratito' });
  try {
    if (!await ensureSessionAlive()) {
      if (fs.existsSync(STORAGE_STATE_PATH)) await startSession({ useStorageState: true });
      const fin = Date.now() + 45000;
      while (Date.now() < fin && !await ensureSessionAlive()) { waBusyAt = Date.now(); await sleep(1000); }
      if (!await ensureSessionAlive()) return res.status(503).json({ error: 'WhatsApp Web no está vinculado' });
    }
    // latido: el candado se suelta solo a los 90 s; leer muchas fotos puede tardar mas.
    return res.json(await hacer({ latido: () => { waBusyAt = Date.now(); }, cerrarCarteles: cerrarCartelesBloqueantes }, state.page));
  } catch (err) {
    console.error(`[wa] ${op}:`, err.message || err);
    return res.status(err.status || 500).json({ error: err.status ? err.message : 'WhatsApp Web no respondió como se esperaba. Probá de nuevo' });
  } finally {
    releaseWaLock();
  }
}

// --- Vincular / desvincular el celu de los grupos (mismo QR que el de la empresa, pero otro Chrome) ---
app.get('/whatsapp-grupos/status', async (req, res) => {
  const m = celuMarca();
  let conectado = null;
  if (celu.page && !celu.page.isClosed() && !celu.vinculando) conectado = await isLinkedOnPage(celu.page).catch(() => null);
  res.json({ activo: celuActivo(), vinculadoAt: m.at || null, vinculando: celu.vinculando, info: celu.info, conectado });
});

app.post('/whatsapp-grupos/link', async (req, res) => {
  if (celu.vinculando) return res.json({ ok: true });
  const fin = Date.now() + 30000;
  while (celu.ocupado && Date.now() < fin) await sleep(500);
  if (celu.ocupado) return res.status(429).json({ error: 'Se están leyendo los grupos. Probá en un ratito' });
  try {
    celu.vinculando = true; celu.info = 'Abriendo WhatsApp Web…';
    // Empezar de cero: cerrar el Chrome y borrar su perfil (con Chrome vivo reescribe lo borrado). La marca se
    // borra recién cuando el nuevo quede vinculado: si no escanea, los grupos siguen leyéndose como antes.
    await celuCerrar();
    try { fs.rmSync(GRUPOS_PERFIL, { recursive: true, force: true }); } catch {}
    const page = await celuAbrir();
    celu.info = null;
    res.json({ ok: true });
    const desde = Date.now();
    celu.poll = setInterval(async () => {
      try {
        if (!celu.page || celu.page.isClosed()) { celuPararVinculo(); return; }
        if (await isLinkedOnPage(page)) {
          fs.writeFileSync(GRUPOS_MARCA, JSON.stringify({ at: new Date().toISOString() }));
          celu.info = 'Vinculado'; celuPararVinculo(); celuCerrarEnUnRato();
          console.log('[grupos] celu de los grupos vinculado');
        } else if (Date.now() - desde > 2 * 60 * 1000) {
          celu.info = 'Pasaron 2 minutos sin escanear'; celuPararVinculo();
          await celuCerrar();
          if (!celuActivo()) try { fs.rmSync(GRUPOS_PERFIL, { recursive: true, force: true }); } catch {}
        }
      } catch (err) { console.error('[grupos] vinculando:', err.message); }
    }, 2000);
  } catch (err) {
    console.error('[grupos] link:', err.message);
    celuPararVinculo();
    if (!res.headersSent) res.status(500).json({ error: 'No se pudo abrir WhatsApp Web' });
  }
});

app.get('/whatsapp-grupos/qr', async (req, res) => {
  try {
    if (!celu.vinculando || !celu.page || celu.page.isClosed()) return res.status(404).send('No se está vinculando');
    // Solo el código: mientras WhatsApp lo prepara (o lo renueva) no hay nada que mostrar y la pantalla sigue esperando.
    const t = await celu.page.$('div[data-ref] canvas, canvas[aria-label*="Scan" i], canvas[aria-label*="Escane" i]').catch(() => null);
    if (!t || !await t.isVisible().catch(() => false)) return res.status(404).send('Preparando');
    const buf = await (await t.evaluateHandle((c) => c.closest('div[data-ref]') || c)).asElement().screenshot({ type: 'png' });
    res.set('Cache-Control', 'no-cache, no-store, must-revalidate');
    res.type('png').send(buf);
  } catch (err) {
    res.status(500).send('Error obteniendo QR');
  }
});

app.post('/whatsapp-grupos/cancel-link', async (req, res) => {
  const estaba = celu.vinculando;
  celuPararVinculo(); celu.info = null;
  if (estaba) {
    await celuCerrar();
    if (!celuActivo()) try { fs.rmSync(GRUPOS_PERFIL, { recursive: true, force: true }); } catch {}
  }
  res.json({ ok: true });
});

// Desvincular = los grupos vuelven a leerse con el teléfono de la empresa.
app.post('/whatsapp-grupos/unlink', async (req, res) => {
  const fin = Date.now() + 30000;
  while (celu.ocupado && Date.now() < fin) await sleep(500);
  celuPararVinculo(); celu.info = null;
  await celuCerrar();
  try { fs.rmSync(GRUPOS_MARCA, { force: true }); } catch {}
  try { fs.rmSync(GRUPOS_PERFIL, { recursive: true, force: true }); } catch {}
  console.log('[grupos] celu de los grupos desvinculado: vuelve el de la empresa');
  res.json({ ok: true });
});

app.post('/whatsapp/grupo/leer', async (req, res) => {
  const { nombre, desde, conocidos } = req.body || {};
  const d = new Date(desde);
  if (!nombre || isNaN(d)) return res.status(400).json({ error: 'nombre y desde requeridos' });
  await conGrupo('grupo/leer', res, async (op, page) => {
    const r = await leerGrupo(page, { nombre, desde: d, conocidos: conocidos || [] }, op);
    console.log(`[wa] grupo/leer: ${r.mensajes.length} mensajes, ${r.mensajes.reduce((a, m) => a + m.fotos.length, 0)} fotos, completo=${r.completo}`);
    return r;
  });
});

// 18/12/2026 — POST /ocr body: { base64 } -> { texto }. Lee el texto de una foto (comprobantes de las redirigidas) con
// tesseract, que corre en este mismo contenedor: la foto no sale del servidor. No usa la pantalla de WhatsApp.
app.post('/ocr', (req, res) => {
  const { base64 } = req.body || {};
  if (!base64) return res.status(400).json({ error: 'base64 requerido' });
  const p = require('child_process').execFile('tesseract', ['-', '-', '-l', 'spa', '--psm', '3'],
    { timeout: 25000, maxBuffer: 1024 * 1024, env: { ...process.env, OMP_THREAD_LIMIT: '1' } }, (err, out) => {
      if (err) { console.warn('[ocr]', err.message.split('\n')[0]); return res.status(500).json({ error: 'No se pudo leer la foto' }); }
      return res.json({ texto: out });
    });
  p.stdin.on('error', () => {});
  p.stdin.end(Buffer.from(base64, 'base64'));
});

app.post('/whatsapp/grupo/reaccionar', async (req, res) => {
  const { nombre, ids, emoji } = req.body || {};
  if (!nombre || !Array.isArray(ids) || ids.length === 0) return res.status(400).json({ error: 'nombre e ids requeridos' });
  await conGrupo('grupo/reaccionar', res, async (op, page) => {
    const r = await reaccionarGrupo(page, { nombre, ids: ids.slice(0, 40), emoji: emoji || '💰' }, op);
    console.log(`[wa] grupo/reaccionar: ${JSON.stringify(r.map((x) => x.detalle))}`);
    return { resultados: r };
  });
});

// ============================================================
// POST /whatsapp/chat/open-by-name  body: { name: "Juan Perez" }
// Abre un chat haciendo click en el sidebar (no via URL ?phone=). Sirve para chats con nombre
// guardado donde no tenemos el telefono. Despues de abrir, devuelve los mensajes y el header.
// ============================================================
app.post('/whatsapp/chat/open-by-name', async (req, res) => {
  const name = (req.body && req.body.name) || '';
  if (!name) return res.status(400).json({ error: 'name requerido' });

  if (!await acquireWaLockWait('open-by-name', 30000)) return res.status(429).json({ error: 'busy' });

  try {
    const alive = await ensureSessionAlive();
    if (!alive) {
      try { await startSession({ useStorageState: true }); await esperarVinculado(); } catch {}
      if (!state.page || state.page.isClosed()) {
        releaseWaLock();
        return res.status(503).json({ error: 'WhatsApp no vinculado' });
      }
    }

    // Asegurar que estamos en la home (sidebar visible)
    try {
      if (!state.page.url().startsWith('https://web.whatsapp.com')) {
        await state.page.goto('https://web.whatsapp.com/', { waitUntil: 'load', timeout: 30000 });
      }
    } catch {}

    // Esperar sidebar
    const sidebarDeadline = Date.now() + 15000;
    while (Date.now() < sidebarDeadline) {
      const found = await state.page.$('#pane-side').catch(() => null);
      if (found) break;
      await sleep(400);
    }

    // 2026-06-23 fix Plan C: match flexible (case-insensitive, sin acentos, espacios colapsados).
    // Si no encuentra en primera pasada, scrollea el sidebar hacia abajo (WhatsApp virtualiza la
    // lista — los chats fuera de viewport no estan en el DOM). Hasta 12 scrolls = ~24 chats mas.
    const tryClickByName = async () => {
      return await state.page.evaluate((targetName) => {
        const norm = (s) => (s || '')
          .normalize('NFD').replace(/[̀-ͯ]/g, '')
          .toLowerCase().replace(/\s+/g, ' ').trim();
        const want = norm(targetName);
        const spans = document.querySelectorAll('#pane-side span[title]');
        for (const s of spans) {
          if (norm(s.getAttribute('title')) === want) {
            // Buscar el ancestor listitem (data-testid="cell-frame" ya no existe en WA Web 2024+).
            let el = s;
            for (let i = 0; i < 8 && el; i++) {
              if (el.getAttribute && el.getAttribute('role') === 'listitem') {
                el.click();
                return true;
              }
              el = el.parentElement;
            }
            s.click();
            return true;
          }
        }
        return false;
      }, name);
    };

    let clicked = await tryClickByName();
    if (!clicked) {
      // No esta visible — scrollear el sidebar buscandolo. WhatsApp virtualiza la lista,
      // los chats fuera del viewport no estan en el DOM hasta que scrolleas.
      for (let scrollStep = 0; scrollStep < 12 && !clicked; scrollStep++) {
        const reachedBottom = await state.page.evaluate(() => {
          const pane = document.querySelector('#pane-side');
          if (!pane) return true;
          const before = pane.scrollTop;
          pane.scrollTop = Math.min(pane.scrollHeight, pane.scrollTop + pane.clientHeight * 0.9);
          return pane.scrollTop === before; // no se movio = fondo
        }).catch(() => true);
        await sleep(350);
        clicked = await tryClickByName();
        if (reachedBottom) break;
      }
    }

    if (!clicked) {
      releaseWaLock();
      return res.status(404).json({ error: 'Chat no encontrado en el sidebar', name });
    }

    const extracted = await waitAndExtractMessagesFromPanel(state.page, `open-by-name "${name}"`);
    if (!extracted.ok) {
      return res.status(extracted.status || 500).json({ error: extracted.error || 'error' });
    }
    return res.json({ messages: extracted.messages, total: extracted.messages.length, name, debug: extracted.debug });
  } catch (err) {
    console.error('[wa] open-by-name error:', err.message || err);
    return res.status(500).json({ error: err.message || 'error' });
  } finally {
    // garantiza liberar el lock aunque haya error o cuelgue
    releaseWaLock();
  }
});

// ============================================================
// POST /whatsapp/chat/open-by-index  body: { index: 0, name?: "..." }
// Abre el chat ubicado en la posicion `index` de la lista del sidebar (0-based, MISMA posicion
// que devolvio el ultimo /chats/list). Mucho mas robusto que open-by-name porque no depende
// de matching de texto — clickea directo el nth listitem del DOM.
// El campo `name` es opcional: si viene, se valida que el chat en esa posicion tenga ese name
// (sin acentos, case-insensitive). Si no matchea -> 409 (el sidebar se reordeno, refrescar).
// ============================================================
app.post('/whatsapp/chat/open-by-index', async (req, res) => {
  const index = parseInt((req.body && req.body.index), 10);
  const expectedName = (req.body && req.body.name) || '';
  if (isNaN(index) || index < 0) return res.status(400).json({ error: 'index requerido (>=0)' });

  if (!await acquireWaLockWait('open-by-index', 30000)) return res.status(429).json({ error: 'busy' });

  try {
    const alive = await ensureSessionAlive();
    if (!alive) {
      try { await startSession({ useStorageState: true }); await esperarVinculado(); } catch {}
      if (!state.page || state.page.isClosed()) {
        releaseWaLock();
        return res.status(503).json({ error: 'WhatsApp no vinculado' });
      }
    }

    // Asegurar home + sidebar
    try {
      const u = state.page.url();
      if (u.includes('/send?phone=') || u.includes('/send/?phone=') || !u.startsWith('https://web.whatsapp.com/')) {
        await state.page.goto('https://web.whatsapp.com/', { waitUntil: 'load', timeout: 30000 });
      }
    } catch {}

    // Esperar a que el sidebar tenga LISTITEMS POBLADOS (no solo que exista el div).
    // 2026-06-24: el bug del "0 mensajes" en realidad era esto — mi codigo veia #pane-side
    // existir pero los listitems se hidratan ms despues. chats/list tenia un sleep(700) extra
    // como amortiguador, open-by-index no. Ahora esperamos activamente a que aparezcan items.
    const sidebarDeadline = Date.now() + 15000;
    let sidebarItems = 0;
    while (Date.now() < sidebarDeadline) {
      sidebarItems = await state.page.evaluate(() => {
        // 2026-08-29: MISMA cascada que /whatsapp/chats/list. WhatsApp dejo de usar
        // role="listitem" y aca quedaba en 0 items -> "no se pudo clickear" en TODOS los
        // chats, mientras el listado si andaba porque el plan B ya lo tenia.
        // Los dos lados TIENEN que resolver igual o los indices no coinciden.
        let n = document.querySelectorAll('#pane-side div[role="listitem"]').length;
        if (n === 0) n = document.querySelectorAll('[data-testid="cell-frame-container"]').length;
        return n;
      }).catch(() => 0);
      if (sidebarItems > 0) break;
      await sleep(400);
    }
    console.log(`[wa] open-by-index: sidebar tiene ${sidebarItems} items antes de buscar idx=${index}`);

    // 2026-08-29: cerrar carteles ANTES de clickear — si no, el click se lo come el overlay.
    await cerrarCartelesBloqueantes(state.page);

    // Click directo en el nth listitem. Hace scrollIntoView por si esta fuera del viewport.
    const clickResult = await state.page.evaluate(({ idx, expected }) => {
      // 2026-08-29: cascada identica a la de chats/list (ver comentario arriba).
      let sel = '#pane-side div[role="listitem"]';
      let items = document.querySelectorAll(sel);
      if (items.length === 0) {
        sel = '[data-testid="cell-frame-container"]';
        items = document.querySelectorAll(sel);
      }
      if (items.length === 0) {
        return { ok: false, reason: 'no items', total: 0 };
      }
      if (idx >= items.length) {
        return { ok: false, reason: 'index out of range', total: items.length };
      }
      const target = items[idx];
      let actualName = '';
      const titleSpan = target.querySelector('span[title]');
      if (titleSpan) actualName = titleSpan.getAttribute('title') || '';
      if (expected) {
        const norm = (s) => (s || '').normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase().replace(/\s+/g, ' ').trim();
        if (norm(actualName) !== norm(expected)) {
          return { ok: false, reason: 'name mismatch', actualName, expected };
        }
      }
      target.scrollIntoView({ block: 'center', behavior: 'instant' });
      return { ok: true, name: actualName, sel };
    }, { idx: index, expected: expectedName });

    if (!clickResult.ok) {
      releaseWaLock();
      if (clickResult.reason === 'name mismatch') {
        return res.status(409).json({ error: 'Chat se reordeno, refrescar lista', detail: clickResult });
      }
      if (clickResult.reason === 'index out of range') {
        return res.status(404).json({ error: 'index fuera de rango', detail: clickResult });
      }
      return res.status(500).json({ error: 'no se pudo clickear', detail: clickResult });
    }

    // 2026-08-31 — POR QUE NO SE ABRIA NINGUN CHAT (segunda causa, despues del cartel).
    // El click se hacia con target.click() DESDE ADENTRO de la pagina. WhatsApp esta hecho en
    // React y no le da bola a un click sintetico disparado por JS: para nosotros la fila quedaba
    // clickeada, pero el chat no se abria nunca. Despues moriamos esperando el cuadro de escribir
    // y devolviamos 504, con la foto mostrando el panel derecho todavia en la bienvenida.
    // Ahora el evaluate de arriba SOLO valida y posiciona, y el click lo hace Playwright con el
    // mouse de verdad, como una persona.
    try {
      await state.page.locator(clickResult.sel).nth(index).click({ timeout: 15000 });
    } catch (err) {
      return res.status(500).json({
        error: 'no se pudo clickear la fila del chat',
        detail: (err && err.message) || String(err),
      });
    }

    const extracted = await waitAndExtractMessagesFromPanel(state.page, `open-by-index[${index}] "${clickResult.name}"`);
    if (!extracted.ok) {
      return res.status(extracted.status || 500).json({ error: extracted.error || 'error' });
    }
    return res.json({ messages: extracted.messages, total: extracted.messages.length, name: clickResult.name, index, debug: extracted.debug });
  } catch (err) {
    console.error('[wa] open-by-index error:', err.message || err);
    return res.status(500).json({ error: err.message || 'error' });
  } finally {
    releaseWaLock();
  }
});

// ============================================================
// POST /whatsapp/chat/send-to-current  body: { text: "..." }
// Manda un mensaje al chat ACTUALMENTE ABIERTO en WhatsApp Web. Asume que open-by-name ya
// fue invocado antes. No abre chat por phone — escribe directo en el footer existente.
// ============================================================
app.post('/whatsapp/chat/send-to-current', async (req, res) => {
  const text = (req.body && req.body.text) || '';
  if (!text || !text.trim()) return res.status(400).json({ error: 'text requerido' });

  if (!await acquireWaLockWait('send-to-current', 30000)) return res.status(429).json({ error: 'busy' });

  try {
    if (!state.page || state.page.isClosed()) {
      return res.status(503).json({ error: 'WhatsApp no vinculado' });
    }
    const composeBox = await state.page.$('footer div[contenteditable="true"]').catch(() => null);
    if (!composeBox) return res.status(400).json({ error: 'No hay chat abierto' });

    await composeBox.click();
    await composeBox.fill(''); // limpiar
    // Si tiene saltos de linea, usar Shift+Enter para no enviar antes de tiempo
    const lines = text.split('\n');
    for (let i = 0; i < lines.length; i++) {
      if (i > 0) await state.page.keyboard.press('Shift+Enter');
      await composeBox.type(lines[i], { delay: 8 });
    }
    await state.page.keyboard.press('Enter');
    await sleep(600);
    return res.json({ ok: true });
  } catch (err) {
    console.error('[wa] send-to-current error:', err.message || err);
    return res.status(500).json({ error: err.message || 'error' });
  } finally {
    releaseWaLock();
  }
});

// ============================================================
// POST /whatsapp/chats/list  body: { limit?: 50 }
// Devuelve la lista de chats del sidebar de WhatsApp Web, ordenada como aparece (mas recientes arriba).
// Cada chat: { name, phone?, lastMsg, lastMsgAt, unread }
//
// Estrategia: navegar a https://web.whatsapp.com/ (sin chat especifico) para asegurar que el sidebar
// este cargado, esperar al pane-side y scrapear cada celda. WhatsApp Web cambia clases seguido, asi
// que usamos roles ARIA y data-testid con fallbacks.
// ============================================================
// ============================================================
// POST /whatsapp/chat/send-file-to-current
// body: { fileBase64, fileName, mimeType?, caption? }
// 2026-08-31: manda un archivo al chat que la persona tiene ABIERTO en la pantalla del
// sistema. Distinto de /whatsapp/send-with-pdf, que abre el chat por numero: aca no hay
// numero — la lista de la izquierda da nombres, y los grupos ni siquiera tienen numero.
// Asume que ya se abrio el chat con /whatsapp/chat/open-by-index.
// ============================================================
app.post('/whatsapp/chat/send-file-to-current', async (req, res) => {
  const { fileBase64, fileName, mimeType, caption } = req.body || {};
  if (!fileBase64) return res.status(400).json({ error: 'fileBase64 requerido' });
  if (!fileName) return res.status(400).json({ error: 'fileName requerido' });

  if (!await acquireWaLockWait('send-file-to-current', 30000)) {
    return res.status(429).json({ error: 'busy', message: 'Otra operacion de WhatsApp en curso' });
  }
  try {
    if (!state.page || state.page.isClosed()) {
      return res.status(503).json({ error: 'WhatsApp no esta vinculado' });
    }
    // Tiene que haber un chat abierto: si no, el clip no existe y no hay a quien mandarle.
    const composeBox = await findComposeBox(state.page);
    if (!composeBox) {
      return res.status(409).json({ error: 'No hay ningun chat abierto. Abri el chat y proba de nuevo.' });
    }
    await cerrarCartelesBloqueantes(state.page);

    const buffer = Buffer.from(fileBase64, 'base64');
    const r = await adjuntarEnChatAbierto(state.page, {
      caption: (caption || '').toString(),
      fileBuffer: buffer,
      fileName: String(fileName),
      mimeType: mimeType || undefined,
    });
    if (r.success) {
      try { await saveStorageState(); } catch {}
      return res.json({ success: true, message: r.message });
    }
    return res.status(500).json({ success: false, error: r.message });
  } catch (err) {
    console.error('[wa] send-file-to-current error:', err.message || err);
    return res.status(500).json({ success: false, error: err.message || 'error' });
  } finally {
    releaseWaLock();
  }
});

app.post('/whatsapp/chats/list', async (req, res) => {
  const limit = Math.min(parseInt((req.body && req.body.limit) || 50, 10) || 50, 200);

  if (!await acquireWaLockWait('chats/list', 30000)) return res.status(429).json({ error: 'busy', message: 'Otro listado en curso' });

  try {
    const alive = await ensureSessionAlive();
    if (!alive) {
      try { await startSession({ useStorageState: true }); await esperarVinculado(); } catch {}
      if (!state.page || state.page.isClosed()) {
        releaseWaLock();
        return res.status(503).json({ error: 'WhatsApp no vinculado' });
      }
    }

    // 2026-06-23 fix: ANTES chequeabamos solo "URL contiene web.whatsapp.com" — quedaba en
    // /send?phone=... y el sidebar no estaba presente. Ahora forzamos navegacion a la home
    // siempre que estemos en una URL de chat individual.
    try {
      const currentUrl = state.page.url();
      const onSendUrl = currentUrl.includes('/send?phone=') || currentUrl.includes('/send/?phone=');
      if (onSendUrl || !currentUrl.startsWith('https://web.whatsapp.com/')) {
        console.log('[wa] chats/list: navegando a home desde', currentUrl);
        await state.page.goto('https://web.whatsapp.com/', { waitUntil: 'load', timeout: 30000 });
      }
    } catch (gotoErr) {
      console.warn('[wa] chats goto warning:', gotoErr.message);
    }

    // Esperar el pane-side (panel izquierdo con la lista)
    const deadline = Date.now() + 20000;
    let paneOk = false;
    while (Date.now() < deadline) {
      const found = await state.page.$('#pane-side, [aria-label="Lista de chats"], [aria-label="Chat list"], div[data-tab="4"]').catch(() => null);
      if (found) { paneOk = true; break; }
      await sleep(600);
    }
    if (!paneOk) {
      releaseWaLock();
      return res.status(504).json({ error: 'Timeout cargando lista de chats' });
    }

    await sleep(700);
    await cerrarCartelesBloqueantes(state.page);

    // Extraer los chats del DOM. Multi-fallback por cambios en clases de WhatsApp.
    const chats = await state.page.evaluate((max) => {
      const out = [];
      // Cada celda de chat es un div con role=listitem dentro del pane-side
      let cells = Array.from(document.querySelectorAll('#pane-side div[role="listitem"]'));
      if (cells.length === 0) {
        // Fallback: data-testid antiguo
        cells = Array.from(document.querySelectorAll('[data-testid="cell-frame-container"]'));
      }
      for (let i = 0; i < cells.length && out.length < max; i++) {
        const cell = cells[i];
        // Nombre: el primer span con title
        const nameNode = cell.querySelector('span[title]');
        const name = (nameNode && nameNode.getAttribute('title')) || '';
        // Hora del ultimo mensaje
        const timeNodes = cell.querySelectorAll('div._ak8i, span._ak8i, div[class*="time"]');
        let lastMsgAt = '';
        if (timeNodes.length > 0) {
          lastMsgAt = (timeNodes[0].innerText || timeNodes[0].textContent || '').trim();
        }
        // Ultimo mensaje (preview)
        let lastMsg = '';
        const previewNode = cell.querySelector('span[dir="ltr"][class*="last-msg"], span._ak8k, span[dir="ltr"] span');
        if (previewNode) {
          lastMsg = (previewNode.innerText || previewNode.textContent || '').trim();
        } else {
          // Fallback: el texto que no es nombre ni hora
          const allSpans = cell.querySelectorAll('span[dir="ltr"]');
          for (const s of allSpans) {
            const t = (s.innerText || s.textContent || '').trim();
            if (t && t !== name && t !== lastMsgAt && t.length < 200) { lastMsg = t; break; }
          }
        }
        // Unread count (badge verde)
        let unread = 0;
        const badge = cell.querySelector('span[aria-label*="no le"], span[aria-label*="unread"], div[class*="unread-count"]');
        if (badge) {
          const m = (badge.innerText || badge.textContent || '').trim().match(/\d+/);
          if (m) unread = parseInt(m[0], 10);
        }
        if (!name) continue;
        // index = posicion en el DOM de la lista (0-based). El frontend lo manda de vuelta
        // a /chat/open-by-index para clickear este chat sin depender de matching de texto.
        out.push({ index: i, name, lastMsg, lastMsgAt, unread });
      }
      return out;
    }, limit);

    releaseWaLock();
    return res.json({ chats, count: chats.length, total: chats.length });
  } catch (err) {
    releaseWaLock();
    console.error('[wa] chats/list error:', err);
    return res.status(500).json({ error: err.message });
  }
});

// ============================================================
// ARCA (ex AFIP) — Test de login + scraping del Registro Único Tributario.
// Usa un browser ISOLADO (no comparte contexto con WhatsApp). Single-test
// concurrente: si hay uno corriendo, el segundo recibe 409.
// El cliente pollea /arca/test/status cada ~1.5s para ver progreso, y
// /arca/test/screenshot para mostrar lo que ve el browser en vivo.
// ============================================================

const arcaState = {
  browser: null,
  context: null,
  page: null,        // página activa actual (login → portal → RUT)
  running: false,
  step: 'Iniciando...',
  result: null,      // { ok: true, titular, domicilios, actividades } | { ok: false, error }
  startedAt: null,
};

async function closeArcaBrowserSafely() {
  try { if (arcaState.page && !arcaState.page.isClosed()) await arcaState.page.close().catch(() => {}); } catch {}
  try { if (arcaState.context) await arcaState.context.close().catch(() => {}); } catch {}
  try { if (arcaState.browser) await arcaState.browser.close().catch(() => {}); } catch {}
  arcaState.page = null;
  arcaState.context = null;
  arcaState.browser = null;
}

// POST /arca/test/start - body: { cuit, cuitLogin, password, action?, rangoFechas? }
//   action: "test" (default — login + RUT) | "comprobantes" (login + Mis Comprobantes)
//   rangoFechas: { tipo: "30dias"|"60dias"|"90dias"|"custom", desde?, hasta? }
//                solo se usa si action === "comprobantes"
app.post('/arca/test/start', async (req, res) => {
  if (arcaState.running) {
    return res.status(409).json({ error: 'Ya hay una prueba en curso' });
  }
  const { cuit, cuitLogin, password, action, rangoFechas } = req.body || {};
  if (!cuit || !password) {
    return res.status(400).json({ error: 'Faltan cuit y/o password' });
  }
  const accion = (action === 'comprobantes') ? 'comprobantes' : 'test';
  arcaState.running = true;
  arcaState.step = 'Iniciando...';
  arcaState.result = null;
  arcaState.startedAt = Date.now();
  res.json({ ok: true });

  const runner = (accion === 'comprobantes')
    ? runArcaComprobantes({ cuit, cuitLogin, password, rangoFechas })
    : runArcaTest({ cuit, cuitLogin, password });

  runner.catch(async (err) => {
    console.error('[arca] error inesperado:', err);
    arcaState.result = { ok: false, error: err?.message || 'Error desconocido' };
  }).finally(async () => {
    await closeArcaBrowserSafely();
    arcaState.running = false;
    if (!arcaState.result) {
      arcaState.result = { ok: false, error: 'Test interrumpido' };
    }
    arcaState.step = arcaState.result?.ok ? 'Listo' : 'Error';
  });
});

// GET /arca/test/status
app.get('/arca/test/status', (req, res) => {
  res.json({
    running: arcaState.running,
    step: arcaState.step,
    result: arcaState.result,
  });
});

// GET /arca/test/screenshot
app.get('/arca/test/screenshot', async (req, res) => {
  try {
    if (!arcaState.page || arcaState.page.isClosed()) {
      return res.status(404).send('Sin página activa');
    }
    const buffer = await arcaState.page.screenshot({ type: 'png', fullPage: false }).catch(() => null);
    if (!buffer) return res.status(404).send('No se pudo capturar');
    res.set('Content-Type', 'image/png');
    res.set('Cache-Control', 'no-cache, no-store, must-revalidate');
    res.set('Pragma', 'no-cache');
    res.set('Expires', '0');
    res.send(buffer);
  } catch (err) {
    res.status(500).send('Error: ' + err.message);
  }
});

/// Lanza un browser nuevo aislado y hace login en ARCA. Devuelve { browser, context, page }
/// con la sesión iniciada en el portal. Tira excepción si el login falla.
async function arcaLoginAndOpenPortal({ cuit, cuitLogin, password }) {
  const usuarioLogin = (cuitLogin && cuitLogin.length === 11) ? cuitLogin : cuit;
  const cuitPrincipal = cuit;

  arcaState.step = 'Abriendo navegador...';
  const browser = await chromium.launch({
    headless: true,
    args: ['--no-sandbox', '--disable-dev-shm-usage', '--disable-blink-features=AutomationControlled'],
  });
  const context = await browser.newContext({
    userAgent: 'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36',
    viewport: { width: 1280, height: 800 },
    acceptDownloads: true,
  });
  const page = await context.newPage();
  arcaState.browser = browser;
  arcaState.context = context;
  arcaState.page = page;

  arcaState.step = 'Abriendo página de login de ARCA...';
  await page.goto('https://auth.afip.gob.ar/contribuyente_/login.xhtml', {
    waitUntil: 'domcontentloaded',
    timeout: 30000,
  });

  arcaState.step = `Ingresando CUIT ${usuarioLogin}...`;
  await page.locator('input[name="F1:username"]').fill(usuarioLogin, { timeout: 5000 });
  await page.locator('input[name="F1:btnSiguiente"]').click({ timeout: 5000 });

  arcaState.step = 'Ingresando contraseña...';
  await page.locator('input[name="F1:password"]').waitFor({ state: 'visible', timeout: 10000 });
  await page.locator('input[name="F1:password"]').fill(password, { timeout: 5000 });
  await page.locator('input[name="F1:btnIngresar"]').click({ timeout: 5000 });

  arcaState.step = 'Verificando login...';
  await page.waitForLoadState('domcontentloaded', { timeout: 30000 }).catch(() => {});
  await sleep(1500);

  if (page.url().includes('login.xhtml')) {
    let errMsg = 'Login fallido — verificá CUIT y contraseña';
    try {
      const errText = await page.locator('.alert-danger, .error, #F1\\:msg').first().textContent({ timeout: 1500 });
      if (errText && errText.trim()) errMsg = `Login fallido: ${errText.trim()}`;
    } catch {}
    throw new Error(errMsg);
  }

  // Si CUIT Login es distinto al CUIT principal, elegir la representación
  if (usuarioLogin !== cuitPrincipal) {
    arcaState.step = `Seleccionando representación CUIT ${cuitPrincipal}...`;
    const cuitFmt = cuitPrincipal.length === 11
      ? `${cuitPrincipal.slice(0, 2)}-${cuitPrincipal.slice(2, 10)}-${cuitPrincipal.slice(10)}`
      : cuitPrincipal;
    const candidates = [
      page.locator(`a:has-text("${cuitFmt}")`).first(),
      page.locator(`button:has-text("${cuitFmt}")`).first(),
      page.locator(`a:has-text("${cuitPrincipal}")`).first(),
      page.locator(`button:has-text("${cuitPrincipal}")`).first(),
      page.locator(`li:has-text("${cuitFmt}")`).first(),
      page.locator(`li:has-text("${cuitPrincipal}")`).first(),
    ];
    let clicked = false;
    for (const c of candidates) {
      try {
        await c.waitFor({ state: 'visible', timeout: 3000 });
        await c.click({ timeout: 3000 });
        clicked = true;
        break;
      } catch {}
    }
    if (!clicked) console.log('[arca] no se encontró selector de representación, sigo igual');
    await page.waitForLoadState('domcontentloaded', { timeout: 15000 }).catch(() => {});
    await sleep(1500);
  }

  return { browser, context, page };
}

async function runArcaTest({ cuit, cuitLogin, password }) {
  const cuitPrincipal = cuit;
  const { context, page } = await arcaLoginAndOpenPortal({ cuit, cuitLogin, password });

  // Click en "Registro Único Tributario" — abre nueva pestaña
  arcaState.step = 'Abriendo Registro Único Tributario...';
  const rutLink = page.locator('a:has-text("Registro Único Tributario"), a:has-text("Registro Unico Tributario"), a[title*="Registro Único Tributario" i], a[title*="Registro Unico Tributario" i]').first();

  let rutPage;
  try {
    const newPagePromise = context.waitForEvent('page', { timeout: 15000 });
    await rutLink.click({ timeout: 5000 });
    rutPage = await newPagePromise;
  } catch (err) {
    throw new Error('No se encontró el link "Registro Único Tributario" después del login');
  }

  arcaState.page = rutPage; // que el screenshot capture la nueva pestaña
  arcaState.step = 'Cargando datos del CUIT...';
  await rutPage.waitForLoadState('domcontentloaded', { timeout: 30000 }).catch(() => {});
  await rutPage.waitForLoadState('networkidle', { timeout: 15000 }).catch(() => {});
  await sleep(2000);

  arcaState.step = 'Leyendo datos del Registro Único Tributario...';
  const data = await scrapeRutData(rutPage);

  arcaState.step = 'Cerrando ventana del RUT...';
  await rutPage.close().catch(() => {});
  arcaState.page = page;

  arcaState.step = 'Volviendo al portal...';
  await page.goto('https://portalcf.cloud.afip.gob.ar/portal/app/', { timeout: 15000 }).catch(() => {});
  await sleep(500);

  arcaState.result = { ok: true, ...data };
  arcaState.step = 'Listo';
}

/// Lee el texto plano de la página y extrae con regex titular, domicilios y actividades.
async function scrapeRutData(page) {
  let bodyText = '';
  try {
    bodyText = await page.locator('body').innerText({ timeout: 5000 });
  } catch {}

  // ---- Titular ----
  let titular = null;
  const titularPatterns = [
    /Apellido y Nombre\s*:?\s*([^\n\r]+)/i,
    /Apellido y nombre\s*:?\s*([^\n\r]+)/i,
    /Razón Social\s*:?\s*([^\n\r]+)/i,
    /Razon Social\s*:?\s*([^\n\r]+)/i,
    /Nombre\s*:?\s*([^\n\r]+)/i,
  ];
  for (const re of titularPatterns) {
    const m = bodyText.match(re);
    if (m && m[1] && m[1].trim().length > 1) {
      titular = m[1].trim();
      break;
    }
  }

  // ---- Domicilios ----
  // Cada bloque tiene "Tipo domicilio nacional: X", luego dirección, luego "Tipo domicilio provincial: Y"
  const domicilios = [];
  const domRegex = /Tipo domicilio nacional\s*:?\s*([^\n\r]+)([\s\S]*?)Tipo domicilio provincial\s*:?\s*([^\n\r]+)/gi;
  let m;
  while ((m = domRegex.exec(bodyText)) !== null) {
    const tipo = m[1].trim();
    const middle = m[2].trim();
    const provincial = m[3].trim();
    // La dirección suele ser la primera línea con contenido del bloque medio.
    const lines = middle.split(/\n/).map(l => l.trim()).filter(l =>
      l.length > 0 &&
      !/^Tipo /i.test(l) &&
      !/^Domicilio$/i.test(l) &&
      l.length < 250
    );
    const direccion = lines.length > 0 ? lines.join(' · ') : '—';
    domicilios.push({ tipo, direccion, jurisdiccion: provincial });
  }

  // ---- Actividades ----
  const actividades = [];
  const actRegex = /Actividad (?:nacional|principal|secundaria)\s*:?\s*([\s\S]+?)Inicio de actividad\s*:?\s*(\d{2}\/\d{4})/gi;
  while ((m = actRegex.exec(bodyText)) !== null) {
    const descRaw = m[1].trim();
    // Tomar la primera línea no vacía como descripción
    const desc = descRaw.split(/\n/).map(l => l.trim()).filter(l => l.length > 0)[0] || descRaw;
    actividades.push({ descripcion: desc, fechaInicio: m[2] });
  }

  return { titular, domicilios, actividades };
}

// ============================================================
// ARCA — Mis Comprobantes (Emitidos + Recibidos)
// ============================================================

async function runArcaComprobantes({ cuit, cuitLogin, password, rangoFechas }) {
  const { context, page } = await arcaLoginAndOpenPortal({ cuit, cuitLogin, password });

  // Asegurarse de estar en el portal — si quedamos en otra URL después del login
  arcaState.step = 'Abriendo portal de ARCA...';
  if (!page.url().includes('portalcf.cloud.afip.gob.ar/portal/app')) {
    await page.goto('https://portalcf.cloud.afip.gob.ar/portal/app/', {
      waitUntil: 'domcontentloaded',
      timeout: 30000,
    }).catch(() => {});
    await sleep(1500);
  }

  // ---- Buscar "Mis Comprobantes" en el buscador del portal ----
  arcaState.step = 'Buscando "Mis Comprobantes"...';
  // Estrategia: getByRole('combobox', { name: 'Buscador' }) primero, luego fallbacks
  let buscador = null;
  const buscadorCandidates = [
    page.getByRole('combobox', { name: 'Buscador' }),
    page.getByPlaceholder(/necesit/i),
    page.getByPlaceholder(/rámite/i),
    page.locator('input[type="search"]'),
  ];
  for (const c of buscadorCandidates) {
    try {
      await c.waitFor({ state: 'visible', timeout: 3000 });
      buscador = c;
      break;
    } catch {}
  }
  if (!buscador) throw new Error('No se encontró el buscador del portal');

  await buscador.click();
  // IMPORTANTE: NO usar fill() acá — el autocomplete del portal no responde bien.
  // Hay que tipear con delay para que dispare el filtro.
  await page.keyboard.type('Mis comprobantes', { delay: 50 });
  await sleep(1000);

  arcaState.step = 'Abriendo "Mis Comprobantes"...';
  // El item del autocomplete suele decir "Mis Comprobantes Consulta de ..." o similar
  const linkCandidates = [
    page.getByRole('link', { name: /Mis Comprobantes/i }).first(),
    page.locator('a:has-text("Mis Comprobantes")').first(),
    page.locator('li:has-text("Mis Comprobantes") a').first(),
  ];

  let popupPage;
  let opened = false;
  for (const link of linkCandidates) {
    try {
      await link.waitFor({ state: 'visible', timeout: 4000 });
      const popupPromise = context.waitForEvent('page', { timeout: 15000 });
      await link.click({ timeout: 4000 });
      popupPage = await popupPromise;
      opened = true;
      break;
    } catch {}
  }
  if (!opened || !popupPage) throw new Error('No se pudo abrir "Mis Comprobantes"');

  arcaState.page = popupPage; // que el screenshot capture la nueva ventana
  await popupPage.waitForLoadState('domcontentloaded', { timeout: 30000 }).catch(() => {});
  await sleep(2000);

  // ---- Seleccionar empresa por CUIT ----
  arcaState.step = `Seleccionando empresa CUIT ${cuit}...`;
  const cuitFmt = cuit.length === 11
    ? `${cuit.slice(0, 2)}-${cuit.slice(2, 10)}-${cuit.slice(10)}`
    : cuit;
  const empresaCandidates = [
    popupPage.locator(`a:has-text("${cuitFmt}")`).first(),
    popupPage.locator(`a:has-text("${cuit}")`).first(),
    popupPage.locator(`button:has-text("${cuitFmt}")`).first(),
  ];
  let empresaClicked = false;
  for (const c of empresaCandidates) {
    try {
      await c.waitFor({ state: 'visible', timeout: 4000 });
      await c.click({ timeout: 3000 });
      empresaClicked = true;
      break;
    } catch {}
  }
  if (!empresaClicked) {
    console.log('[arca] no se encontró link de empresa, puede que ya esté seleccionada');
  }
  await popupPage.waitForLoadState('domcontentloaded', { timeout: 15000 }).catch(() => {});
  await sleep(1500);

  // Resolver rango de fechas → texto a clickear o desde/hasta
  const rango = (rangoFechas || {});
  const tipoRango = rango.tipo || '30dias';
  const labelRango = (() => {
    if (tipoRango === '30dias') return 'Últimos 30 Días';
    if (tipoRango === '60dias') return 'Últimos 60 Días';
    if (tipoRango === '90dias') return 'Últimos 90 Días';
    // Atajos del calendario de ARCA (mismo mecanismo que "Últimos 30 Días", que ya funciona).
    if (tipoRango === 'estemes') return 'Este Mes';
    if (tipoRango === 'mespasado') return 'Mes Pasado';
    if (tipoRango === 'esteanio') return 'Este Año';
    if (tipoRango === 'aniopasado') return 'Año Pasado';
    return null; // custom (desde/hasta)
  })();

  // ---- Descargar Emitidos ----
  arcaState.step = 'Abriendo sección "Emitidos"...';
  const emitidosBuf = await descargarSeccion(popupPage, 'Emitidos', { tipoRango, labelRango, desde: rango.desde, hasta: rango.hasta });

  // ---- Volver al menú principal ----
  arcaState.step = 'Volviendo al menú principal...';
  try {
    await popupPage.getByRole('link', { name: /Menú Principal/i }).first().click({ timeout: 5000 });
    await popupPage.waitForLoadState('domcontentloaded', { timeout: 15000 }).catch(() => {});
    await sleep(1500);
  } catch {
    console.log('[arca] no se encontró link "Menú Principal", sigo');
  }

  // ---- Descargar Recibidos ----
  arcaState.step = 'Abriendo sección "Recibidos"...';
  const recibidosBuf = await descargarSeccion(popupPage, 'Recibidos', { tipoRango, labelRango, desde: rango.desde, hasta: rango.hasta });

  arcaState.step = 'Procesando archivos descargados...';
  const emitidos = emitidosBuf ? parseComprobantesCsv(emitidosBuf, 'emitido') : [];
  const recibidos = recibidosBuf ? parseComprobantesCsv(recibidosBuf, 'recibido') : [];

  arcaState.step = 'Cerrando ventana...';
  await popupPage.close().catch(() => {});
  arcaState.page = page;

  // Calcular rango efectivo en formato ISO para mostrar en el modal
  const { isoDesde, isoHasta } = calcularRangoIso(tipoRango, rango.desde, rango.hasta);

  arcaState.result = {
    ok: true,
    emitidos,
    recibidos,
    // CSV crudo (base64) tal cual lo baja AFIP — el Libro IVA lo procesa con su importador completo
    // (tipo de comprobante, punto de venta, numero, letra, IVA por alicuota, etc.).
    emitidosCsv: emitidosBuf ? emitidosBuf.toString('base64') : null,
    recibidosCsv: recibidosBuf ? recibidosBuf.toString('base64') : null,
    rangoDesde: isoDesde,
    rangoHasta: isoHasta,
  };
  arcaState.step = 'Listo';
}

/// Click en la sección (Emitidos o Recibidos), elegir rango, buscar, descargar CSV.
/// Devuelve un Buffer con el contenido bruto del archivo descargado, o null si falló.
async function descargarSeccion(popupPage, seccion, opts) {
  const re = new RegExp(seccion, 'i');
  const seccionLink = popupPage.getByRole('link', { name: re }).first();
  await seccionLink.waitFor({ state: 'visible', timeout: 8000 });
  await seccionLink.click({ timeout: 5000 });
  await popupPage.waitForLoadState('domcontentloaded', { timeout: 15000 }).catch(() => {});
  await sleep(1500);

  // Abrir el calendario / textbox de fechas
  arcaState.step = `${seccion} — Eligiendo rango de fechas...`;
  const calendarioCandidates = [
    popupPage.getByRole('textbox', { name: /Fecha del Comprobante/i }),
    popupPage.locator('#btnCalendarioFechaEmision i'),
    popupPage.locator('#btnCalendarioFechaEmision'),
    popupPage.locator('input[name*="echa"]').first(),
  ];
  let abierto = false;
  for (const c of calendarioCandidates) {
    try {
      await c.waitFor({ state: 'visible', timeout: 3000 });
      await c.click({ timeout: 3000 });
      abierto = true;
      break;
    } catch {}
  }
  if (!abierto) throw new Error(`${seccion}: no se encontró el selector de fecha`);

  await sleep(800);

  if (opts.labelRango) {
    // Click directo en "Últimos X Días"
    try {
      await popupPage.getByText(opts.labelRango, { exact: false }).first().click({ timeout: 5000 });
    } catch (err) {
      throw new Error(`${seccion}: no se pudo seleccionar "${opts.labelRango}"`);
    }
  } else if (opts.desde && opts.hasta) {
    // Custom: tipear desde / hasta. ARCA usa formato dd/mm/yyyy.
    const desdeStr = formatDdMmYyyy(opts.desde);
    const hastaStr = formatDdMmYyyy(opts.hasta);
    const inputs = await popupPage.locator('input[type="text"]:visible').all();
    // Heurística: hay 2 inputs de fecha visibles en el calendario abierto.
    // Limpiar y tipear cada uno.
    const dateInputs = [];
    for (const inp of inputs) {
      const placeholder = await inp.getAttribute('placeholder').catch(() => '');
      const name = await inp.getAttribute('name').catch(() => '');
      if (/echa|esde|asta/i.test((placeholder || '') + (name || ''))) {
        dateInputs.push(inp);
      }
    }
    if (dateInputs.length >= 2) {
      await dateInputs[0].click();
      await dateInputs[0].fill('').catch(() => {});
      await popupPage.keyboard.type(desdeStr, { delay: 30 });
      await dateInputs[1].click();
      await dateInputs[1].fill('').catch(() => {});
      await popupPage.keyboard.type(hastaStr, { delay: 30 });
    } else {
      // Fallback: buscar botón "Aplicar" del calendario después de tipear en el primero
      console.log('[arca] no se encontraron 2 inputs de fecha, usando 30 días por default');
      await popupPage.getByText('Últimos 30 Días').first().click({ timeout: 5000 }).catch(() => {});
    }
    await sleep(500);
  } else {
    // No hay rango → usar 30 días por default
    await popupPage.getByText('Últimos 30 Días').first().click({ timeout: 5000 }).catch(() => {});
  }

  await sleep(800);

  // Click en Buscar
  arcaState.step = `${seccion} — Buscando comprobantes...`;
  await popupPage.getByRole('button', { name: /Buscar/i }).first().click({ timeout: 5000 });
  await popupPage.waitForLoadState('networkidle', { timeout: 30000 }).catch(() => {});
  await sleep(2000);

  // Click en CSV → dispara download
  arcaState.step = `${seccion} — Descargando archivo CSV...`;
  let buffer = null;
  try {
    const downloadPromise = popupPage.waitForEvent('download', { timeout: 30000 });
    await popupPage.getByRole('button', { name: /^CSV$/i }).first().click({ timeout: 5000 });
    const download = await downloadPromise;
    const tmpPath = await download.path();
    if (tmpPath) {
      buffer = fs.readFileSync(tmpPath);
    }
  } catch (err) {
    console.log(`[arca] ${seccion}: no se pudo descargar CSV (puede que no haya comprobantes en el rango): ${err.message}`);
    return null;
  }
  return buffer;
}

/// Parsea el buffer descargado (puede ser ZIP o CSV directo) en un array de comprobantes.
function parseComprobantesCsv(buffer, tipo) {
  if (!buffer || buffer.length === 0) return [];

  // Detectar magic bytes de ZIP: PK\x03\x04
  const isZip = buffer.length >= 4 &&
                buffer[0] === 0x50 && buffer[1] === 0x4B &&
                buffer[2] === 0x03 && buffer[3] === 0x04;

  let csvText = '';
  if (isZip) {
    try {
      const zip = new AdmZip(buffer);
      const entries = zip.getEntries();
      const csvEntry = entries.find(e => /\.csv$/i.test(e.entryName));
      if (!csvEntry) {
        console.log('[arca] ZIP sin entrada .csv');
        return [];
      }
      // Leer como latin1 (ARCA usa ISO-8859-1)
      const raw = csvEntry.getData();
      csvText = raw.toString('latin1');
    } catch (err) {
      console.log('[arca] error descomprimiendo ZIP:', err.message);
      return [];
    }
  } else {
    csvText = buffer.toString('latin1');
  }

  // Quitar BOM si está
  if (csvText.charCodeAt(0) === 0xFEFF) csvText = csvText.slice(1);

  const rows = parseCsvText(csvText);
  if (rows.length < 2) return [];

  const headers = rows[0].map(h => normalizeHeader(h));
  // Index helpers
  const findCol = (...keywords) => {
    for (let i = 0; i < headers.length; i++) {
      const h = headers[i];
      if (keywords.every(k => h.includes(k))) return i;
    }
    return -1;
  };

  const idxFecha = findCol('fecha');
  // "Nro Doc Receptor" / "Nro Doc Emisor"
  const idxNroDoc = (tipo === 'recibido')
    ? (findCol('nro', 'doc', 'emisor') >= 0 ? findCol('nro', 'doc', 'emisor') : findCol('nro', 'doc'))
    : (findCol('nro', 'doc', 'receptor') >= 0 ? findCol('nro', 'doc', 'receptor') : findCol('nro', 'doc'));
  // Denominación con fallback a columna 9 (índice 8)
  let idxDeno = (tipo === 'recibido')
    ? findCol('denominacion', 'emisor')
    : findCol('denominacion', 'receptor');
  if (idxDeno < 0) idxDeno = findCol('denominacion');
  if (idxDeno < 0 && headers.length > 8) idxDeno = 8;
  const idxNeto = findCol('neto', 'gravado');
  const idxIva = (() => {
    let i = findCol('total', 'iva');
    if (i < 0) i = findCol('iva');
    return i;
  })();
  const idxTotal = (() => {
    // Total general (no IVA) — buscar "imp total" o "total" sin "iva"
    let i = findCol('imp', 'total');
    if (i < 0) {
      for (let j = headers.length - 1; j >= 0; j--) {
        if (headers[j].includes('total') && !headers[j].includes('iva') && !headers[j].includes('neto')) {
          i = j; break;
        }
      }
    }
    return i;
  })();

  const result = [];
  for (let r = 1; r < rows.length; r++) {
    const row = rows[r];
    if (!row || row.length === 0) continue;
    const all = row.map(c => (c ?? '').trim()).filter(c => c.length > 0);
    if (all.length === 0) continue;

    result.push({
      fecha: idxFecha >= 0 ? (row[idxFecha] || '').trim() : '',
      nroDoc: idxNroDoc >= 0 ? (row[idxNroDoc] || '').trim() : '',
      denominacion: idxDeno >= 0 ? (row[idxDeno] || '').trim() : '',
      impNeto: idxNeto >= 0 ? parseDecimalArg(row[idxNeto]) : null,
      totalIva: idxIva >= 0 ? parseDecimalArg(row[idxIva]) : null,
      impTotal: idxTotal >= 0 ? parseDecimalArg(row[idxTotal]) : null,
    });
  }
  return result;
}

/// Parser de CSV simple — soporta separador , o ;, valores con comillas y comillas escapadas.
function parseCsvText(text) {
  const lines = [];
  // Detectar separador con la primera línea
  const firstNl = text.indexOf('\n');
  const firstLine = firstNl >= 0 ? text.slice(0, firstNl) : text;
  const countSemi = (firstLine.match(/;/g) || []).length;
  const countComma = (firstLine.match(/,/g) || []).length;
  const sep = countSemi > countComma ? ';' : ',';

  let cur = [];
  let buf = '';
  let inQuotes = false;
  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    if (inQuotes) {
      if (ch === '"') {
        if (text[i + 1] === '"') { buf += '"'; i++; }
        else inQuotes = false;
      } else {
        buf += ch;
      }
    } else {
      if (ch === '"') {
        inQuotes = true;
      } else if (ch === sep) {
        cur.push(buf); buf = '';
      } else if (ch === '\n') {
        cur.push(buf); buf = '';
        if (cur.length > 1 || (cur.length === 1 && cur[0].trim().length > 0)) lines.push(cur);
        cur = [];
      } else if (ch === '\r') {
        // ignorar
      } else {
        buf += ch;
      }
    }
  }
  // Última fila
  if (buf.length > 0 || cur.length > 0) {
    cur.push(buf);
    if (cur.length > 1 || (cur.length === 1 && cur[0].trim().length > 0)) lines.push(cur);
  }
  return lines;
}

/// "fecha de emisión" → "fechadeemision"; saca acentos, espacios y no-alfanumérico
function normalizeHeader(h) {
  if (!h) return '';
  return h.toString()
    .toLowerCase()
    .normalize('NFD').replace(/[̀-ͯ]/g, '')
    .replace(/[^a-z0-9]/g, '');
}

/// Convierte "1.234,56" o "1234.56" a número. Devuelve null si no se puede.
function parseDecimalArg(raw) {
  if (raw === null || raw === undefined) return null;
  const s = String(raw).trim().replace(/\s/g, '');
  if (s === '' || s === '-') return null;
  // Si tiene tanto punto como coma → punto es miles, coma es decimal (formato AR)
  // Si solo tiene coma → coma es decimal
  // Si solo tiene punto → punto es decimal
  let normalized = s;
  if (s.includes('.') && s.includes(',')) {
    normalized = s.replace(/\./g, '').replace(',', '.');
  } else if (s.includes(',')) {
    normalized = s.replace(',', '.');
  }
  const n = Number(normalized);
  return Number.isFinite(n) ? n : null;
}

function formatDdMmYyyy(isoOrAny) {
  // Acepta yyyy-MM-dd o dd/MM/yyyy
  const s = String(isoOrAny || '');
  const isoMatch = s.match(/^(\d{4})-(\d{2})-(\d{2})/);
  if (isoMatch) return `${isoMatch[3]}/${isoMatch[2]}/${isoMatch[1]}`;
  return s;
}

function calcularRangoIso(tipo, desde, hasta) {
  const today = new Date();
  const ymd = (d) => {
    const yyyy = d.getFullYear();
    const mm = String(d.getMonth() + 1).padStart(2, '0');
    const dd = String(d.getDate()).padStart(2, '0');
    return `${yyyy}-${mm}-${dd}`;
  };
  if (tipo === 'custom' && desde && hasta) {
    return { isoDesde: desde, isoHasta: hasta };
  }
  const dias = tipo === '60dias' ? 60 : tipo === '90dias' ? 90 : 30;
  const d = new Date(today);
  d.setDate(today.getDate() - dias);
  return { isoDesde: ymd(d), isoHasta: ymd(today) };
}

// --- Restauración de sesión al arrancar ---
async function tryRestoreSession() {
  if (!fs.existsSync(STORAGE_STATE_PATH)) return;
  try {
    console.log('[wa] restaurando sesión desde disk...');
    await startSession({ useStorageState: true });
    // 2026-11-29: antes esperaba 5 s fijos. Con muchos chats WhatsApp Web tarda bastante mas en
    // abrir, el detector decia "no" y se CERRABA el navegador con una sesion que era buena.
    // Ahora espera hasta 45 s mirando cada 2 s.
    let linked = false;
    const hasta = Date.now() + 45000;
    while (Date.now() < hasta) {
      await sleep(2000);
      if (!state.page || state.page.isClosed()) break;
      linked = await isLinkedOnPage(state.page).catch(() => false);
      if (linked) break;
    }
    state.linked = linked;
    if (linked) {
      console.log('[wa] sesión restaurada');
    } else if (vivo.clientes.size > 0) {
      // Alguien esta mirando la ventana en vivo: no cerrar, que vea el QR y lo escanee.
      console.log('[wa] restaurar: no se vinculo, pero hay una ventana en vivo abierta; dejo el navegador');
    } else {
      console.log('[wa] storage-state inválido, cerrando');
      await closeBrowserSafely();
    }
  } catch (err) {
    console.error('[wa] error restaurando sesión:', err.message);
    await closeBrowserSafely();
  }
}

// ============================================================
// BANCO GALICIA — Office Banking empresas.
// Login + (más adelante) descarga de movimientos. Mismo patrón que ARCA:
// browser aislado, single-run concurrente (409 si hay otro), status + screenshot en vivo.
// El formulario limpio tiene: input#userInput (usuario), input#userPassword (clave),
// botón submit "Ingresar". Si hay cookie de "usuario recordado" muestra solo la clave;
// en ese caso clickeamos "Cambiar de usuario" para tener el form completo.
// ============================================================

const galiciaState = {
  browser: null,
  context: null,
  page: null,
  running: false,
  step: 'Iniciando...',
  result: null,
  startedAt: null,
};

// Paciencia con el banco: cuando está lento, cada paso puede tardar bastante.
// El robot tiene un presupuesto total por operación y solo reintenta si queda tiempo,
// para terminar siempre antes de que el sistema deje de esperarlo (~8 min).
const GALICIA_PRESUPUESTO_MS = 7 * 60 * 1000;
function galiciaQuedaTiempo(msNecesarios) {
  return !galiciaState.startedAt || (Date.now() - galiciaState.startedAt) + msNecesarios < GALICIA_PRESUPUESTO_MS;
}

async function closeGaliciaBrowserSafely() {
  try { if (galiciaState.page && !galiciaState.page.isClosed()) await galiciaState.page.close().catch(() => {}); } catch {}
  try { if (galiciaState.context) await galiciaState.context.close().catch(() => {}); } catch {}
  try { if (galiciaState.browser) await galiciaState.browser.close().catch(() => {}); } catch {}
  galiciaState.page = null;
  galiciaState.context = null;
  galiciaState.browser = null;
}

// POST /galicia/test/start - body: { usuario, password, submit? }
//   submit === false  => solo abre el login, completa los campos y saca foto SIN enviar
//                        (sirve para verificar sin arriesgar el bloqueo por intentos).
//   submit !== false  => además aprieta "Ingresar" e informa si entró o si pidió token.
app.post('/galicia/test/start', async (req, res) => {
  if (galiciaState.running) {
    return res.status(409).json({ error: 'Ya hay una prueba de Galicia en curso' });
  }
  const { usuario, password, submit } = req.body || {};
  if (!usuario) {
    return res.status(400).json({ error: 'Falta el usuario' });
  }
  const doSubmit = submit !== false;
  if (doSubmit && !password) {
    return res.status(400).json({ error: 'Falta la clave para probar el ingreso' });
  }
  galiciaState.running = true;
  galiciaState.step = 'Iniciando...';
  galiciaState.result = null;
  galiciaState.startedAt = Date.now();
  res.json({ ok: true });

  runGaliciaLogin({ usuario, password, submit: doSubmit })
    .catch(async (err) => {
      console.error('[galicia] error inesperado:', err);
      galiciaState.result = { ok: false, error: err?.message || 'Error desconocido' };
    })
    .finally(async () => {
      await closeGaliciaBrowserSafely();
      galiciaState.running = false;
      if (!galiciaState.result) {
        galiciaState.result = { ok: false, error: 'Prueba interrumpida' };
      }
      galiciaState.step = galiciaState.result?.ok ? 'Listo' : 'Error';
    });
});

// POST /galicia/movimientos/start - body: { usuario, password }
//   Login + navegar a Movimientos + descargar CSV. El CSV vuelve en result.csvBase64.
app.post('/galicia/movimientos/start', async (req, res) => {
  if (galiciaState.running) {
    return res.status(409).json({ error: 'Ya hay una operación de Galicia en curso' });
  }
  const { usuario, password } = req.body || {};
  if (!usuario || !password) {
    return res.status(400).json({ error: 'Faltan usuario y/o clave' });
  }
  galiciaState.running = true;
  galiciaState.step = 'Iniciando...';
  galiciaState.result = null;
  galiciaState.startedAt = Date.now();
  res.json({ ok: true });

  runGaliciaMovimientos({ usuario, password })
    .catch(async (err) => {
      console.error('[galicia] error inesperado (movimientos):', err);
      galiciaState.result = { ok: false, error: err?.message || 'Error desconocido' };
    })
    .finally(async () => {
      await closeGaliciaBrowserSafely();
      galiciaState.running = false;
      if (!galiciaState.result) {
        galiciaState.result = { ok: false, error: 'Operación interrumpida' };
      }
      galiciaState.step = galiciaState.result?.ok ? 'Listo' : 'Error';
    });
});

// POST /galicia/cheques/start - body: { usuario, password }
//   Login + bajar los 3 listados de cheques (Recibidos/Emitidos/Endosados) en .XLS.
//   Vuelven en result.chequesRecibidosB64 / chequesEmitidosB64 / chequesEndosadosB64.
app.post('/galicia/cheques/start', async (req, res) => {
  if (galiciaState.running) {
    return res.status(409).json({ error: 'Ya hay una operación de Galicia en curso' });
  }
  const { usuario, password } = req.body || {};
  if (!usuario || !password) {
    return res.status(400).json({ error: 'Faltan usuario y/o clave' });
  }
  galiciaState.running = true;
  galiciaState.step = 'Iniciando...';
  galiciaState.result = null;
  galiciaState.startedAt = Date.now();
  res.json({ ok: true });

  runGaliciaCheques({ usuario, password })
    .catch(async (err) => {
      console.error('[galicia] error inesperado (cheques):', err);
      galiciaState.result = { ok: false, error: err?.message || 'Error desconocido' };
    })
    .finally(async () => {
      await closeGaliciaBrowserSafely();
      galiciaState.running = false;
      if (!galiciaState.result) {
        galiciaState.result = { ok: false, error: 'Operación interrumpida' };
      }
      galiciaState.step = galiciaState.result?.ok ? 'Listo' : 'Error';
    });
});

app.get('/galicia/test/status', (req, res) => {
  res.json({
    running: galiciaState.running,
    step: galiciaState.step,
    result: galiciaState.result,
  });
});

app.get('/galicia/test/screenshot', async (req, res) => {
  try {
    if (!galiciaState.page || galiciaState.page.isClosed()) {
      return res.status(404).send('Sin página activa');
    }
    const buffer = await galiciaState.page.screenshot({ type: 'png', fullPage: false }).catch(() => null);
    if (!buffer) return res.status(404).send('No se pudo capturar');
    res.set('Content-Type', 'image/png');
    res.set('Cache-Control', 'no-cache, no-store, must-revalidate');
    res.set('Pragma', 'no-cache');
    res.set('Expires', '0');
    res.send(buffer);
  } catch (err) {
    res.status(500).send('Error: ' + err.message);
  }
});

// Lanza un browser aislado, abre el login y completa usuario + clave (sin enviar).
// Devuelve la page lista para apretar Ingresar.
async function galiciaOpenAndFill(usuario, password) {
  galiciaState.step = 'Abriendo navegador...';
  const browser = await chromium.launch({
    headless: true,
    args: ['--no-sandbox', '--disable-dev-shm-usage', '--disable-blink-features=AutomationControlled'],
  });
  const context = await browser.newContext({
    userAgent: 'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36',
    viewport: { width: 1280, height: 800 },
    acceptDownloads: true,
  });
  const page = await context.newPage();
  galiciaState.browser = browser;
  galiciaState.context = context;
  galiciaState.page = page;

  galiciaState.step = 'Abriendo login de Office Banking...';
  await page.goto('https://empresas.bancogalicia.com.ar/login', {
    waitUntil: 'domcontentloaded',
    timeout: 90000,
  }).catch(() => {});
  await sleep(3000); // SPA: dar tiempo a renderizar

  // Asegurar el formulario COMPLETO. Si hay usuario recordado, muestra solo la clave.
  const userInput = page.locator('#userInput');
  if (!(await userInput.isVisible().catch(() => false))) {
    const cambiar = page.locator('text=Cambiar de usuario').first();
    if (await cambiar.isVisible().catch(() => false)) {
      galiciaState.step = 'Abriendo formulario de usuario...';
      await cambiar.click().catch(() => {});
      await sleep(1500);
    }
  }
  let loginVisible = await userInput.waitFor({ state: 'visible', timeout: 60000 }).then(() => true).catch(() => false);
  if (!loginVisible) {
    // Banco lento: recargar una vez y volver a esperar.
    galiciaState.step = 'El banco está lento, recargando la pantalla de entrada...';
    await page.reload({ waitUntil: 'domcontentloaded', timeout: 90000 }).catch(() => {});
    await sleep(3000);
    const cambiar2 = page.locator('text=Cambiar de usuario').first();
    if (!(await userInput.isVisible().catch(() => false)) && await cambiar2.isVisible().catch(() => false)) {
      await cambiar2.click().catch(() => {});
      await sleep(1500);
    }
    loginVisible = await userInput.waitFor({ state: 'visible', timeout: 60000 }).then(() => true).catch(() => false);
  }
  if (!loginVisible) {
    // Diagnóstico: foto de lo que muestra el banco cuando no aparece el login.
    try {
      fs.mkdirSync('/data/galicia-diag', { recursive: true });
      const foto = `/data/galicia-diag/login-${Date.now()}.png`;
      await page.screenshot({ path: foto, fullPage: true });
      const txt = ((await page.locator('body').innerText({ timeout: 3000 }).catch(() => '')) || '').replace(/\s+/g, ' ').slice(0, 400);
      console.log(`[galicia][LOGIN][FOTO] ${foto} url="${page.url()}" title="${await page.title().catch(() => '')}" texto: ${txt}`);
    } catch {}
    throw new Error('La página de entrada del banco no terminó de cargar (esperé más de 2 minutos). El banco está muy lento: probá de nuevo más tarde.');
  }

  // IMPORTANTE: escribir letra por letra (pressSequentially), NO fill().
  // El SPA mantiene "Ingresar" deshabilitado hasta detectar tipeo real.
  galiciaState.step = `Ingresando usuario ${usuario}...`;
  await userInput.click({ timeout: 8000 });
  await userInput.fill('');
  await userInput.pressSequentially(usuario, { delay: 45, timeout: 20000 });
  if (password) {
    galiciaState.step = 'Ingresando clave...';
    const passField = page.locator('#userPassword');
    await passField.click({ timeout: 8000 });
    await passField.fill('');
    await passField.pressSequentially(password, { delay: 45, timeout: 20000 });
  }
  await sleep(600);
  return page;
}

// Aprieta "Ingresar" y verifica. Devuelve { loggedIn, needsToken, error, url }.
async function galiciaSubmitLogin(page) {
  galiciaState.step = 'Ingresando (apretando "Ingresar")...';
  const btnIngresar = page.getByRole('button', { name: 'Ingresar' }).first();
  try { await btnIngresar.waitFor({ state: 'visible', timeout: 20000 }); } catch {}
  let clicked = false;
  try {
    await btnIngresar.click({ timeout: 30000 });
    clicked = true;
  } catch {
    try { await page.locator('#userPassword').press('Enter'); clicked = true; } catch {}
  }
  if (!clicked) return { error: 'No se pudo apretar "Ingresar" (el botón no se habilitó).' };

  galiciaState.step = 'Verificando ingreso...';
  await page.waitForLoadState('domcontentloaded', { timeout: 30000 }).catch(() => {});
  // Si el banco está lento, salir del login puede tardar más de unos segundos.
  await page.waitForURL((u) => !u.toString().includes('/login'), { timeout: 90000 }).catch(() => {});
  await sleep(4000);

  const url = page.url();
  let visibleText = '';
  try { visibleText = ((await page.locator('body').innerText({ timeout: 3000 })) || '').replace(/\s+/g, ' ').trim(); } catch {}
  const low = visibleText.toLowerCase();
  const stillOnLogin = url.includes('/login');

  const errorHints = ['incorrecta', 'incorrecto', 'inválid', 'invalid', 'bloque', 'no coincide', 'reintent'];
  if (stillOnLogin && errorHints.some((h) => low.includes(h))) {
    return { error: `Ingreso rechazado. El banco dijo: "${visibleText.slice(0, 200)}"`, url };
  }
  const tokenHints = ['token', 'código de verificación', 'codigo de verificacion', 'segundo factor',
    'verificación en dos pasos', 'verificacion en dos pasos', 'ingresá el código', 'ingresa el codigo', 'otp'];
  if (tokenHints.some((h) => low.includes(h))) {
    return { needsToken: true, url };
  }
  if (!stillOnLogin) return { loggedIn: true, url };
  return { error: 'No se pudo confirmar el ingreso (quedó en la pantalla de login).', url };
}

async function runGaliciaLogin({ usuario, password, submit }) {
  const page = await galiciaOpenAndFill(usuario, submit ? password : '');

  if (!submit) {
    galiciaState.step = 'Formulario completado SIN enviar. Mirá la foto.';
    galiciaState.result = { ok: true, submitted: false, url: page.url() };
    await sleep(20000);
    return;
  }

  const r = await galiciaSubmitLogin(page);
  if (r.error) { galiciaState.result = { ok: false, error: r.error, url: r.url }; return; }
  if (r.needsToken) {
    galiciaState.step = 'El banco pidió un código de seguridad.';
    galiciaState.result = { ok: true, submitted: true, loggedIn: false, needsToken: true, url: r.url };
    await sleep(15000);
    return;
  }
  galiciaState.step = '¡Entró! Sesión iniciada.';
  galiciaState.result = { ok: true, submitted: true, loggedIn: true, needsToken: false, url: r.url };
  await sleep(15000);
}

async function runGaliciaMovimientos({ usuario, password }) {
  const page = await galiciaOpenAndFill(usuario, password);
  const r = await galiciaSubmitLogin(page);
  if (r.error) { galiciaState.result = { ok: false, error: r.error, url: r.url }; return; }
  if (r.needsToken) {
    galiciaState.result = { ok: true, loggedIn: false, needsToken: true, url: r.url };
    await sleep(8000);
    return;
  }

  // Abrir el menú de descarga y elegir .CSV.
  // El trigger es un dropdown con clase "download-button" (clase "download-b..." +
  // "brk-dropdown"); las opciones son elementos con title ".CSV"/".PDF"/etc.
  // A veces el banco tarda en dibujar la página de movimientos (queda en blanco):
  // por eso esperamos a que aparezca el botón y, si no aparece, recargamos y
  // probamos una vez más antes de rendirnos.
  const csvOption = page.locator('[title=".CSV"]').first();
  let menuOpen = false;
  for (let intento = 1; intento <= 2 && !menuOpen; intento++) {
    if (intento === 2 && !galiciaQuedaTiempo(150000)) {
      console.log('[galicia][MOV] sin tiempo para reintentar');
      break;
    }
    // Ir a la cuenta y abrir Movimientos.
    galiciaState.step = intento === 1 ? 'Abriendo Cuentas...' : 'El banco no terminó de cargar, reintentando...';
    await page.goto('https://empresas.bancogalicia.com.ar/cuentas', { waitUntil: 'domcontentloaded', timeout: 60000 }).catch(() => {});
    await page.waitForLoadState('networkidle', { timeout: 20000 }).catch(() => {});
    await sleep(3000);

    galiciaState.step = 'Abriendo movimientos de la cuenta...';
    // Click en la primera fila de cuenta (la que tiene "N° ####"). Si falla, navegación directa.
    const cuentaRow = page.locator('text=/N°\\s*\\d{5,}/').first();
    try {
      await cuentaRow.waitFor({ state: 'visible', timeout: 45000 });
      await cuentaRow.click({ timeout: 8000 });
    } catch {
      await page.goto('https://empresas.bancogalicia.com.ar/cuentas/movimientos', { waitUntil: 'domcontentloaded', timeout: 60000 }).catch(() => {});
    }
    await page.waitForLoadState('networkidle', { timeout: 20000 }).catch(() => {});
    await sleep(2000);

    galiciaState.step = 'Abriendo el menú de descarga...';
    await page.locator('[class*="download-b"]').first().waitFor({ state: 'visible', timeout: 60000 }).catch(() => {});
    const triggers = [
      page.locator('[class*="download-b"]').first(),
      page.locator('[class*="brk-dropdown"][class*="download"]').first(),
      page.locator('[class*="brk-dropdown"]').last(),
    ];
    for (const t of triggers) {
      try {
        if (!(await t.isVisible().catch(() => false))) continue;
        await t.click({ timeout: 5000 });
        await sleep(1200);
        if (await csvOption.isVisible().catch(() => false)) { menuOpen = true; break; }
      } catch {}
    }
    console.log(`[galicia][MOV] intento ${intento}: menuOpen=${menuOpen}`);
    if (!menuOpen) {
      // Diagnóstico: foto de lo que ve el robot + texto visible (atravesando shadow DOM,
      // que es donde el banco dibuja todo) para saber qué le tapa o cambia la pantalla.
      try {
        const dir = '/data/galicia-diag';
        fs.mkdirSync(dir, { recursive: true });
        const foto = `${dir}/mov-${Date.now()}-intento${intento}.png`;
        await page.screenshot({ path: foto, fullPage: true }).catch(() => {});
        const info = await page.evaluate(() => {
          const textos = [];
          function walk(root, depth) {
            if (!root || depth > 12) return;
            let nodes;
            try { nodes = root.querySelectorAll('*'); } catch { return; }
            for (const e of nodes) {
              if (e.shadowRoot) walk(e.shadowRoot, depth + 1);
              if (e.children && e.children.length === 0) {
                const t = (e.textContent || '').trim().replace(/\s+/g, ' ');
                if (t && t.length < 80) textos.push(t);
              }
            }
          }
          walk(document, 0);
          return { url: location.href, texto: [...new Set(textos)].join(' · ').slice(0, 1500) };
        });
        console.log(`[galicia][MOV][FOTO] ${foto} url="${info.url}" texto: ${info.texto}`);
      } catch (e) {
        console.log('[galicia][MOV][FOTO] no se pudo:', e?.message);
      }
    }
  }
  if (!menuOpen) {
    // Diagnóstico: dumpear los botones/clickables de la página al log del server
    // para poder identificar el selector correcto del botón de descarga.
    try {
      const diag = await page.evaluate(() => {
        const els = [...document.querySelectorAll('button, [role="button"], a, [class*="download" i], [class*="descarg" i]')];
        return els.slice(0, 80).map((e, i) => {
          const t = (e.innerText || '').trim().replace(/\s+/g, ' ').slice(0, 22);
          const al = e.getAttribute('aria-label') || '';
          const ti = e.getAttribute('title') || '';
          const id = e.id || '';
          const cl = (typeof e.className === 'string' ? e.className : '').slice(0, 40);
          const svg = e.querySelector('svg') ? 'SVG' : '';
          return `#${i}[${[t, al && 'aria:' + al, ti && 'title:' + ti, id && 'id:' + id, svg, cl].filter(Boolean).join(' | ')}]`;
        }).join('\n');
      });
      console.log('[galicia][DIAG] botones en /cuentas/movimientos:\n' + diag);
    } catch (e) {
      console.log('[galicia][DIAG] no se pudo dumpear la página:', e?.message);
    }
    galiciaState.result = { ok: false, loggedIn: true, error: 'Entré y llegué a movimientos, pero no encontré el botón de descarga CSV. Hay que ajustar el selector.', url: page.url() };
    await sleep(12000);
    return;
  }

  galiciaState.step = 'Descargando CSV...';
  let csvBase64 = null;
  try {
    const downloadPromise = page.waitForEvent('download', { timeout: 90000 });
    await csvOption.click({ timeout: 5000 });
    const download = await downloadPromise;
    const filePath = await download.path();
    const buf = fs.readFileSync(filePath);
    csvBase64 = buf.toString('base64');
    // Diagnóstico: nombre del archivo + primeras líneas, al log del server.
    try {
      const nombre = download.suggestedFilename();
      const preview = buf.toString('utf8').slice(0, 800).replace(/\n/g, ' \\n ');
      console.log(`[galicia][CSV] archivo="${nombre}" bytes=${buf.length} preview: ${preview}`);
    } catch {}
  } catch (err) {
    galiciaState.result = { ok: false, loggedIn: true, error: 'No se pudo descargar el CSV: ' + (err?.message || err), url: page.url() };
    await sleep(10000);
    return;
  }

  galiciaState.step = '¡Movimientos descargados!';
  galiciaState.result = { ok: true, loggedIn: true, csvBase64, url: page.url() };
  await sleep(4000);
}

// Baja el listado de cheques de un tipo (recibidos/emitidos/endosados) en .XLS.
// Navega a /cheques/{tipo}, abre el menú de descarga (flechita ⬇ arriba del "Listado")
// y elige "Detalle de cheques en .XLS". Devuelve base64 o null (y empuja el motivo a errores[]).
// 20/11/2026: si la cuenta nunca tuvo cheques de ese tipo, el banco muestra "Todavía no
// recibiste/emitiste/endosaste cheques" y deja el botón de descarga gris. Eso NO es un error:
// lo anotamos en `vacios` y devolvemos null sin quejarnos.
async function galiciaChequesListadoVacio(page) {
  return await page.getByText(/Todav[ií]a no (recibiste|emitiste|endosaste) cheques/i).first().isVisible().catch(() => false);
}

async function galiciaBajarChequesXls(page, tipo, errores, vacios = []) {
  galiciaState.step = `Abriendo cheques ${tipo}...`;
  await page.goto(`https://empresas.bancogalicia.com.ar/cheques/${tipo}`, { waitUntil: 'domcontentloaded', timeout: 60000 }).catch(() => {});
  // Esperar a que el listado (micro-frontend Backbase) termine de cargar.
  await page.waitForLoadState('networkidle', { timeout: 20000 }).catch(() => {});
  await sleep(6000);
  // Esperar a que aparezca el texto "Listado" (o la tabla) antes de buscar el botón.
  await page.getByText('Listado', { exact: false }).first().waitFor({ state: 'visible', timeout: 45000 }).catch(() => {});
  await sleep(1500);

  if (await galiciaChequesListadoVacio(page)) {
    console.log(`[galicia][CHEQUES] ${tipo}: el banco dice que no hay cheques (botón gris) → nada que bajar`);
    vacios.push(tipo);
    return null;
  }

  // La opción del menú es un texto "Detalle de cheques en .XLS".
  const xlsOption = page.locator('text=/Detalle de cheques en \\.XLS/i').first();

  // A veces el banco deja la página en blanco (no termina de cargar): si no aparece
  // el menú, recargamos y probamos una vez más.
  let menuOpen = false, triggerUsado = -1;
  for (let intentoMenu = 1; intentoMenu <= 2 && !menuOpen; intentoMenu++) {
    if (intentoMenu === 2) {
      if (!galiciaQuedaTiempo(120000)) { console.log(`[galicia][CHEQUES] ${tipo}: sin tiempo para reintentar`); break; }
      galiciaState.step = `El banco no terminó de cargar cheques ${tipo}, reintentando...`;
      await page.goto(`https://empresas.bancogalicia.com.ar/cheques/${tipo}`, { waitUntil: 'domcontentloaded', timeout: 60000 }).catch(() => {});
      await page.waitForLoadState('networkidle', { timeout: 20000 }).catch(() => {});
      await sleep(4000);
      await page.getByText('Listado', { exact: false }).first().waitFor({ state: 'visible', timeout: 45000 }).catch(() => {});
      await sleep(1500);
    }
    galiciaState.step = `Abriendo el menú de descarga (${tipo})...`;
    // Playwright pierce shadow DOM en sus locators; probamos varios candidatos.
    const triggers = [
      page.getByRole('button', { name: /descargar/i }).first(),
      page.locator('[aria-label*="escargar"]').first(),
      page.locator('[title*="escargar"]').first(),
      page.locator('[class*="download"]').first(),
      page.locator('[data-testid*="download" i]').first(),
      page.locator('[class*="brk-dropdown"]').last(),
    ];
    for (let ti = 0; ti < triggers.length; ti++) {
      const t = triggers[ti];
      try {
        if (!(await t.isVisible().catch(() => false))) continue;
        await t.click({ timeout: 5000 });
        await sleep(1200);
        if (await xlsOption.isVisible().catch(() => false)) { menuOpen = true; triggerUsado = ti; break; }
      } catch {}
    }
    console.log(`[galicia][CHEQUES] ${tipo}: menuOpen=${menuOpen} triggerUsado=${triggerUsado} (intento ${intentoMenu})`);
    if (!menuOpen) {
      try {
        fs.mkdirSync('/data/galicia-diag', { recursive: true });
        const foto = `/data/galicia-diag/cheques-${tipo}-${Date.now()}-intento${intentoMenu}.png`;
        await page.screenshot({ path: foto, fullPage: true });
        console.log(`[galicia][CHEQUES][FOTO] ${foto}`);
      } catch {}
    }
  }
  if (!menuOpen && await galiciaChequesListadoVacio(page)) {
    console.log(`[galicia][CHEQUES] ${tipo}: sin cheques (lo vi después de reintentar) → nada que bajar`);
    vacios.push(tipo);
    return null;
  }
  if (!menuOpen) {
    // Diagnóstico shadow-DOM + iframe aware: recorre shadow roots e iframes accesibles
    // y lista los clickeables (Backbase esconde los botones en shadow DOM, por eso un
    // querySelectorAll normal devolvía vacío).
    try {
      const diag = await page.evaluate(() => {
        const out = [];
        let iframeCount = 0, xoIframes = 0;
        function desc(e) {
          const tag = e.tagName ? e.tagName.toLowerCase() : '?';
          const role = (e.getAttribute && e.getAttribute('role')) || '';
          const cls = (typeof e.className === 'string' ? e.className : ((e.getAttribute && e.getAttribute('class')) || ''));
          const txt = (e.innerText || e.textContent || '').trim().replace(/\s+/g, ' ').slice(0, 26);
          const al = (e.getAttribute && e.getAttribute('aria-label')) || '';
          const ti = (e.getAttribute && e.getAttribute('title')) || '';
          const tid = (e.getAttribute && (e.getAttribute('data-testid') || e.getAttribute('data-test'))) || '';
          const svg = (e.querySelector && e.querySelector('svg')) ? 'SVG' : '';
          return `${tag}${role ? '[' + role + ']' : ''}{${[txt, al && 'aria:' + al, ti && 'title:' + ti, tid && 'tid:' + tid, svg, cls && 'cls:' + cls.slice(0, 34)].filter(Boolean).join(' | ')}}`;
        }
        function walk(root, depth) {
          if (!root || depth > 10) return;
          let nodes;
          try { nodes = root.querySelectorAll('*'); } catch { return; }
          for (const e of nodes) {
            const tag = e.tagName ? e.tagName.toLowerCase() : '';
            const role = (e.getAttribute && e.getAttribute('role')) || '';
            const cls = (typeof e.className === 'string' ? e.className : ((e.getAttribute && e.getAttribute('class')) || ''));
            const clicky = tag === 'button' || tag === 'a' || role === 'button'
              || /download|descarg|dropdown|export/i.test(cls)
              || ((e.querySelector && e.querySelector('svg')) && (tag.includes('-') || role === 'button'));
            if (clicky && out.length < 140) out.push(desc(e));
            if (e.shadowRoot) walk(e.shadowRoot, depth + 1);
            if (tag === 'iframe') {
              iframeCount++;
              try { if (e.contentDocument) walk(e.contentDocument, depth + 1); else xoIframes++; }
              catch { xoIframes++; }
            }
          }
        }
        walk(document, 0);
        return { url: location.href, title: document.title, bodyLen: (document.body ? (document.body.innerText || '').length : 0), iframeCount, xoIframes, count: out.length, items: out };
      });
      console.log(`[galicia][DIAG2] /cheques/${tipo} url="${diag.url}" title="${diag.title}" bodyLen=${diag.bodyLen} iframes=${diag.iframeCount}(x-origin ${diag.xoIframes}) clickables=${diag.count}\n` + diag.items.join('\n'));
    } catch (e) {
      console.log(`[galicia][DIAG2] no se pudo dumpear /cheques/${tipo}:`, e?.message);
    }
    errores.push(`${tipo}: no encontré el botón de descarga .XLS`);
    return null;
  }

  galiciaState.step = `Descargando cheques ${tipo} (.XLS)...`;
  const context = page.context();

  // Intentamos hasta 2 veces. La descarga puede llegar por la página principal O por
  // una pestaña nueva (popup) que abre el banco → escuchamos ambas + diálogos.
  for (let intento = 1; intento <= 2; intento++) {
    let captured = null;
    let extra = '';
    const pagesBefore = context.pages().length;

    const onDownload = (d) => { if (!captured) captured = d; };
    const onNewPage = (np) => {
      try { extra += ` popup(${(np.url() || '').slice(0, 50)})`; np.on('download', onDownload); } catch {}
    };
    const onDialog = async (dlg) => {
      try { extra += ` dialog("${(dlg.message() || '').slice(0, 50)}")`; await dlg.accept(); } catch {}
    };
    page.on('download', onDownload);
    context.on('page', onNewPage);
    page.on('dialog', onDialog);

    try {
      await xlsOption.click({ timeout: 6000, force: intento === 2 }).catch(async () => {
        await xlsOption.evaluate((el) => (el.closest('button,[role="menuitem"],a,li') || el).click()).catch(() => {});
      });
    } catch {}

    // Si el listado tiene varias páginas, el banco abre el modal "Seleccioná el tipo de
    // descarga" (Solo esta página / Todas las páginas). Elegimos "Todas las páginas" +
    // Continuar para bajar TODOS los cheques, no solo la página visible. Si no aparece
    // (listado de 1 sola página, como suele ser Recibidos), la descarga baja directo.
    try {
      const todas = page.getByText('Todas las páginas', { exact: false }).first();
      if (await todas.isVisible({ timeout: 4000 }).catch(() => false)) {
        console.log(`[galicia][CHEQUES] ${tipo}: modal de descarga → elijo "Todas las páginas"`);
        await todas.click().catch(async () => {
          await todas.evaluate((el) => (el.closest('label,li,div,button') || el).click()).catch(() => {});
        });
        await sleep(500);
        const cont = page.getByRole('button', { name: /continuar/i }).first();
        await cont.click({ timeout: 5000 }).catch(() => {});
      }
    } catch {}

    // Esperar a que aparezca la descarga (de la página o de un popup).
    const t0 = Date.now();
    while (!captured && Date.now() - t0 < 60000) { await sleep(1000); }

    try { page.off('download', onDownload); } catch {}
    try { context.off('page', onNewPage); } catch {}
    try { page.off('dialog', onDialog); } catch {}

    if (captured) {
      try {
        const filePath = await captured.path();
        const buf = fs.readFileSync(filePath);
        const nombre = captured.suggestedFilename();
        console.log(`[galicia][CHEQUES] tipo=${tipo} OK archivo="${nombre}" bytes=${buf.length} (intento ${intento})`);
        return buf.toString('base64');
      } catch (e) {
        console.log(`[galicia][CHEQUES] ${tipo}: descarga capturada pero falló al leer (${e?.message})`);
      }
    }

    const pagesAfter = context.pages().length;
    console.log(`[galicia][CHEQUES] ${tipo}: intento ${intento} SIN descarga. pagesBefore=${pagesBefore} pagesAfter=${pagesAfter}${extra}`);

    if (intento === 2) {
      // Diagnóstico: ¿apareció un modal/config al clickear? Dump del texto visible + clickables.
      try {
        const diag = await page.evaluate(() => {
          const out = [];
          function walk(root, depth) {
            if (!root || depth > 10) return;
            let nodes; try { nodes = root.querySelectorAll('*'); } catch { return; }
            for (const e of nodes) {
              const tag = e.tagName ? e.tagName.toLowerCase() : '';
              const role = (e.getAttribute && e.getAttribute('role')) || '';
              const txt = (e.innerText || e.textContent || '').trim().replace(/\s+/g, ' ').slice(0, 34);
              if ((tag === 'button' || tag === 'a' || role === 'menuitem' || role === 'button' || role === 'dialog') && txt && out.length < 50)
                out.push(`${tag}${role ? '[' + role + ']' : ''}{${txt}}`);
              if (e.shadowRoot) walk(e.shadowRoot, depth + 1);
            }
          }
          walk(document, 0);
          const body = (document.body ? (document.body.innerText || '') : '').replace(/\s+/g, ' ').slice(0, 2500);
          return 'BODY: ' + body + '\nCLICKABLES:\n' + out.join('\n');
        });
        console.log(`[galicia][DIAG3] ${tipo} tras click .XLS:\n` + diag);
      } catch {}
      errores.push(`${tipo}: no se pudo descargar (timeout de descarga)`);
      return null;
    }

    // Reintento: recargar el listado y reabrir el menú.
    await sleep(1500);
    await page.goto(`https://empresas.bancogalicia.com.ar/cheques/${tipo}`, { waitUntil: 'domcontentloaded', timeout: 30000 }).catch(() => {});
    await page.waitForLoadState('networkidle', { timeout: 20000 }).catch(() => {});
    await sleep(5000);
    for (const t of triggers) {
      try {
        if (!(await t.isVisible().catch(() => false))) continue;
        await t.click({ timeout: 5000 });
        await sleep(1200);
        if (await xlsOption.isVisible().catch(() => false)) break;
      } catch {}
    }
  }
  return null;
}

async function runGaliciaCheques({ usuario, password }) {
  const page = await galiciaOpenAndFill(usuario, password);
  const r = await galiciaSubmitLogin(page);
  if (r.error) { galiciaState.result = { ok: false, error: r.error, url: r.url }; return; }
  if (r.needsToken) {
    galiciaState.result = { ok: true, loggedIn: false, needsToken: true, url: r.url };
    await sleep(8000);
    return;
  }

  const errores = [];
  const vacios = [];
  const recibidosB64 = await galiciaBajarChequesXls(page, 'recibidos', errores, vacios);
  const emitidosB64 = await galiciaBajarChequesXls(page, 'emitidos', errores, vacios);
  const endosadosB64 = await galiciaBajarChequesXls(page, 'endosados', errores, vacios);

  const algo = recibidosB64 || emitidosB64 || endosadosB64;
  if (!algo && errores.length === 0 && vacios.length > 0) {
    // La cuenta no tiene cheques de ningún tipo: lectura OK con 0 cheques.
    galiciaState.step = 'Esta cuenta no tiene cheques';
    galiciaState.result = { ok: true, loggedIn: true, chequesVacios: true, chequesErrores: [], url: page.url() };
    await sleep(4000);
    return;
  }
  if (!algo) {
    galiciaState.result = {
      ok: false, loggedIn: true,
      error: 'Entré pero no pude bajar ningún listado de cheques. ' + errores.join(' · '),
      url: page.url(),
    };
    await sleep(12000);
    return;
  }

  galiciaState.step = '¡Cheques descargados!';
  galiciaState.result = {
    ok: true, loggedIn: true,
    chequesRecibidosB64: recibidosB64,
    chequesEmitidosB64: emitidosB64,
    chequesEndosadosB64: endosadosB64,
    chequesErrores: errores,
    url: page.url(),
  };
  await sleep(4000);
}

// ============================================================
// SHELL FLOTA — login (usuario + clave) + token OTP por mail (leído por IMAP
// del Gmail ya conectado) + lectura del "Saldo disponible". Mismo patrón que
// Galicia; la pieza nueva es leer el código del mail solo.
// ============================================================

const shellState = {
  browser: null, context: null, page: null,
  running: false, step: 'Iniciando...', result: null, startedAt: null,
};

async function closeShellBrowserSafely() {
  try { if (shellState.page && !shellState.page.isClosed()) await shellState.page.close().catch(() => {}); } catch {}
  try { if (shellState.context) await shellState.context.close().catch(() => {}); } catch {}
  try { if (shellState.browser) await shellState.browser.close().catch(() => {}); } catch {}
  shellState.page = null; shellState.context = null; shellState.browser = null;
}

// POST /shell/saldo/start - body: { usuario, password, gmailUser, gmailPass }
app.post('/shell/saldo/start', async (req, res) => {
  if (shellState.running) return res.status(409).json({ error: 'Ya hay una operación de Shell en curso' });
  const { usuario, password, gmailUser, gmailPass } = req.body || {};
  if (!usuario || !password) return res.status(400).json({ error: 'Faltan usuario y/o clave de Shell' });
  if (!gmailUser || !gmailPass) return res.status(400).json({ error: 'Falta la conexión de mail (Gmail) para leer el token' });
  shellState.running = true; shellState.step = 'Iniciando...'; shellState.result = null; shellState.startedAt = Date.now();
  res.json({ ok: true });

  runShellSaldo({ usuario, password, gmailUser, gmailPass })
    .catch(async (err) => { console.error('[shell] error inesperado:', err); shellState.result = { ok: false, error: err?.message || 'Error desconocido' }; })
    .finally(async () => {
      await closeShellBrowserSafely();
      shellState.running = false;
      if (!shellState.result) shellState.result = { ok: false, error: 'Operación interrumpida' };
      shellState.step = shellState.result?.ok ? 'Listo' : 'Error';
    });
});

app.get('/shell/test/status', (req, res) => {
  res.json({ running: shellState.running, step: shellState.step, result: shellState.result });
});

app.get('/shell/test/screenshot', async (req, res) => {
  try {
    if (!shellState.page || shellState.page.isClosed()) return res.status(404).send('Sin página activa');
    const buffer = await shellState.page.screenshot({ type: 'png', fullPage: false }).catch(() => null);
    if (!buffer) return res.status(404).send('No se pudo capturar');
    res.set('Content-Type', 'image/png'); res.set('Cache-Control', 'no-cache, no-store, must-revalidate');
    res.send(buffer);
  } catch (err) { res.status(500).send('Error: ' + err.message); }
});

// Lee el último token OTP de Shell desde Gmail por IMAP. Pollea hasta ~90s.
async function leerOtpShellDesdeGmail(gmailUser, gmailPass, sinceEpochMs) {
  const { ImapFlow } = require('imapflow');
  let simpleParser;
  try { simpleParser = require('mailparser').simpleParser; } catch { simpleParser = null; }

  const esCodigo = (t) => t && t.length === 6 && /[A-Z]/.test(t) && /[0-9]/.test(t);
  const extraerCodigo = (txt) => {
    if (!txt) return null;
    // Sacar colores hex (#3B3D40) para que no se confundan con el token.
    const T = txt.toUpperCase().replace(/#\s*[0-9A-F]{3,8}\b/g, ' ');
    // El código de Shell viene ESPACIADO ("J O N R Q 5"), justo después de "(OTP):".
    // Estrategia: ubicar la palabra clave, tomar lo que sigue, sacar TODO lo no-alfanumérico
    // (junta las letras espaciadas) y quedarnos con los primeros 6 caracteres.
    const kws = ['(OTP)', 'OTP)', 'OTP', 'UN SOLO USO', 'SOLO USO', 'CODIGO TOKEN', 'CÓDIGO TOKEN', 'VERIFICACION', 'VERIFICACIÓN'];
    for (const kw of kws) {
      const pos = T.indexOf(kw);
      if (pos < 0) continue;
      const after = T.slice(pos + kw.length, pos + kw.length + 60).replace(/[^A-Z0-9]/g, '');
      const cand = after.slice(0, 6);
      // 02/12/2026: justo después de "(OTP)" el código puede venir SOLO con letras (FAQHTT)
      // o solo con números; antes exigíamos mezcla y el robot descartaba el mail.
      if ((kw === '(OTP)' || kw === 'OTP)') && cand.length === 6) return cand;
      if (esCodigo(cand)) return cand;
    }
    // Fallback: token contiguo de 6 (letra+dígito).
    const tokens = T.match(/\b[A-Z0-9]{6}\b/g) || [];
    return tokens.find(esCodigo) || null;
  };

  const client = new ImapFlow({ host: 'imap.gmail.com', port: 993, secure: true, auth: { user: gmailUser, pass: gmailPass }, logger: false });
  await client.connect();
  // 20/11/2026: además de la Bandeja de entrada, buscar en "Todos" y en Spam (a veces Gmail lo
  // archiva o lo marca como spam y el robot se rendía con "no llegó el código").
  let carpetas = ['INBOX'];
  try {
    const boxes = await client.list();
    for (const b of boxes) if (b.specialUse === '\\All' || b.specialUse === '\\Junk') carpetas.push(b.path);
  } catch {}
  let code = null;
  const hasta = Date.now() + 200000; // 20/11/2026: ~3 min y pico (antes ~90 s); la API espera hasta 6 min
  try {
    for (let intento = 0; Date.now() < hasta && !code; intento++) {
     for (const carpeta of carpetas) {
      if (code) break;
      let lock;
      try { lock = await client.getMailboxLock(carpeta); } catch { continue; }
      try {
        // 02/12/2026: Gmail evalúa el SINCE (solo fecha) en otro huso: de 21 a 05 AR un "desde hoy UTC"
        // le dejaba afuera el mail recién llegado. Pedimos 2 días y filtramos por hora exacta más abajo.
        const desde = new Date(sinceEpochMs - 2 * 86400000);
        let ids = [];
        try { ids = await client.search({ from: 'shellflota', since: desde }, { uid: true }); } catch {}
        if (ids && ids.length) {
          // Pueden acumularse varios mails de token en la casilla. Elegimos el MÁS NUEVO
          // que haya llegado DESPUÉS de este login (descarta OTP de intentos anteriores).
          let mejor = null;
          for (const uid of ids.slice(-8)) {
            const m = await client.fetchOne(uid, { source: true, internalDate: true }, { uid: true });
            if (!m || !m.internalDate) continue;
            if (m.internalDate.getTime() < sinceEpochMs - 20000) continue; // OTP viejo → descartar
            if (!mejor || m.internalDate > mejor.internalDate) mejor = m;
          }
          if (mejor && mejor.source) {
            let contenido = '';
            if (simpleParser) {
              try {
                const p = await simpleParser(mejor.source);
                let htmlLimpio = '';
                if (p.html) {
                  htmlLimpio = p.html
                    .replace(/<style[\s\S]*?<\/style>/gi, ' ')
                    .replace(/style\s*=\s*"[^"]*"/gi, ' ')
                    .replace(/#\s*[0-9a-fA-F]{3,8}\b/g, ' ')
                    .replace(/<[^>]+>/g, ' ');
                }
                contenido = (p.text || '') + '  ⁣  ' + htmlLimpio + '  ' + (p.subject || '');
              } catch {}
            }
            if (!contenido) contenido = mejor.source.toString().replace(/#\s*[0-9a-fA-F]{3,8}\b/g, ' ');
            const c = extraerCodigo(contenido);
            if (c) { console.log('[shell][OTP] código extraído (' + carpeta + ', mail ' + mejor.internalDate.toISOString() + ', a los ' + Math.round((Date.now() - sinceEpochMs) / 1000) + ' s):', c); code = c; }
          }
        }
      } finally { lock.release(); }
     }
      if (!code) await sleep(4500);
    }
    if (!code) console.log('[shell][OTP] sin mail de Shell después de ' + Math.round((Date.now() - sinceEpochMs) / 1000) + ' s (busqué en ' + carpetas.join(', ') + ')');
  } finally { await client.logout().catch(() => {}); }
  return code;
}

async function dumpShellDiag(page, etiqueta) {
  try {
    const diag = await page.evaluate(() => {
      const els = [...document.querySelectorAll('input, button, a, [role="button"]')];
      return els.slice(0, 60).map((e, i) => {
        // No dumpear valores tipeados (evita loguear clave/código): solo texto de botones/links.
        const esInputDato = e.tagName === 'INPUT' && e.type !== 'submit' && e.type !== 'button';
        const t = esInputDato ? '' : (e.innerText || e.value || '').trim().replace(/\s+/g, ' ').slice(0, 20);
        return `#${i}[${[e.tagName, e.type && 'type:' + e.type, e.id && 'id:' + e.id, e.name && 'name:' + e.name, e.placeholder && 'ph:' + e.placeholder, t].filter(Boolean).join(' | ')}]`;
      }).join('\n');
    });
    console.log(`[shell][DIAG ${etiqueta}] url=${page.url()}\n${diag}`);
  } catch (e) { console.log('[shell][DIAG] no pude dumpear:', e?.message); }
}

async function runShellSaldo({ usuario, password, gmailUser, gmailPass }) {
  shellState.step = 'Abriendo navegador...';
  const browser = await chromium.launch({ headless: true, args: ['--no-sandbox', '--disable-dev-shm-usage', '--disable-blink-features=AutomationControlled'] });
  const context = await browser.newContext({ userAgent: 'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36', viewport: { width: 1280, height: 800 } });
  const page = await context.newPage();
  shellState.browser = browser; shellState.context = context; shellState.page = page;

  shellState.step = 'Abriendo login de Shell Flota...';
  await page.goto('https://shellflota.mundonectar.com/GeneralLogin/Login.aspx', { waitUntil: 'domcontentloaded', timeout: 40000 });
  await sleep(2500);

  shellState.step = 'Ingresando usuario y clave...';
  // Selectores exactos de Shell (ASP.NET): #UserName + #frmLogin_Password + #LoginImageButton (ENTRAR).
  const userField = page.locator('#UserName');
  const passField = page.locator('#frmLogin_Password');
  try {
    await userField.click({ timeout: 8000 }); await userField.fill(''); await userField.pressSequentially(usuario, { delay: 40 });
    await passField.click({ timeout: 8000 }); await passField.fill(''); await passField.pressSequentially(password, { delay: 40 });
  } catch (e) {
    await dumpShellDiag(page, 'login');
    shellState.result = { ok: false, error: 'No encontré los campos de usuario/clave de Shell. Hay que ajustar el selector.' }; await sleep(12000); return;
  }

  const loginAt = Date.now();
  shellState.step = 'Ingresando (ENTRAR)...';
  const btnEntrar = page.locator('#LoginImageButton');
  try { await btnEntrar.click({ timeout: 8000 }); }
  catch { try { await passField.press('Enter'); } catch {} }
  await sleep(4000);

  let txt = ''; try { txt = ((await page.locator('body').innerText({ timeout: 3000 })) || '').toLowerCase(); } catch {}
  if (txt.includes('incorrecta') || txt.includes('incorrecto') || txt.includes('bloquear')) {
    shellState.result = { ok: false, error: 'Shell rechazó el usuario o la clave.' }; await sleep(8000); return;
  }

  shellState.step = 'Esperando el token en el mail...';
  await dumpShellDiag(page, 'otp');
  let code = null;
  try { code = await leerOtpShellDesdeGmail(gmailUser, gmailPass, loginAt); }
  catch (e) { shellState.result = { ok: false, error: 'No pude leer el mail (IMAP): ' + (e?.message || e) }; await sleep(10000); return; }
  if (!code) {
    // 20/11/2026: dejar anotado qué mostraba Shell, para saber si llegó a pedir el código.
    try {
      const t = ((await page.locator('body').innerText({ timeout: 3000 })) || '').replace(/\s+/g, ' ').slice(0, 400);
      const ocultos = await page.evaluate(() => ['showToken', 'showMessage', 'secondsOtp', 'wrongPassword'].map(i => i + '=' + (document.getElementById(i)?.value ?? '')).join(' '));
      console.log('[shell][SIN-CODIGO] ' + ocultos + ' | pantalla: ' + t);
    } catch {}
    shellState.result = { ok: false, error: 'No llegó (o no pude leer) el código del mail en el tiempo esperado.' }; await sleep(10000); return;
  }

  shellState.step = 'Ingresando el código del mail...';
  // Shell pide el código en 6 casillas separadas: #otp1..#otp6, un carácter cada una.
  const chars = code.split('');
  try {
    await page.locator('#otp1').waitFor({ state: 'visible', timeout: 10000 });
    for (let i = 0; i < 6; i++) {
      const box = page.locator(`#otp${i + 1}`);
      await box.click({ timeout: 5000 });
      await box.fill('');
      await box.pressSequentially(chars[i] || '', { delay: 80 });
    }
  } catch {
    await dumpShellDiag(page, 'otp-fields');
    shellState.result = { ok: false, error: `Leí el código (${code}) pero no pude escribirlo en las casillas. Ajustar.` }; await sleep(10000); return;
  }
  // Confirmar con el mismo botón ENTRAR.
  try { await page.locator('#LoginImageButton').click({ timeout: 6000 }); } catch { try { await page.locator('#otp6').press('Enter'); } catch {} }
  await page.waitForLoadState('domcontentloaded', { timeout: 30000 }).catch(() => {});
  await sleep(6000);

  // ¿Rechazó el token? (seguimos en Login.aspx con mensaje)
  let txt2 = ''; try { txt2 = ((await page.locator('body').innerText({ timeout: 3000 })) || '').toLowerCase(); } catch {}
  if (page.url().includes('Login.aspx') && (txt2.includes('incorrecto') || txt2.includes('inválid') || txt2.includes('invalid') || txt2.includes('venci') || txt2.includes('expir'))) {
    shellState.result = { ok: false, error: `El código (${code}) no fue aceptado (¿venció o mal leído?).` }; await sleep(10000); return;
  }

  shellState.step = 'Buscando el saldo disponible...';
  await sleep(2500);
  let saldoText = null;
  const leerDisponible = async () => {
    const cuerpo = (await page.locator('body').innerText({ timeout: 3000 }).catch(() => '')) || '';
    const m = cuerpo.match(/Disponible[^0-9\-]*([\-]?\$?\s*[\d][\d.,]*)/i);
    return m ? m[1].replace(/[\$\s]/g, '') : null;
  };
  try {
    // "Saldo Cuenta" (#btnBalance) vive en el menú de usuario. Disparamos su handler
    // directo por JS (funciona aunque el menú esté colapsado).
    try { await page.evaluate(() => { const b = document.getElementById('btnBalance'); if (b) b.click(); }); } catch {}
    await sleep(2500);
    saldoText = await leerDisponible();
    if (!saldoText) {
      // Plan B: abrir el menú de usuario (email/avatar) y clickear visible.
      const trg = page.locator('a:has-text("intervent"), [class*="avatar"], [class*="user"]').first();
      try { if (await trg.isVisible().catch(() => false)) { await trg.click({ timeout: 3000 }).catch(() => {}); await sleep(800); } } catch {}
      await page.locator('#btnBalance').click({ timeout: 4000, force: true }).catch(() => {});
    }
    for (let i = 0; i < 8 && !saldoText; i++) { await sleep(1500); saldoText = await leerDisponible(); }
  } catch {}

  if (!saldoText) {
    // Log del contexto para ajustar sin ir a ciegas.
    try {
      const cuerpo = (await page.locator('body').innerText({ timeout: 3000 }).catch(() => '')) || '';
      const low = cuerpo.toLowerCase();
      const idx = low.indexOf('disponible') >= 0 ? low.indexOf('disponible') : low.indexOf('saldo');
      const snip = idx >= 0 ? cuerpo.slice(Math.max(0, idx - 40), idx + 90) : ('NO aparece disponible/saldo. Inicio: ' + cuerpo.replace(/\s+/g, ' ').slice(0, 220));
      console.log('[shell][SALDO] no leí el número. Contexto:', snip.replace(/\s+/g, ' '));
    } catch {}
    await dumpShellDiag(page, 'saldo');
    shellState.result = { ok: true, loggedIn: true, saldo: null, error: 'Entré y usé el token, pero no pude leer el número del saldo. Ajustar selector (ver diagnóstico).' };
    await sleep(12000); return;
  }

  shellState.step = '¡Saldo leído! Leyendo las cargas...';
  let cargas = null;
  try { cargas = await leerCargasShell(page); }
  catch (e) { console.log('[shell][CARGAS] error:', e?.message || e); }
  shellState.step = '¡Listo!';
  shellState.result = { ok: true, loggedIn: true, saldo: saldoText, cargas };
  await sleep(2000);
}

// 18/11/2026: cargas de combustible del "Reporte transaccional" (últimos 30 días, período por
// defecto de Shell). La grilla viene agrupada por patente y PLEGADA: hay que desplegar cada grupo.
// Devuelve null si no se pudo leer (para no confundir con "no hubo cargas" = []).
async function leerCargasShell(page) {
  await page.goto('https://shellflota.mundonectar.com/App/TransReport.aspx?c=1', { waitUntil: 'domcontentloaded', timeout: 40000 });
  await sleep(4000);
  // El reporte NO se llena solo: hay que tocar FILTRAR (#btnRefresh, período por defecto = últimos 30 días).
  try { await page.evaluate(() => { const b = document.getElementById('btnRefresh'); if (b) b.click(); }); } catch {}
  // Tarda ~45-60 s: esperamos los renglones "PATENTE : N TRANSACCIONES" o "No hay datos" bajo "DETALLE DE CONSUMO".
  let estado = null;
  for (let i = 0; i < 60 && !estado; i++) {
    await sleep(1500);
    const t = (await page.locator('body').innerText({ timeout: 3000 }).catch(() => '')) || '';
    if (/:\s*\d+\s+TRANSACCIONES/i.test(t)) estado = 'datos';
    else if (/DETALLE DE CONSUMO/i.test(t) && /No hay datos para mostrar/i.test(t)) estado = 'vacio';
  }
  if (!estado) { console.log('[shell][CARGAS] el reporte no terminó de cargar'); return null; }
  if (estado === 'vacio') return [];

  const leerFilas = () => page.evaluate(() =>
    [...document.querySelectorAll('tr')]
      .map(r => [...r.querySelectorAll('td')].map(c => (c.innerText || '').trim()))
      .filter(c => c.length >= 25));
  const gruposDePatente = async () => {
    const t = (await page.locator('body').innerText({ timeout: 3000 }).catch(() => '')) || '';
    // Renglones "AG224QN : 10 TRANSACCIONES" (el de la empresa lleva paréntesis y se descarta).
    return [...t.matchAll(/^\s*([A-Z0-9]{5,10})\s*:\s*(\d+)\s+TRANSACCIONES/gim)].map(m => ({ placa: m[1].toUpperCase(), n: +m[2] }));
  };

  const grupos = await gruposDePatente();
  for (const g of grupos) {
    const filas = await leerFilas();
    if (filas.some(c => c.includes(g.placa))) continue; // ya desplegado
    // Encabezado del grupo: <tr class="group-header row-level-2"> … <strong>AG224QN</strong> : 10 Transacciones.
    // El clic que despliega es sobre el <strong> (sobre el <td> no hace nada).
    const ok = await page.evaluate((placa) => {
      const tr = [...document.querySelectorAll('tr.group-header')].find(e => new RegExp('^\\s*' + placa + '\\s*:', 'i').test(e.innerText || ''));
      const el = tr && (tr.querySelector('strong') || tr.querySelector('td'));
      if (el) { el.click(); return true; }
      return false;
    }, g.placa).catch(() => false);
    if (!ok) { console.log('[shell][CARGAS] no encontré el grupo', g.placa); continue; }
    for (let i = 0; i < 10; i++) { await sleep(700); if ((await leerFilas()).some(c => c.includes(g.placa))) break; }
  }

  const num = (s) => { const v = parseFloat(String(s || '').replace(/,/g, '')); return isNaN(v) ? null : v; };
  const out = [];
  for (const c of await leerFilas()) {
    // Columnas fijas del reporte (30). Si la grilla agrega celdas de sangría adelante, se corre el inicio.
    const o = c.length - 30;
    if (o < 0) continue;
    const x = (i) => c[o + i] || '';
    const fecha = x(11), hora = x(12);
    if (!/^\d{2}\/\d{2}\/\d{4}$/.test(fecha) || !/^\d{1,2}:\d{2}/.test(hora)) continue;
    out.push({
      placa: x(1), tarjeta: x(2), marca: x(3), modelo: x(4), estacion: x(7), transaccion: x(8), producto: x(10),
      fecha, hora, precio: num(x(13)), referencia: x(14), odometro: num(x(17)), conductor: x(20),
      litros: num(x(21)), importe: num(x(22)), saldoDespues: num(x(28)),
    });
  }
  const esperadas = grupos.reduce((a, g) => a + g.n, 0);
  console.log(`[shell][CARGAS] leídas ${out.length} de ${esperadas} (${grupos.map(g => g.placa + ':' + g.n).join(' ')})`);
  return out;
}

// ============================================================
// 2026-11-29: WHATSAPP EN VIVO.
// La pantalla del sistema ya no arma una COPIA de WhatsApp leyendo la pagina (se rompia cada vez
// que WhatsApp cambiaba algo). Ahora muestra EN VIVO el Chrome de este robot: le mandamos fotos
// de la pantalla (screencast de Chrome, solo cuando algo cambia) y recibimos mouse y teclado.
// Es WhatsApp Web original, con todo andando.
//
// Viaja por WebSocket: navegador <-> API (exige login) <-> este servicio (/whatsapp/vivo/ws).
//   robot -> navegador: binario = foto JPG de 1280x800; texto = JSON {t:'estado', ...}
//   navegador -> robot: JSON {t:'m'|'w'|'k'|'txt', ...} (mouse, rueda, tecla, texto)
//
// Es UNA sola pantalla: si dos personas la abren, ven y mueven lo mismo.
// Mientras el robot hace algo solo (adjuntar un comprobante) se ignora el mouse/teclado de la
// persona y la ventana muestra "el robot esta trabajando".
// ============================================================
const { WebSocketServer } = require('ws');
const vivo = {
  clientes: new Set(),
  cdp: null,
  pagina: null,
  ultimaFoto: null,
  cola: Promise.resolve(),
  humanoAt: 0,        // ultima vez que alguien toco algo en la ventana
  abriendo: null,     // promesa de "abrir el navegador" en curso
  vigilante: null,
  ultimoEstado: '',
  chat: null,         // 2026-11-30: charla abierta { nombre, tel } (para la franja del sistema)
};

const VIVO_ANCHO = 1280, VIVO_ALTO = 800;

function vivoMandarATodos(dato) {
  for (const ws of vivo.clientes) {
    // Si un navegador viene atrasado (internet lenta) se le saltean fotos en vez de amontonarlas.
    if (ws.readyState === 1 && ws.bufferedAmount < 3 * 1024 * 1024) ws.send(dato);
  }
}

function vivoEstadoActual() {
  return {
    t: 'estado',
    vinculado: !!state.linked,
    abierto: !!(state.page && !state.page.isClosed()),
    ocupado: waBusy,
    ocupadoEn: waBusy ? (waBusyOp || '') : '',
    mirando: vivo.clientes.size,
    chat: vivo.chat,
  };
}

// 2026-11-30: que charla esta abierta en la ventana en vivo, para que la franja del costado
// muestre la ficha de esa persona. El telefono sale del data-id de los mensajes
// ("false_5491147892210@c.us_..."); si no hay (contacto con id oculto), del titulo cuando es un
// numero. Los grupos (@g.us) quedan sin telefono.
async function vivoLeerChatAbierto(page) {
  return page.evaluate(() => {
    const main = document.querySelector('#main');
    if (!main) return null;
    const h = main.querySelector('header');
    let nombre = '';
    if (h) {
      const s = h.querySelector('span[dir="auto"][title]') || h.querySelector('span[dir="auto"]');
      nombre = ((s && (s.getAttribute('title') || s.textContent)) || '').trim();
    }
    let tel = '';
    for (const el of main.querySelectorAll('[data-id]')) {
      const m = /(?:true|false)_(\d{8,15})@c\.us/.exec(el.getAttribute('data-id') || '');
      if (m) { tel = m[1]; break; }
    }
    if (!tel && /^\+?[\d\s()-]{8,}$/.test(nombre)) tel = nombre.replace(/\D/g, '');
    if (!nombre && !tel) return null;
    return { nombre: nombre.slice(0, 120), tel };
  }).catch(() => null);
}

function vivoAvisarEstado(forzar) {
  const e = vivoEstadoActual();
  const s = JSON.stringify(e);
  if (!forzar && s === vivo.ultimoEstado) return;
  vivo.ultimoEstado = s;
  vivoMandarATodos(s);
}

async function vivoPararScreencast() {
  const cdp = vivo.cdp;
  vivo.cdp = null;
  vivo.pagina = null;
  if (cdp) {
    try { await cdp.send('Page.stopScreencast'); } catch {}
    try { await cdp.detach(); } catch {}
  }
}

async function vivoArrancarScreencast() {
  const page = state.page;
  if (!page || page.isClosed()) return;
  if (vivo.pagina === page && vivo.cdp) return;
  await vivoPararScreencast();
  const cdp = await page.context().newCDPSession(page);
  vivo.cdp = cdp;
  vivo.pagina = page;
  cdp.on('Page.screencastFrame', (f) => {
    cdp.send('Page.screencastFrameAck', { sessionId: f.sessionId }).catch(() => {});
    const buf = Buffer.from(f.data, 'base64');
    vivo.ultimaFoto = buf;
    vivoMandarATodos(buf);
  });
  await cdp.send('Page.startScreencast', {
    format: 'jpeg', quality: 72, maxWidth: VIVO_ANCHO, maxHeight: VIVO_ALTO, everyNthFrame: 1,
  });
  // El screencast solo manda cuando algo cambia: una foto de arranque para no ver negro.
  try {
    const foto = await page.screenshot({ type: 'jpeg', quality: 72 });
    vivo.ultimaFoto = foto;
    vivoMandarATodos(foto);
  } catch {}
}

// Abre el navegador si estaba cerrado: con la cuenta guardada si hay, o mostrando el QR.
async function vivoAsegurarNavegador() {
  if (state.page && !state.page.isClosed()) return true;
  if (vivo.abriendo) return vivo.abriendo;
  vivo.abriendo = (async () => {
    if (!await acquireWaLockWait('abrir-whatsapp', 60000)) return false;
    try {
      if (!state.page || state.page.isClosed()) {
        console.log('[wa][vivo] abriendo WhatsApp Web para la ventana en vivo');
        await startSession({ useStorageState: true });
      }
      return true;
    } catch (err) {
      console.error('[wa][vivo] no se pudo abrir el navegador:', err.message);
      return false;
    } finally {
      releaseWaLock();
    }
  })();
  try { return await vivo.abriendo; } finally { vivo.abriendo = null; }
}

// Cada 2 s mientras alguien mira: que el screencast siga a la pagina actual (startSession crea
// una nueva), avisar cambios de estado y anotar la cuenta si se acaba de escanear el QR.
async function vivoVigilar() {
  if (vivo.clientes.size === 0) return;
  try {
    if (!state.page || state.page.isClosed()) {
      await vivoPararScreencast();
      if (!waBusy) await vivoAsegurarNavegador();
    }
    if (state.page && !state.page.isClosed() && vivo.pagina !== state.page) {
      await vivoArrancarScreencast();
    }
    if (state.page && !state.page.isClosed() && !state.isLinking && !waBusy) {
      const ok = await vinculadoAhora().catch(() => false);
      if (ok && !state.linked) console.log('[wa][vivo] WhatsApp vinculado (visto desde la ventana en vivo)');
      state.linked = ok;
      // Escaneado desde la ventana en vivo: dejar la MARCA de cuenta vinculada que usan los
      // demas endpoints (ver comentario de launchContext).
      if (ok && !fs.existsSync(STORAGE_STATE_PATH)) await saveStorageState();
      vivo.chat = ok ? await vivoLeerChatAbierto(state.page) : null;
    }
  } catch (err) {
    console.warn('[wa][vivo] vigilar:', err.message);
  }
  vivoAvisarEstado(false);
}

const VIVO_TECLAS_ESPECIALES = new Set([
  'Enter', 'Backspace', 'Tab', 'Escape', 'Delete', 'Insert', 'Home', 'End', 'PageUp', 'PageDown',
  'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight',
  'F1', 'F2', 'F3', 'F4', 'F5', 'F6', 'F7', 'F8', 'F9', 'F10', 'F11', 'F12',
]);

function vivoBoton(b) { return b === 2 ? 'right' : b === 1 ? 'middle' : 'left'; }
function vivoModificadores(m) {
  // Bits de CDP: Alt=1, Ctrl=2, Meta=4, Shift=8
  return (m.alt ? 1 : 0) | (m.ctrl ? 2 : 0) | (m.meta ? 4 : 0) | (m.shift ? 8 : 0);
}
function vivoNum(v, max) {
  const n = Number(v);
  if (!isFinite(n)) return 0;
  return Math.max(0, Math.min(max, n));
}

async function vivoEntrada(m) {
  const page = state.page;
  const cdp = vivo.cdp;
  if (!page || page.isClosed() || !cdp) return;
  // Mientras el robot trabaja solo, la persona no toca (si no, le mueve el mouse al robot).
  if (waBusy) return;
  vivo.humanoAt = Date.now();
  switch (m.t) {
    case 'm': { // mouse: e = move | down | up
      const tipo = m.e === 'down' ? 'mousePressed' : m.e === 'up' ? 'mouseReleased' : 'mouseMoved';
      await cdp.send('Input.dispatchMouseEvent', {
        type: tipo,
        x: vivoNum(m.x, VIVO_ANCHO), y: vivoNum(m.y, VIVO_ALTO),
        button: tipo === 'mouseMoved' ? (m.apretado ? 'left' : 'none') : vivoBoton(m.b),
        buttons: m.apretado ? 1 : 0,
        clickCount: tipo === 'mouseMoved' ? 0 : Math.max(1, Math.min(3, Number(m.n) || 1)),
        modifiers: vivoModificadores(m),
      });
      break;
    }
    case 'w': // rueda del mouse
      await cdp.send('Input.dispatchMouseEvent', {
        type: 'mouseWheel',
        x: vivoNum(m.x, VIVO_ANCHO), y: vivoNum(m.y, VIVO_ALTO),
        deltaX: Math.max(-2000, Math.min(2000, Number(m.dx) || 0)),
        deltaY: Math.max(-2000, Math.min(2000, Number(m.dy) || 0)),
      });
      break;
    case 'txt': { // texto ya armado (letras, tildes, emojis, pegar)
      const texto = String(m.texto || '').slice(0, 5000);
      if (!texto) break;
      // Los saltos de linea van con Shift+Enter: un Enter pelado mandaria el mensaje.
      const lineas = texto.split(/\r?\n/);
      for (let i = 0; i < lineas.length; i++) {
        if (i > 0) await page.keyboard.press('Shift+Enter');
        if (lineas[i]) await cdp.send('Input.insertText', { text: lineas[i] });
      }
      break;
    }
    case 'k': { // tecla especial o atajo (Ctrl+A, Shift+Enter, flechas...)
      const tecla = String(m.tecla || '');
      const esLetra = tecla.length === 1;
      if (!VIVO_TECLAS_ESPECIALES.has(tecla) && !esLetra) break;
      const mods = [];
      if (m.ctrl) mods.push('Control');
      if (m.alt) mods.push('Alt');
      if (m.shift) mods.push('Shift');
      if (m.meta) mods.push('Meta');
      // Una letra sola solo viaja como atajo (con Ctrl/Alt/Meta); la escritura normal va por 'txt'.
      if (esLetra && mods.filter((x) => x !== 'Shift').length === 0) break;
      try { await page.keyboard.press([...mods, tecla].join('+')); } catch { /* tecla rara: se ignora */ }
      break;
    }
    default:
      break;
  }
}

function vivoConectar(ws) {
  vivo.clientes.add(ws);
  console.log(`[wa][vivo] se abrio una ventana en vivo (${vivo.clientes.size} mirando)`);
  ws.send(JSON.stringify(vivoEstadoActual()));
  if (vivo.ultimaFoto) ws.send(vivo.ultimaFoto);
  if (!vivo.vigilante) vivo.vigilante = setInterval(vivoVigilar, 2000);
  vivoVigilar();

  ws.on('message', (raw, esBinario) => {
    if (esBinario) return;
    let m;
    try { m = JSON.parse(raw.toString()); } catch { return; }
    if (!m || typeof m !== 'object') return;
    if (m.t === 'foto') { // la ventana pide una foto fresca (al volver a mostrarse)
      if (vivo.ultimaFoto && ws.readyState === 1) ws.send(vivo.ultimaFoto);
      return;
    }
    vivo.cola = vivo.cola.then(() => vivoEntrada(m)).catch((err) => {
      console.warn('[wa][vivo] entrada:', err.message);
    });
  });
  ws.on('close', async () => {
    vivo.clientes.delete(ws);
    console.log(`[wa][vivo] se cerro una ventana en vivo (${vivo.clientes.size} mirando)`);
    if (vivo.clientes.size === 0) {
      clearInterval(vivo.vigilante);
      vivo.vigilante = null;
      await vivoPararScreencast();
    }
  });
  ws.on('error', () => {});
}

// POST /whatsapp/vivo/preparar  body: { phone?, fileBase64, fileName, mimeType?, caption? }
// Deja el archivo LISTO PARA ENVIAR en la ventana en vivo, sin apretar Enviar.
// Con phone: primero abre el chat de ese telefono. Sin phone: usa el chat que esta abierto.
app.post('/whatsapp/vivo/preparar', async (req, res) => {
  const { phone, fileBase64, fileName, mimeType, caption } = req.body || {};
  if (!fileBase64) return res.status(400).json({ error: 'fileBase64 requerido' });
  if (!fileName) return res.status(400).json({ error: 'fileName requerido' });

  if (!state.page || state.page.isClosed()) await vivoAsegurarNavegador();
  if (!await acquireWaLockWait('preparar-archivo', 30000)) {
    return res.status(429).json({ error: 'El robot esta ocupado con otra cosa. Proba de nuevo en un rato.' });
  }
  vivoAvisarEstado(true);
  try {
    if (!state.page || state.page.isClosed()) {
      return res.status(503).json({ error: 'WhatsApp no esta abierto' });
    }
    if (!await esperarVinculado()) {
      return res.status(409).json({ error: 'WhatsApp no esta vinculado: escanea el QR en la ventana' });
    }

    const tel = normalizePhone(phone);
    if (tel) {
      if (tel.length < 8) return res.status(400).json({ error: 'El telefono del cliente no es valido' });
      const r = await abrirChatPorTelefono(tel);
      if (!r.ok) return res.status(409).json({ error: r.error });
    } else if (!await findComposeBox(state.page)) {
      return res.status(409).json({ error: 'No hay ningun chat abierto. Abri el chat en la ventana y proba de nuevo.' });
    }
    await cerrarCartelesBloqueantes(state.page);

    const r = await adjuntarEnChatAbierto(state.page, {
      caption: (caption || '').toString(),
      fileBuffer: Buffer.from(fileBase64, 'base64'),
      fileName: String(fileName),
      mimeType: mimeType || undefined,
      soloPreparar: true,
    });
    if (r.success) return res.json({ ok: true, message: r.message });
    return res.status(500).json({ ok: false, error: r.message });
  } catch (err) {
    console.error('[wa][vivo] preparar:', err.message || err);
    return res.status(500).json({ ok: false, error: err.message || 'error' });
  } finally {
    releaseWaLock();
    vivoAvisarEstado(true);
  }
});

// POST /whatsapp/vivo/escribir  body: { texto }
// 2026-11-30: deja el texto ESCRITO en la charla abierta, sin apretar Enviar (respuestas rapidas
// de la franja del costado). Si ya habia algo escrito, lo agrega al final.
app.post('/whatsapp/vivo/escribir', async (req, res) => {
  const texto = ((req.body || {}).texto || '').toString();
  if (!texto.trim()) return res.status(400).json({ error: 'texto requerido' });
  if (texto.length > 4000) return res.status(400).json({ error: 'El texto es muy largo' });
  if (!state.page || state.page.isClosed()) return res.status(503).json({ error: 'WhatsApp no esta abierto' });
  if (!await acquireWaLockWait('escribir-texto', 15000)) {
    return res.status(429).json({ error: 'El robot esta ocupado con otra cosa. Proba de nuevo en un rato.' });
  }
  vivoAvisarEstado(true);
  try {
    const box = await findComposeBox(state.page);
    if (!box) return res.status(409).json({ error: 'No hay ninguna charla abierta. Abri la charla en la ventana y proba de nuevo.' });
    await box.click();
    await state.page.keyboard.press('End').catch(() => {});
    const lineas = texto.replace(/\r/g, '').split('\n');
    for (let i = 0; i < lineas.length; i++) {
      // Shift+Enter: un Enter pelado mandaria el mensaje.
      if (i > 0) await state.page.keyboard.press('Shift+Enter');
      if (lineas[i]) await state.page.keyboard.insertText(lineas[i]);
    }
    return res.json({ ok: true });
  } catch (err) {
    console.error('[wa][vivo] escribir:', err.message || err);
    return res.status(500).json({ error: err.message || 'error' });
  } finally {
    releaseWaLock();
    vivoAvisarEstado(true);
  }
});

// Abre el chat de un telefono (mismo camino probado que send-with-pdf).
async function abrirChatPorTelefono(phone) {
  const url = `https://web.whatsapp.com/send?phone=${encodeURIComponent(phone)}`;
  await state.page.goto(url, { waitUntil: 'domcontentloaded', timeout: 45000 });
  const deadline = Date.now() + 30000;
  while (Date.now() < deadline) {
    const popup = await state.page.$('div[data-testid="popup-contents"], div[role="dialog"]');
    if (popup) {
      const txt = (await popup.innerText().catch(() => '')).toLowerCase();
      if (txt.includes('invalid') || txt.includes('inválido') || txt.includes('invalido') ||
          txt.includes('no válido') || txt.includes('phone number') || txt.includes('número de teléfono')) {
        return { ok: false, error: 'Ese numero no tiene WhatsApp o es invalido' };
      }
    }
    if (await findComposeBox(state.page)) return { ok: true };
    await sleep(500);
  }
  return { ok: false, error: 'No se pudo abrir el chat del cliente (tardo demasiado)' };
}

// --- Start ---
const server = app.listen(PORT, () => {
  console.log(`[wa] servicio Playwright escuchando en :${PORT}`);
  tryRestoreSession().catch((e) => console.error('[wa] restore:', e));
});
const wssVivo = new WebSocketServer({ server, path: '/whatsapp/vivo/ws', maxPayload: 256 * 1024 });
wssVivo.on('connection', vivoConectar);

// Cleanup
process.on('SIGTERM', async () => {
  console.log('[wa] SIGTERM, cerrando...');
  await celuCerrar();
  await closeBrowserSafely();
  process.exit(0);
});
process.on('SIGINT', async () => {
  console.log('[wa] SIGINT, cerrando...');
  await closeBrowserSafely();
  process.exit(0);
});
