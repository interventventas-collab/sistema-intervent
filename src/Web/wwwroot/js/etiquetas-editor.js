// 2026-12-26: editor de etiquetas térmicas (/etiquetas). Tres vistas: modelos, crear y usar.
// Todo se guarda en MILÍMETROS y se dibuja en puntos de la térmica (203 dpi = 8 puntos por mm), así la
// vista previa es lo mismo que sale impreso. x/y/w/h = caja tal como se VE (con el giro ya aplicado).
// ancho/alto = la etiqueta como se la ve al diseñar. Si "gir" está puesto, está acostada respecto del rollo:
// al imprimir se gira 90° (la izquierda del diseño es la punta de arriba del rollo, donde está el troquel).
// Se guarda la medida del ROLLO y, adelante de los elementos, {t:"hoja",gir:true}.
// Un texto con {Algo} es un dato que se completa al usar el modelo.
(function () {
    "use strict";
    var P = 8; // puntos por mm
    var MEDIDAS = [
        { ancho: 100, alto: 150, troquel: 0, col: 1, nombre: "10 × 15 cm" },
        { ancho: 100, alto: 200, troquel: 45, col: 1, nombre: "10 × 20 cm", nota: "con troquel" },
        { ancho: 50, alto: 25, troquel: 0, col: 2, nombre: "5 × 2,5 cm", nota: "2 por fila" }
    ];
    // viewBox 0 0 60 60 (se estira a la caja), solo trazos; "r" = relleno
    var SIMBOLOS = {
        copa: ["Frágil", "M14 4h32l-3 21c-2 13-24 13-26 0zM30 35v19M17 55h26M33 5l-6 9 8 5-5 8"],
        arriba: ["Este lado arriba", "M17 46V10M6 21 17 9l11 12M43 46V10M32 21 43 9l11 12M5 54h50"],
        lluvia: ["No mojar", "M6 30C8 8 52 8 54 30zM30 30v20c0 7-10 7-10 0M12 3v5M30 2v6M48 3v5"],
        cuidado: ["Atención", "M30 6 56 52H4zM30 23v14M30 43v3"],
        frio: ["Mantener en frío", "M30 4v52M7 17l46 26M53 17 7 43M23 8l7 7 7-7M23 52l7-7 7 7"],
        noapilar: ["No apilar", "M18 34h24v20H18zM18 8h24v18H18zM6 6l48 48"],
        flecha: ["Flecha", "M5 30h48M36 13l18 17-18 17"],
        tilde: ["Tilde", "M7 32 24 49 54 11"],
        cruz: ["Cruz", "M10 10l40 40M50 10 10 50"]
    };

    var raiz, op, vista, modelos = [], buscar = "";
    var m, sel = -1, atras = [], cambiado, lapiz = null; // m = modelo abierto
    var valores = {}, cantidad = 1, escala = 1, imprimiendo = false, imagenes = {}, limpiezas = [];

    // ───────── utilidades ─────────
    function esc(s) { return String(s == null ? "" : s).replace(/[&<>"']/g, function (c) { return "&#" + c.charCodeAt(0) + ";"; }); }
    function clon(o) { return JSON.parse(JSON.stringify(o)); }
    function $(s) { return raiz.querySelector(s); }
    function papel(x) { return x.gir ? { ancho: x.alto, alto: x.ancho } : { ancho: x.ancho, alto: x.alto }; }
    // Zonas de la etiqueta: el cuerpo y, si hay, el talón del troquel (arriba, o a la izquierda si está girada)
    function cuerpo(x) { return x.gir ? { x: x.troquel, y: 0, w: x.ancho - x.troquel, h: x.alto } : { x: 0, y: x.troquel, w: x.ancho, h: x.alto - x.troquel }; }
    function talon(x) { return x.gir ? { x: 0, y: 0, w: x.troquel, h: x.alto } : { x: 0, y: 0, w: x.ancho, h: x.troquel }; }
    function enTalon(x, e) { return x.troquel > 0 && (x.gir ? e.x + e.w / 2 : e.y + e.h / 2) < x.troquel; }
    function zonaDe(e) { return enTalon(m, e) ? talon(m) : cuerpo(m); }
    function medida(x) { var h = papel(x); return MEDIDAS.find(function (k) { return k.ancho === h.ancho && k.alto === h.alto && k.troquel === x.troquel; }); }
    function cm(n) { return String(n / 10).replace(".", ","); }
    function nombreMedida(x) { var k = medida(x), h = papel(x); return k ? k.nombre + (k.nota ? " · " + k.nota : "") : cm(h.ancho) + " × " + cm(h.alto) + " cm" + (x.troquel ? " · con troquel" : ""); }
    function claveMedida(x) { var h = papel(x); return h.ancho + "x" + h.alto; }
    function leer(k, d) { try { var v = localStorage.getItem(k); return v === null ? d : v; } catch (e) { return d; } }
    function anotar(k, v) { try { localStorage.setItem(k, v); } catch (e) { } }
    function hoy() { return new Intl.DateTimeFormat("en-CA", { timeZone: "America/Argentina/Buenos_Aires" }).format(new Date()); }
    function masMeses(n) {
        var h = hoy().split("-").map(Number), d = new Date(Date.UTC(h[0], h[1] - 1 + n, 1));
        var ult = new Date(Date.UTC(d.getUTCFullYear(), d.getUTCMonth() + 1, 0)).getUTCDate();
        d.setUTCDate(Math.min(h[2], ult));
        return d.toISOString().slice(0, 10);
    }
    async function api(metodo, url, cuerpo) {
        var o = { method: metodo, credentials: "same-origin", headers: { "X-Operator-Name": op || "" } };
        if (cuerpo) { o.headers["Content-Type"] = "application/json"; o.body = JSON.stringify(cuerpo); }
        var r = await fetch(url, o), d = null;
        try { d = await r.json(); } catch (e) { }
        if (!r.ok) throw new Error(d && d.error || (r.status === 401 ? "Se cerró tu sesión: volvé a entrar." : "No se pudo conectar (" + r.status + ")."));
        return d;
    }
    function aviso(t, mal) {
        var a = document.createElement("div");
        a.className = "ee-aviso" + (mal ? " mal" : "");
        a.setAttribute("role", "status");
        a.textContent = t;
        raiz.appendChild(a);
        setTimeout(function () { a.remove(); }, mal ? 7000 : 3000);
    }
    // Ventanita propia. botones: [[texto, valor, clase]]. Devuelve { v, d: valores de los campos con name } o null.
    function ventana(html, botones, alAbrir) {
        return new Promise(function (listo) {
            var f = document.createElement("div");
            f.className = "ee-fondo";
            f.innerHTML = '<form class="ee-vent" role="dialog" aria-modal="true">' + html + '<div class="ee-f fin">' +
                botones.map(function (b, i) { return '<button class="ee-b ' + (b[2] || "") + '" type="' + (i === botones.length - 1 && b[1] ? "submit" : "button") + '" data-v="' + i + '">' + esc(b[0]) + "</button>"; }).join("") + "</div></form>";
            function cerrar(v) {
                var d = {};
                f.querySelectorAll("[name]").forEach(function (i) { d[i.name] = i.value; });
                f.remove();
                listo(v ? { v: v, d: d } : null);
            }
            f.addEventListener("click", function (e) {
                if (e.target === f) return cerrar(null);
                var b = e.target.closest("[data-v]");
                if (b && b.type === "button") cerrar(botones[+b.dataset.v][1]);
            });
            f.addEventListener("submit", function (e) { e.preventDefault(); var u = botones[botones.length - 1][1]; if (u) cerrar(u); });
            f.addEventListener("keydown", function (e) { e.stopPropagation(); if (e.key === "Escape") cerrar(null); });
            raiz.appendChild(f);
            if (alAbrir) alAbrir(f, cerrar);
            var i = f.querySelector("input") || f.querySelector("button");
            if (i) { i.focus(); if (i.select) i.select(); }
        });
    }

    // ───────── datos que se completan ─────────
    var RE = /\{([^{}]+)\}/g;
    function tipoCampo(n) { return /venc|vence|fecha|envas|elabor/i.test(n) ? "fecha" : /^producto/i.test(n) ? "producto" : "texto"; }
    function camposDe(mod) {
        var r = [];
        mod.els.forEach(function (e) {
            String(e.txt || e.dato || "").replace(RE, function (_, n) { if (r.indexOf(n) < 0) r.push(n); });
        });
        return r;
    }
    function obligatorio(n) { return /^(producto|venc)/i.test(n); }
    function valorVisto(n, vals) {
        if (!vals) return tipoCampo(n) === "fecha" ? "00/00/0000" : /lote|n[uú]mero|cantidad/i.test(n) ? "0000" : n;
        var v = (vals[n] || "").trim();
        return tipoCampo(n) === "fecha" && v ? v.split("-").reverse().join("/") : v;
    }
    function resolver(txt, vals) {
        return String(txt || "").split("\n").map(function (l) {
            if (l.search(RE) < 0) return l;
            // "Lote {Lote} · Envasado {Envasado}": la parte cuyo dato quedó vacío no se imprime
            return l.split(" · ").filter(function (p) {
                var c = p.match(RE);
                return !vals || !c || c.some(function (x) { return valorVisto(x.slice(1, -1), vals); });
            }).map(function (p) { return p.replace(RE, function (_, n) { return valorVisto(n, vals); }); }).join(" · ");
        }).join("\n");
    }

    // ───────── dibujo ─────────
    var medidor = document.createElement("canvas").getContext("2d");
    function fuente(tam, neg) { return (neg ? "bold " : "") + tam + "px Arial, Helvetica, sans-serif"; }
    var INTER = 1.12;

    // Parte el texto en renglones para que entre en "ancho" (mm). Devuelve null si una palabra sola no entra.
    function renglones(txt, tam, neg, ancho) {
        medidor.font = fuente(100, neg);
        var k = tam / 100, r = [], max = 0, ok = true;
        txt.split("\n").forEach(function (l) {
            var act = "";
            l.split(" ").forEach(function (p) {
                var prueba = act === "" ? p : act + " " + p;
                if (act !== "" && medidor.measureText(prueba).width * k > ancho + .01) { r.push(act); act = p; } else act = prueba;
                if (medidor.measureText(p).width * k > ancho + .01) ok = false;
            });
            r.push(act);
        });
        r.forEach(function (l) { max = Math.max(max, medidor.measureText(l).width * k); });
        return { l: r, ok: ok, max: max, alto: r.length * tam * INTER };
    }
    function interior(e) { return e.giro % 180 ? { w: e.h, h: e.w } : { w: e.w, h: e.h }; }

    // Acomoda la caja al texto (al diseñar). El dato que se completa después se achica hasta entrar en esta caja.
    function acomodar(e) {
        if (e.t !== "texto") return;
        var txt = resolver(e.txt, null) || " ", max = (e.giro % 180 ? m.alto : m.ancho) - 1, i = interior(e);
        var pal = Math.max.apply(null, txt.split(/\s/).map(function (p) { return renglones(p, e.tam, e.negrita, 1e6).max; }));
        if (pal > max) { e.tam = e.tam * max / pal; pal = max; }
        var w = Math.min(Math.max(i.w, pal + .05), max), h = renglones(txt, e.tam, e.negrita, w).alto;
        if (e.giro % 180) { e.w = h; e.h = w; } else { e.w = w; e.h = h; }
        adentro(e);
    }
    function adentro(e) {
        e.x = Math.max(Math.min(e.x, m.ancho - Math.min(e.w, 3)), Math.min(0, 3 - e.w));
        e.y = Math.max(Math.min(e.y, m.alto - Math.min(e.h, 3)), Math.min(0, 3 - e.h));
    }

    // Code 128 (B, y C para números pares: más corto)
    var C128 = "212222222122222221121223121322131222122213122312132212221213221312231212112232122132122231113222123122123221223211221132221231213212223112312131311222321122321221312212322112322211212123212321232121111323131123131321112313132113132311211313231113231311112133112331132131113123113321133121313121211331231131213113213311213131311123311321331121312113312311332111314111221411431111111224111422121124121421141122141221112214112412122114122411142112142211241211221114413111241112134111111242121142121241114212124112124211411212421112421211212141214121412121111143111341131141114113114311411113411311113141114131311141411131211412211214211232".match(/.{6}/g);
    function code128(s) {
        if (!s || !/^[\x20-\x7e]+$/.test(s)) return null;
        var c = /^\d{4,}$/.test(s) && s.length % 2 === 0, k = [c ? 105 : 104], i;
        if (c) for (i = 0; i < s.length; i += 2) k.push(+s.substr(i, 2)); else for (i = 0; i < s.length; i++) k.push(s.charCodeAt(i) - 32);
        var t = k[0];
        for (i = 1; i < k.length; i++) t += k[i] * i;
        k.push(t % 103);
        return k.map(function (x) { return C128[x]; }).join("") + "2331112";
    }

    function traerImagen(src) {
        var g = imagenes[src];
        if (!g) {
            g = imagenes[src] = { img: new Image() };
            g.lista = new Promise(function (ok) {
                g.img.onload = function () { g.ok = true; ok(); };
                g.img.onerror = function () { g.mal = true; ok(); };
            });
            g.img.src = src;
        }
        return g;
    }
    function urlQr(d) { return "/api/qr?url=" + encodeURIComponent(d); }
    function preparar(mod, vals) {
        return Promise.all(mod.els.map(function (e) {
            if (e.t === "imagen") return traerImagen(e.src).lista;
            if (e.t === "qr") { var d = resolver(e.dato, vals); return d ? traerImagen(urlQr(d)).lista : null; }
        }));
    }
    // Foto a blanco y negro puro: con puntitos (foto) o directo (logo, dibujo)
    function fotoBN(g, w, h, logo) {
        var clave = w + "x" + h + (logo ? "L" : "F");
        if (g.bn && g.bnClave === clave) return g.bn;
        var c = document.createElement("canvas"); c.width = w; c.height = h;
        var x = c.getContext("2d"); x.fillStyle = "#fff"; x.fillRect(0, 0, w, h); x.drawImage(g.img, 0, 0, w, h);
        var d = x.getImageData(0, 0, w, h), a = d.data, l = new Float32Array(w * h), i, n, q;
        for (i = 0; i < l.length; i++) l[i] = .3 * a[i * 4] + .59 * a[i * 4 + 1] + .11 * a[i * 4 + 2];
        for (i = 0; i < l.length; i++) {
            n = l[i] < 128 ? 0 : 255;
            if (!logo) {
                q = (l[i] - n) / 16;
                if ((i + 1) % w) { l[i + 1] += q * 7; if (i + w + 1 < l.length) l[i + w + 1] += q; }
                if (i % w && i + w - 1 < l.length) l[i + w - 1] += q * 3;
                if (i + w < l.length) l[i + w] += q * 5;
            }
            a[i * 4] = a[i * 4 + 1] = a[i * 4 + 2] = n; a[i * 4 + 3] = n ? 0 : 255;
        }
        x.putImageData(d, 0, 0);
        g.bn = c; g.bnClave = clave;
        return c;
    }

    function dibujarEl(c, e, vals) {
        var i = interior(e), w = i.w, h = i.h;
        c.save();
        c.translate(e.x + e.w / 2, e.y + e.h / 2);
        c.rotate((e.giro || 0) * Math.PI / 180);
        c.translate(-w / 2, -h / 2);
        c.fillStyle = c.strokeStyle = "#000"; c.lineCap = c.lineJoin = "round";
        if (e.t === "texto") {
            var txt = resolver(e.txt, vals);
            if (txt.trim()) {
                var tam = e.tam, r = renglones(txt, tam, e.negrita, w);
                while ((!r.ok || r.alto > h + .1) && tam > .8) { tam *= .96; r = renglones(txt, tam, e.negrita, w); }
                if (e.inv) { c.fillRect(-.6, -.4, w + 1.2, h + .8); c.fillStyle = "#fff"; }
                c.font = fuente(tam, e.negrita); c.textBaseline = "alphabetic";
                c.textAlign = e.al === "c" ? "center" : e.al === "d" ? "right" : "left";
                var x = e.al === "c" ? w / 2 : e.al === "d" ? w : 0, y0 = (h - r.alto) / 2;
                r.l.forEach(function (l, n) { c.fillText(l, x, y0 + n * tam * INTER + tam * .92); });
            }
        } else if (e.t === "linea") {
            if (e.punt) {
                c.lineCap = "butt"; c.lineWidth = Math.min(w, h); c.setLineDash([2, 1.5]); c.beginPath();
                if (w >= h) { c.moveTo(0, h / 2); c.lineTo(w, h / 2); } else { c.moveTo(w / 2, 0); c.lineTo(w / 2, h); }
                c.stroke();
            } else c.fillRect(0, 0, w, h);
        } else if (e.t === "caja") {
            var g = e.gr, ra = e.redondo ? Math.min(3, w / 4, h / 4) : 0;
            c.beginPath();
            if (c.roundRect) c.roundRect(g / 2, g / 2, Math.max(w - g, .1), Math.max(h - g, .1), ra); else c.rect(g / 2, g / 2, Math.max(w - g, .1), Math.max(h - g, .1));
            c.lineWidth = g;
            if (!e.redondo) c.lineJoin = "miter";
            if (e.lleno) c.fill();
            c.stroke();
        } else if (e.t === "dibujo") {
            c.lineWidth = e.gr;
            e.trazos.forEach(function (t) {
                c.beginPath();
                t.forEach(function (p, n) { var a = g2(p[0], w, e.gr), b = g2(p[1], h, e.gr); if (n) c.lineTo(a, b); else { c.moveTo(a, b); if (t.length === 1) c.lineTo(a + .01, b); } });
                c.stroke();
            });
        } else if (e.t === "simbolo") {
            var s = SIMBOLOS[e.id], k = Math.min(w, h) / 60;
            if (s) { c.save(); c.translate((w - 60 * k) / 2, (h - 60 * k) / 2); c.scale(k, k); c.lineWidth = 4; c.stroke(new Path2D(s[1])); c.restore(); }
        } else if (e.t === "imagen") {
            var im = traerImagen(e.src);
            if (im.ok) { c.imageSmoothingEnabled = false; c.drawImage(fotoBN(im, Math.max(1, Math.round(w * P)), Math.max(1, Math.round(h * P)), e.logo), 0, 0, w, h); }
        } else if (e.t === "qr") {
            var dq = resolver(e.dato, vals), q = dq && traerImagen(urlQr(dq));
            if (q && q.ok) {
                var mods = q.img.naturalWidth / 8, lado = Math.max(1, Math.floor(Math.min(w, h) * P / mods)) * mods / P;
                c.imageSmoothingEnabled = false;
                c.drawImage(q.img, enPunto(w - lado, e.x), enPunto(h - lado, e.y), lado, lado);
            }
        } else if (e.t === "barras") {
            var dato = resolver(e.dato, vals), b = code128(dato), num = e.num ? Math.min(4, h * .25) : 0;
            if (b) {
                var tot = 0, n; for (n = 0; n < b.length; n++) tot += +b[n];
                var mod = Math.max(1, Math.floor(w * P / (tot + 20))) / P, px = Math.round((w - tot * mod) / 2 * P) / P;
                for (n = 0; n < b.length; n++) { if (n % 2 === 0) c.fillRect(px, 0, +b[n] * mod, h - num * 1.2); px += +b[n] * mod; }
                if (num) { c.font = fuente(num, false); c.textAlign = "center"; c.textBaseline = "alphabetic"; c.fillText(dato, w / 2, h - num * .12, w); }
            }
        }
        c.restore();
    }
    function g2(v, largo, gr) { return gr / 2 + v * Math.max(largo - gr, 0); }
    function enPunto(sobra, base) { return Math.round((base + sobra / 2) * P) / P - base; }
    function pintar(canvas, mod, vals, k) { // k = puntos de pantalla por mm
        canvas.width = Math.round(mod.ancho * k); canvas.height = Math.round(mod.alto * k);
        var c = canvas.getContext("2d");
        c.fillStyle = "#fff"; c.fillRect(0, 0, canvas.width, canvas.height);
        c.scale(k, k);
        mod.els.forEach(function (e) { dibujarEl(c, e, vals); });
    }

    // ───────── impresión ─────────
    function filaRollo(mod) { // cuántas entran al lado y con qué separación
        var k = medida(mod), col = k ? k.col : 1;
        var sep = col > 1 ? Math.min(6, Math.max(0, parseFloat(leer("etq-sep-" + claveMedida(mod), "2")) || 0)) : 0;
        return { col: col, sep: sep, ancho: papel(mod).ancho * col + sep * (col - 1) };
    }
    function hojaFila(una, f, alto, cuantas) {
        var c = document.createElement("canvas");
        c.width = Math.round(f.ancho * P); c.height = Math.round(alto * P);
        var x = c.getContext("2d"); x.fillStyle = "#fff"; x.fillRect(0, 0, c.width, c.height);
        for (var i = 0; i < cuantas; i++) x.drawImage(una, i * Math.round((una.width / P + f.sep) * P), 0);
        // blanco y negro puro
        var d = x.getImageData(0, 0, c.width, c.height), a = d.data;
        for (i = 0; i < a.length; i += 4) a[i] = a[i + 1] = a[i + 2] = (a[i] + a[i + 1] + a[i + 2] < 420) ? 0 : 255;
        x.putImageData(d, 0, 0);
        return c;
    }
    function girada(c) { // un cuarto de vuelta a la derecha, punto por punto
        var g = document.createElement("canvas"); g.width = c.height; g.height = c.width;
        var x = g.getContext("2d"); x.imageSmoothingEnabled = false;
        x.setTransform(0, 1, -1, 0, g.width, 0); x.drawImage(c, 0, 0);
        return g;
    }
    function zplDe(c, copias) {
        var w = c.width, h = c.height, a = c.getContext("2d").getImageData(0, 0, w, h).data;
        var x0 = w, x1 = -1, y0 = h, y1 = -1, x, y;
        for (y = 0; y < h; y++) for (x = 0; x < w; x++) if (!a[(y * w + x) * 4]) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
        if (x1 < 0) return "";
        var by = Math.ceil((x1 - x0 + 1) / 8), filas = [], ant = null;
        for (y = y0; y <= y1; y++) {
            var hex = "";
            for (var b = 0; b < by; b++) {
                var v = 0;
                for (var k = 0; k < 8; k++) { x = x0 + b * 8 + k; if (x < w && !a[(y * w + x) * 4]) v |= 128 >> k; }
                hex += (v < 16 ? "0" : "") + v.toString(16).toUpperCase();
            }
            filas.push(hex === ant ? ":" : comprimir(hex)); ant = hex;
        }
        var tot = by * (y1 - y0 + 1);
        return "^XA^PW" + w + "^LL" + h + "^LH0,0^LS0^FO" + x0 + "," + y0 + "^GFA," + tot + "," + tot + "," + by + "," + filas.join("") + "^FS^PQ" + copias + "^XZ\n";
    }
    // Compresión de ZPL (la misma que usan las etiquetas de MeLi): letra = cuántas veces se repite, "," = resto en blanco
    function comprimir(hex) {
        var fin = hex.replace(/0+$/, ""), blanco = fin.length < hex.length;
        return fin.replace(/(.)\1+/g, function (s, c) {
            var n = s.length, r = "";
            while (n >= 400) { r += "z"; n -= 400; }
            if (n >= 20) { r += String.fromCharCode(102 + Math.floor(n / 20)); n %= 20; }
            if (n) r += String.fromCharCode(70 + n);
            return r + c;
        }) + (blanco ? "," : "");
    }
    async function armarTrabajo(mod, vals, cant) {
        await preparar(mod, vals);
        var una = document.createElement("canvas"); pintar(una, mod, vals, P);
        if (mod.gir) una = girada(una);
        var alto = papel(mod).alto;
        var f = filaRollo(mod), llenas = Math.floor(cant / f.col), resto = cant % f.col, hojas = [];
        if (llenas) hojas.push([hojaFila(una, f, alto, f.col), llenas]);
        if (resto) hojas.push([hojaFila(una, f, alto, resto), 1]);
        // al final la impresora queda como la espera la etiqueta de MeLi (10 × 20)
        return {
            zpl: hojas.map(function (h) { return zplDe(h[0], h[1]); }).join("") + "^XA^PW812^LL1624^XZ\n",
            paginas: hojas.map(function (h) { return { png: h[0].toDataURL("image/png").split(",")[1], copias: h[1] }; }),
            ancho: f.ancho, alto: alto
        };
    }
    function imprimirVentana(t) {
        return new Promise(function (ok) {
            var v = document.getElementById("ee-imprimir"); if (v) v.remove();
            var f = document.createElement("iframe");
            f.id = "ee-imprimir"; f.style.cssText = "position:fixed;right:0;bottom:0;width:1px;height:1px;border:0;opacity:0";
            var cuerpo = t.paginas.map(function (p) { return new Array(p.copias + 1).join('<img src="data:image/png;base64,' + p.png + '">'); }).join("");
            f.onload = function () { setTimeout(function () { f.contentWindow.focus(); f.contentWindow.print(); ok(); }, 300); };
            f.srcdoc = "<style>@page{size:" + t.ancho + "mm " + t.alto + "mm;margin:0}body{margin:0}img{display:block;width:" + t.ancho + "mm;height:" + t.alto + "mm;break-after:page;image-rendering:pixelated}img:last-child{break-after:auto}</style>" + cuerpo;
            document.body.appendChild(f);
        });
    }
    // Solo las de etiquetas; las de hojas, PDF, fax, etc. quedan atrás de "Ver todas". La Zebra figura dos veces
    // (Browser Print la nombra por su número de serie y QZ Tray por su nombre de Windows): se muestra una.
    var DE_ETIQUETAS = /zebra|zdesigner|\btsc\b|\bttp-?\d|\btdp-?\d|hprt|\bzpl\b|godex|xprinter/i, ES_ZEBRA = /zebra|zdesigner/i;
    function impresorasCortas(lista) {
        var bp = lista.filter(function (i) { return i.via === "bp"; }).length, qz = lista.filter(function (i) { return i.via === "qz" && ES_ZEBRA.test(i.nombre); }).length;
        return lista.filter(function (i) { return i.via === "bp" || (DE_ETIQUETAS.test(i.nombre) && !(ES_ZEBRA.test(i.nombre) && qz <= bp)); });
    }
    function nombreImpresora(i) { return i.via === "bp" && !ES_ZEBRA.test(i.nombre) ? "Zebra · " + i.nombre : i.nombre; }
    async function elegirImpresora(lista) {
        var cortas = impresorasCortas(lista), clave = claveMedida(m);
        function botones(l) { return l.map(function (i) { return '<button type="button" class="ee-b" data-i="' + lista.indexOf(i) + '">' + esc(nombreImpresora(i)) + "</button>"; }).join(""); }
        var r = await ventana("<h3>¿En qué impresora está el rollo de " + esc(nombreMedida(m).split(" · ")[0]) + "?</h3><p>Queda anotada en esta compu.</p>" +
            '<div class="ee-lista">' + botones(cortas.length ? cortas : lista) + "</div>" + (cortas.length && cortas.length < lista.length ? '<button type="button" class="ee-l ee-todas">No está acá: ver todas</button>' : ""),
            [["Cancelar", null]], function (f, cerrar) {
                f.querySelector(".ee-lista").onclick = function (ev) { var b = ev.target.closest("[data-i]"); if (b) cerrar(lista[+b.dataset.i]); };
                var t = f.querySelector(".ee-todas");
                if (t) t.onclick = function () { f.querySelector(".ee-lista").innerHTML = botones(lista); t.remove(); };
            });
        if (r) { anotar("etq-imp-" + clave, r.v.nombre); verImpresora(); }
        return r && r.v;
    }
    function verImpresora() { var s = $(".ee-imp"); if (s) s.textContent = leer("etq-imp-" + claveMedida(m), "") || "se elige al imprimir"; }

    async function imprimir(porVentana) {
        if (imprimiendo) return;
        var vals = vista === "usar" ? valores : {};
        var falta = camposDe(m).filter(function (n) { return obligatorio(n) && !(vals[n] || "").trim(); });
        if (falta.length) return aviso("Falta completar: " + falta.join(", "), true);
        if (!m.els.length) return aviso("La etiqueta está vacía", true);
        if (cantidad > 50 && !(await ventana("<h3>¿Imprimir " + cantidad + " etiquetas?</h3>", [["Cancelar", null], ["Sí, imprimir", 1, "go"]]))) return;
        imprimiendo = true; botonImprimir();
        try {
            var t = await armarTrabajo(m, vals, cantidad);
            if (porVentana) { await imprimirVentana(t); return; }
            var lista = await window.zebraListar();
            if (!lista.length) {
                aviso("En esta compu no está abierto el programa de la impresora: te abro la ventana de impresión");
                await imprimirVentana(t); return;
            }
            var guardada = leer("etq-imp-" + claveMedida(m), "");
            var imp = lista.find(function (i) { return i.nombre === guardada; });
            // la anotada no está (QZ Tray cerrado, por ejemplo): nunca mandar a otra, que tiene otro rollo
            if (!imp && guardada) return aviso("No encuentro la impresora “" + guardada + "”. Fijate que esté prendida y que QZ Tray esté abierto, o tocá “cambiar”.", true);
            if (!imp) imp = await elegirImpresora(lista);
            if (!imp) return;
            var r = await window.zebraMandar(imp, t);
            if (r === "ok") aviso(cantidad === 1 ? "Etiqueta enviada a la impresora" : cantidad + " etiquetas enviadas a la impresora");
            else aviso(r.replace(/^error:/, ""), true);
        } catch (e) { aviso("No se pudo imprimir: " + e.message, true); }
        finally { imprimiendo = false; botonImprimir(); }
    }
    function botonImprimir() {
        var b = $("[data-a=imprimir]"); if (!b) return;
        b.disabled = imprimiendo;
        b.textContent = imprimiendo ? "Imprimiendo…" : "Imprimir " + (cantidad === 1 ? "1 etiqueta" : cantidad + " etiquetas");
        var n = $(".ee-nota-fila"), f = filaRollo(m);
        if (n) n.textContent = f.col > 1 ? "Salen de a " + f.col + " por fila" + (cantidad % f.col ? ": la última fila va con una en blanco." : ".") : "";
    }
    function htmlImprimir() {
        var f = filaRollo(m);
        return '<p class="ee-t">Cuántas</p><div class="ee-f"><button class="ee-b" data-a="menos" aria-label="Una menos">−</button><input class="ee-in ee-cant" type="number" min="1" max="500" value="' + cantidad + '" aria-label="Cantidad"><button class="ee-b" data-a="mas" aria-label="Una más">+</button></div>' +
            '<div class="ee-nota ee-nota-fila"></div><button class="ee-b go ancho" data-a="imprimir"></button>' +
            '<div class="ee-nota">Impresora: <span class="ee-imp"></span> · <button class="ee-l" data-a="impresora">cambiar</button> · <button class="ee-l" data-a="ventana">PDF / otra</button></div>' +
            (f.col > 1 ? '<label class="ee-nota">Separación entre las dos <input class="ee-in ee-sep" type="number" min="0" max="6" step="0.5" value="' + f.sep + '"> mm</label>' : "");
    }
    function enlazarImprimir() {
        $(".ee-cant").oninput = function () { cantidad = Math.min(500, Math.max(1, parseInt(this.value, 10) || 1)); botonImprimir(); };
        $(".ee-cant").onchange = function () { this.value = cantidad; };
        var s = $(".ee-sep"); if (s) s.onchange = function () { anotar("etq-sep-" + claveMedida(m), this.value); this.value = filaRollo(m).sep; };
        botonImprimir(); verImpresora();
    }

    // ───────── vista: modelos ─────────
    async function verModelos() {
        vista = "modelos"; m = null; sel = -1; lapiz = null;
        raiz.innerHTML = '<div class="ee-top"><h1>Etiquetas</h1><span class="ee-sp"></span><input class="ee-in ee-busca" placeholder="Buscar modelo…" aria-label="Buscar modelo" value="' + esc(buscar) + '"><button class="ee-b go" data-a="nueva">+ Crear etiqueta</button></div><div class="ee-mods"><p class="ee-nota">Cargando…</p></div>';
        $(".ee-busca").oninput = function () { buscar = this.value; listar(); };
        try {
            modelos = (await api("GET", "/api/etiquetas-modelos")).map(function (d) {
                d.els = JSON.parse(d.diseno); delete d.diseno;
                if (d.els[0] && d.els[0].t === "hoja") { var w = d.ancho; d.gir = !!d.els.shift().gir; if (d.gir) { d.ancho = d.alto; d.alto = w; } }
                return d;
            });
            if (vista === "modelos") listar();
        } catch (e) { if (vista === "modelos") $(".ee-mods").innerHTML = '<p class="ee-nota">' + esc(e.message) + ' <button class="ee-l" data-a="modelos">Probar de nuevo</button></p>'; }
    }
    function listar() {
        var q = buscar.trim().toLowerCase(), v = modelos.filter(function (x) { return x.nombre.toLowerCase().indexOf(q) >= 0; }), grupos = {};
        v.forEach(function (x) { (grupos[claveMedida(x) + "t" + x.troquel] = grupos[claveMedida(x) + "t" + x.troquel] || []).push(x); });
        var h = Object.keys(grupos).map(function (k) { return grupos[k]; }).sort(function (a, b) { return papel(a[0]).alto - papel(b[0]).alto; }).map(function (g) {
            return "<h2>" + esc(nombreMedida(g[0])) + '</h2><div class="ee-grilla">' + g.map(function (x) {
                return '<div class="ee-m"><button class="ee-mi" data-a="usar" data-id="' + x.id + '" aria-label="Usar ' + esc(x.nombre) + '"><canvas data-id="' + x.id + '"></canvas></button><b>' + esc(x.nombre) + '</b><div class="ee-f"><button class="ee-b on" data-a="usar" data-id="' + x.id + '">Usar</button><button class="ee-b" data-a="editar" data-id="' + x.id + '">Editar</button><button class="ee-b" data-a="copiar" data-id="' + x.id + '">Copiar</button></div></div>';
            }).join("") + "</div>";
        }).join("");
        $(".ee-mods").innerHTML = h || '<p class="ee-nota">' + (q ? "No hay modelos con ese nombre." : "Todavía no hay modelos guardados.") + "</p>";
        raiz.querySelectorAll(".ee-mi canvas").forEach(function (c) {
            var x = modelos.find(function (y) { return y.id === +c.dataset.id; }), k = Math.min(215 / x.ancho, 195 / x.alto);
            c.style.width = x.ancho * k + "px";
            preparar(x, null).then(function () { pintar(c, x, null, k * 2); });
        });
    }

    // ───────── vista: usar ─────────
    function abrirUsar(x) {
        vista = "usar"; m = clon(x); cantidad = medida(m) ? medida(m).col : 1; valores = {};
        var campos = camposDe(m);
        campos.forEach(function (n) { if (/envas|elabor|hoy/i.test(n)) valores[n] = hoy(); });
        raiz.innerHTML = '<div class="ee-top"><h1>' + esc(m.nombre) + '</h1><span class="ee-g">' + esc(nombreMedida(m)) + '</span><span class="ee-sp"></span><button class="ee-b" data-a="modelos">Ver los modelos</button><button class="ee-b" data-a="editar" data-id="' + m.id + '">Editar el diseño</button></div>' +
            '<div class="ee-cu"><div class="ee-usar">' + campos.map(function (n, i) {
                var t = tipoCampo(n), c = '<div class="ee-c"><label for="ee-c' + i + '">' + esc(n) + (obligatorio(n) ? "" : ' <span class="ee-g">(si querés)</span>') + "</label>";
                c += '<input class="ee-in ancho' + (t === "fecha" ? " fecha" : "") + '" id="ee-c' + i + '" data-campo="' + esc(n) + '" type="' + (t === "fecha" ? "date" : "text") + '" autocomplete="off" value="' + esc(valores[n] || "") + '"' + (t === "producto" ? ' placeholder="Buscá o escribí el nombre"' : "") + ">";
                if (t === "producto") c += '<div class="ee-res"></div>';
                if (/venc/i.test(n)) c += '<div class="ee-f">' + [["+6 meses", 6], ["+1 año", 12], ["+2 años", 24]].map(function (b) { return '<button class="ee-b" data-meses="' + b[1] + '">' + b[0] + "</button>"; }).join("") + '</div><div class="ee-nota ee-pasada"></div>';
                return c + "</div>";
            }).join("") + htmlImprimir() + '</div><div class="ee-ce"><div class="ee-hoja"><canvas></canvas></div></div></div>';
        raiz.querySelectorAll("[data-campo]").forEach(function (i) {
            i.oninput = function () { valores[i.dataset.campo] = i.value; fechaPasada(i); repintar(); };
            if (tipoCampo(i.dataset.campo) === "producto") buscador(i, i.nextElementSibling, function (p) {
                i.value = valores[i.dataset.campo] = p.nombre;
                campos.forEach(function (n) { if (/^(c[oó]digo|sku)/i.test(n)) { valores[n] = p.sku; raiz.querySelector('[data-campo="' + CSS.escape(n) + '"]').value = p.sku; } });
                repintar();
            });
        });
        raiz.querySelectorAll("[data-meses]").forEach(function (b) {
            b.onclick = function () { var i = b.closest(".ee-c").querySelector("input"); i.value = masMeses(+b.dataset.meses); i.oninput(); };
        });
        enlazarImprimir(); encajar();
        var p = $("[data-campo]"); if (p) p.focus();
    }
    function fechaPasada(i) {
        var a = i.closest(".ee-c").querySelector(".ee-pasada");
        if (a) a.textContent = i.value && i.value < hoy() ? "Ojo: esa fecha ya pasó." : "";
    }
    // Buscador de productos: escribe en el input y muestra resultados abajo
    function buscador(input, res, elegir) {
        var reloj, turno = 0;
        input.addEventListener("input", function () {
            clearTimeout(reloj); var q = input.value.trim(), t = ++turno;
            if (q.length < 2) { res.innerHTML = ""; return; }
            reloj = setTimeout(async function () {
                try {
                    var l = await api("GET", "/api/cafe/productos/search?limit=8&q=" + encodeURIComponent(q));
                    if (t !== turno) return;
                    res.innerHTML = l.map(function (p, n) { return '<button type="button" data-n="' + n + '"><span>' + esc(p.nombre) + '</span> <span class="ee-g">' + esc(p.sku) + "</span></button>"; }).join("");
                    res.querySelectorAll("button").forEach(function (b) { b.onclick = function () { turno++; res.innerHTML = ""; elegir(l[+b.dataset.n]); }; });
                } catch (e) { if (t === turno) res.innerHTML = '<div class="ee-nota">' + esc(e.message) + "</div>"; }
            }, 250);
        });
    }

    // ───────── vista: crear / editar ─────────
    function abrirEditor(x) {
        vista = "crear"; m = x; sel = -1; atras = []; cambiado = false; lapiz = null; cantidad = medida(m) ? medida(m).col : 1;
        dibujarEditor();
    }
    function nuevo() { abrirEditor({ nombre: "", ancho: 100, alto: 150, troquel: 0, els: [] }); }
    var AGREGAR = [["texto", "T", "Texto"], ["dato", "…", "Dato que cambia"], ["linea", "—", "Línea"], ["caja", "▭", "Recuadro"], ["dibujo", "✎", "Dibujar a mano"], ["imagen", "▧", "Foto o logo"], ["simbolo", "⚠", "Símbolos"], ["barras", "⦀", "Barras o QR"], ["producto", "☰", "Producto del sistema"]];
    function dibujarEditor() {
        var otra = medida(m) ? null : m;
        raiz.innerHTML = '<div class="ee-top"><h1>' + (m.id ? "Editar etiqueta" : "Crear etiqueta") + '</h1><span class="ee-g">' + esc(m.nombre) + '</span><span class="ee-sp"></span><button class="ee-b" data-a="deshacer">↶ Deshacer</button><button class="ee-b" data-a="modelos">Ver los modelos</button>' +
            (m.id ? '<button class="ee-b" data-a="borrarModelo">Borrar modelo</button><button class="ee-b" data-a="guardarNuevo">Guardar como nuevo</button>' : "") + '<button class="ee-b on" data-a="guardar">Guardar modelo</button></div>' +
            '<div class="ee-cu"><div class="ee-iz"><p class="ee-t">Medida</p><div class="ee-bs">' + MEDIDAS.map(function (k, i) { return '<button class="ee-b ' + (medida(m) === k ? "on" : "") + '" data-a="medida" data-i="' + i + '">' + k.nombre + (k.nota ? "<small>" + k.nota + "</small>" : "") + "</button>"; }).join("") +
            '<button class="ee-b ' + (otra ? "on" : "") + '" data-a="otraMedida">' + (otra ? esc(nombreMedida(otra)) : "+ Otra medida") + '</button></div>' + (m.ancho === m.alto ? "" : '<p class="ee-t">Posición</p><div class="ee-f ee-pos"><button class="ee-b ' + (m.alto > m.ancho ? "on" : "") + '" data-a="posicion" data-x="v">Vertical</button><button class="ee-b ' + (m.ancho > m.alto ? "on" : "") + '" data-a="posicion" data-x="h">Horizontal</button></div>') + '<p class="ee-t">Agregar</p><div class="ee-bs">' + AGREGAR.map(function (a) { return '<button class="ee-b" data-a="agregar" data-t="' + a[0] + '"><i>' + a[1] + "</i>" + a[2] + "</button>"; }).join("") + '</div><input type="file" accept="image/*" hidden></div>' +
            '<div class="ee-ce"><div class="ee-hoja"><canvas></canvas><div class="ee-capa"></div></div><div class="ee-pie"></div></div><div class="ee-de"><div class="ee-prop"></div>' + htmlImprimir() + "</div></div>";
        $("input[type=file]").onchange = subirFoto;
        $(".ee-capa").addEventListener("pointerdown", apretar);
        enlazarImprimir(); panel(); encajar();
    }
    function encajar() {
        var ce = $(".ee-ce"), cu = $(".ee-cu"); if (!ce || !m) return;
        cu.style.height = window.innerWidth > 900 ? Math.max(420, window.innerHeight - cu.getBoundingClientRect().top - window.scrollY - 14) + "px" : "";
        escala = Math.max(1, Math.min((ce.clientWidth - 48) / m.ancho, (ce.clientHeight - 84) / m.alto, 14));
        var h = $(".ee-hoja"); h.style.width = m.ancho * escala + "px"; h.style.height = m.alto * escala + "px";
        repintar();
    }
    var turnoPintar = 0;
    function repintar() {
        if (!m || !$(".ee-hoja canvas")) return;
        var vals = vista === "usar" ? valores : null, t = ++turnoPintar, k = Math.max(P, Math.ceil(escala * (window.devicePixelRatio || 1)));
        pintar($(".ee-hoja canvas"), m, vals, k);
        capa();
        preparar(m, vals).then(function () { if (t === turnoPintar && m && $(".ee-hoja canvas")) pintar($(".ee-hoja canvas"), m, vals, k); });
    }
    function capa(guia) {
        var c = $(".ee-capa"); if (!c) return;
        var h = "";
        if (m.troquel) h += m.gir ? '<div class="ee-corte lado" style="left:' + m.troquel * escala + 'px"><span>se corta acá</span></div>' : '<div class="ee-corte" style="top:' + m.troquel * escala + 'px"><span>se corta acá</span></div>';
        if (guia) h += '<div class="ee-guia" style="left:' + guia * escala + 'px"></div>';
        var e = m.els[sel];
        if (e && !lapiz) h += '<div class="ee-sel" style="left:' + e.x * escala + "px;top:" + e.y * escala + "px;width:" + e.w * escala + "px;height:" + e.h * escala + 'px"><i data-m="esq"></i>' + (e.t === "texto" || e.t === "caja" || e.t === "barras" || e.t === "linea" ? '<i data-m="' + (e.t === "linea" && e.h > e.w ? "aba" : e.t === "texto" && e.giro % 180 ? "aba" : "der") + '"></i>' : "") + "</div>";
        c.innerHTML = h; c.classList.toggle("lapiz", !!lapiz);
        var cruza = m.troquel && m.els.some(function (x) {
            var a = m.gir ? x.x : x.y, l = m.gir ? x.w : x.h, otro = m.gir ? x.h : x.w;
            return a < m.troquel - .5 && a + l > m.troquel + .5 && !(x.t === "linea" && otro > l);
        });
        $(".ee-pie").textContent = lapiz ? "Dibujá con el mouse o el dedo y tocá Listo" : cruza ? "Ojo: hay algo justo arriba del corte del troquel" : m.els.length ? "Arrastrá para mover, tirá del puntito para agrandar" : "Tocá algo de Agregar para empezar";
        $(".ee-pie").classList.toggle("ojo", !!cruza && !lapiz);
    }
    function marcar() { atras.push(clon({ els: m.els, ancho: m.ancho, alto: m.alto, troquel: m.troquel, gir: !!m.gir })); if (atras.length > 40) atras.shift(); cambiado = true; }
    function deshacer() {
        var a = atras.pop(); if (!a) return aviso("No hay nada para deshacer");
        var otra = a.ancho !== m.ancho || a.alto !== m.alto || a.troquel !== m.troquel;
        Object.assign(m, a); sel = -1; lapiz = null; cambiado = true;
        if (otra) dibujarEditor(); else { panel(); repintar(); }
    }
    function agregar(e) {
        marcar();
        e.giro = e.giro || 0;
        var z = cuerpo(m);
        if (e.x == null) e.x = z.x + (z.w - e.w) / 2;
        if (e.y == null) {
            // abajo de lo último que se agregó, si entra; si no, al medio
            var piso = m.els.reduce(function (y, o) { return o.t === "caja" || (m.gir && enTalon(m, o)) ? y : Math.max(y, o.y + o.h); }, z.y) + m.alto * .02;
            e.y = piso + e.h <= m.alto ? piso : z.y + (z.h - e.h) / 2;
        }
        m.els.push(e); acomodar(e); sel = m.els.length - 1; panel(); repintar();
    }
    function chica() { var z = cuerpo(m); return Math.min(z.w, z.h); }
    function nuevoTexto(txt, extra) { return Object.assign({ t: "texto", w: cuerpo(m).w * .88, h: 5, txt: txt, tam: Math.max(3, Math.round(chica() * .12)), negrita: true, al: "c" }, extra); }

    async function accionAgregar(t) {
        var c = chica(), z = cuerpo(m), r;
        cerrarLapiz();
        if (t === "texto") {
            agregar(nuevoTexto("Escribí acá"));
            var i = $(".ee-prop textarea"); if (i) { i.focus(); i.select(); }
        } else if (t === "linea") agregar({ t: "linea", w: z.w * .88, h: c >= 60 ? .8 : .4 });
        else if (t === "caja") agregar({ t: "caja", x: z.x + c * .04, y: z.y + c * .04, w: z.w - c * .08, h: z.h - c * .08, gr: c >= 60 ? .8 : .4 });
        else if (t === "dibujo") { lapiz = { gr: c >= 60 ? 1 : .5, i: -1 }; sel = -1; panel(); capa(); }
        else if (t === "imagen") $("input[type=file]").click();
        else if (t === "dato") {
            r = await ventana("<h3>¿Qué dato se completa cada vez?</h3><p>En la etiqueta queda el lugar, y al usar el modelo te lo pregunta.</p>" + '<div class="ee-lista">' + ["Producto", "Vence", "Lote", "Envasado"].map(function (n) { return '<button type="button" class="ee-b" data-n="' + n + '">' + n + "</button>"; }).join("") + '</div><label class="ee-c">Otro <input class="ee-in ancho" name="otro" maxlength="30" placeholder="Por ejemplo: Cantidad"></label>',
                [["Cancelar", null], ["Agregar", "otro", "on"]], function (f, cerrar) { f.querySelectorAll("[data-n]").forEach(function (b) { b.onclick = function () { cerrar("=" + b.dataset.n); }; }); });
            if (!r || !m) return;
            var n = (r.v[0] === "=" ? r.v.slice(1) : r.d.otro).replace(/[{}]/g, "").trim();
            if (n) agregar(nuevoTexto((/^(vence|lote|envasado)$/i.test(n) ? n + " " : "") + "{" + n + "}"));
        } else if (t === "simbolo") {
            r = await ventana('<h3>Símbolos</h3><div class="ee-simbolos">' + Object.keys(SIMBOLOS).map(function (k) { return '<button type="button" data-s="' + k + '"><svg viewBox="0 0 60 60" fill="none" stroke="#000" stroke-width="4" stroke-linecap="round" stroke-linejoin="round"><path d="' + SIMBOLOS[k][1] + '"/></svg>' + SIMBOLOS[k][0] + "</button>"; }).join("") + "</div>", [["Cancelar", null]],
                function (f, cerrar) { f.querySelectorAll("[data-s]").forEach(function (b) { b.onclick = function () { cerrar(b.dataset.s); }; }); });
            if (r && m) agregar({ t: "simbolo", id: r.v, w: c * .32, h: c * .32 });
        } else if (t === "barras") {
            r = await ventana('<h3>Código de barras o QR</h3><label class="ee-c">Número, texto o dirección web <input class="ee-in ancho" name="dato" maxlength="300"></label>', [["Cancelar", null], ["QR", "qr", "on"], ["Barras", "barras", "on"]]);
            if (!r || !m) return;
            var d = r.d.dato.trim(); if (!d) return aviso("Escribí qué tiene que decir el código", true);
            if (r.v === "qr") agregar({ t: "qr", dato: d, w: c * .45, h: c * .45 }); else ponerBarras(d);
        } else if (t === "producto") {
            r = await ventana('<h3>Producto del sistema</h3><input class="ee-in ancho" placeholder="Nombre o código" autocomplete="off"><div class="ee-res"></div>', [["Cancelar", null]], function (f, cerrar) { buscador(f.querySelector("input"), f.querySelector(".ee-res"), cerrar); });
            if (!r || !m) return;
            var p = r.v; agregar(nuevoTexto(p.nombre));
            if (p.sku && (r = await ventana("<h3>¿Agrego también el código de barras " + esc(p.sku) + "?</h3>", [["No", null], ["Sí, agregarlo", 1, "on"]])) && m) ponerBarras(p.sku);
        }
    }
    function ponerBarras(d) {
        if (!code128(d)) return aviso("El código de barras no acepta acentos ni ñ: usá un QR", true);
        agregar({ t: "barras", dato: d, num: true, w: cuerpo(m).w * .8, h: chica() * .3 });
        if (barrasFinas(m.els[sel])) aviso("Es muy largo para el ancho de la etiqueta: puede no leerse. Probá con un QR.", true);
    }
    function barrasFinas(e) {
        var b = code128(resolver(e.dato, null)); if (!b) return false;
        var t = 20; for (var n = 0; n < b.length; n++) t += +b[n];
        return interior(e).w * P / t < 2;
    }
    function subirFoto() {
        var f = this.files[0]; this.value = ""; if (!f) return;
        var u = URL.createObjectURL(f), i = new Image();
        i.onerror = function () { URL.revokeObjectURL(u); aviso("No pude abrir esa imagen", true); };
        i.onload = function () {
            var k = Math.min(1, 800 / Math.max(i.naturalWidth, i.naturalHeight)), c = document.createElement("canvas");
            c.width = Math.max(1, Math.round(i.naturalWidth * k)); c.height = Math.max(1, Math.round(i.naturalHeight * k));
            var x = c.getContext("2d"); x.fillStyle = "#fff"; x.fillRect(0, 0, c.width, c.height); x.drawImage(i, 0, 0, c.width, c.height);
            URL.revokeObjectURL(u);
            if (!m || vista !== "crear") return;
            var s = chica() * .6 / Math.max(c.width, c.height);
            agregar({ t: "imagen", src: c.toDataURL("image/jpeg", .85), w: c.width * s, h: c.height * s, logo: false });
        };
        i.src = u;
    }
    function cerrarLapiz() { if (!lapiz) return; sel = lapiz.i; lapiz = null; panel(); repintar(); }

    // ───────── mouse / dedo ─────────
    function punto(ev) { var r = $(".ee-hoja").getBoundingClientRect(); return [(ev.clientX - r.left) / escala, (ev.clientY - r.top) / escala]; }
    function tocado(p) {
        var tol = 8 / escala;
        for (var i = m.els.length - 1; i >= 0; i--) {
            var e = m.els[i], t = Math.min(e.w, e.h) < tol * 2 ? tol : 0;
            if (p[0] < e.x - t || p[0] > e.x + e.w + t || p[1] < e.y - t || p[1] > e.y + e.h + t) continue;
            // el recuadro vacío se agarra del borde, así se puede tocar lo de adentro
            if (e.t === "caja" && !e.lleno && p[0] > e.x + tol && p[0] < e.x + e.w - tol && p[1] > e.y + tol && p[1] < e.y + e.h - tol) continue;
            return i;
        }
        return -1;
    }
    function apretar(ev) {
        if (ev.button) return;
        ev.preventDefault();
        if (document.activeElement && document.activeElement !== document.body) document.activeElement.blur();
        var p0 = punto(ev), modo = ev.target.dataset.m || "mover", e, o, marcado = false, mover;
        if (lapiz) {
            marcar();
            var tr = [p0]; lapiz.trazos = (lapiz.trazos || []); lapiz.trazos.push(tr);
            mover = function (p) { tr.push(p); trazar(); };
            trazar();
        } else {
            if (modo === "mover") { var t = tocado(p0); if (t !== sel) { sel = t; panel(); } capa(); }
            e = m.els[sel]; if (!e) return;
            o = clon(e);
            mover = function (p) {
                var dx = p[0] - p0[0], dy = p[1] - p0[1], guia = false;
                if (!marcado) { if (Math.hypot(dx, dy) * escala < 3) return; marcar(); marcado = true; e = m.els[sel]; }
                if (modo === "mover") {
                    e.x = o.x + dx; e.y = o.y + dy;
                    var zo = zonaDe(e), medio = zo.x + zo.w / 2;
                    if (Math.abs(e.x + e.w / 2 - medio) * escala < 6) { e.x = medio - e.w / 2; guia = medio; }
                    adentro(e);
                } else agrandar(e, o, modo, dx, dy);
                repintar(); if (guia) capa(guia);
            };
        }
        function mv(x) { mover(punto(x)); }
        function fin() {
            window.removeEventListener("pointermove", mv); window.removeEventListener("pointerup", fin); window.removeEventListener("pointercancel", fin);
            if (m && vista === "crear") { if (!lapiz) panel(); capa(); }
        }
        window.addEventListener("pointermove", mv); window.addEventListener("pointerup", fin); window.addEventListener("pointercancel", fin);
    }
    function agrandar(e, o, modo, dx, dy) {
        var min = 1.5;
        if (e.t === "texto") {
            if (modo === "esq") {
                var k = Math.max(.1, Math.max((o.w + dx) / o.w, (o.h + dy) / o.h));
                e.tam = Math.min(120, Math.max(1.5, o.tam * k)); k = e.tam / o.tam; e.x = o.x; e.y = o.y; e.w = o.w * k; e.h = o.h * k;
            } else if (modo === "aba") e.h = Math.max(min, o.h + dy); else e.w = Math.max(min, o.w + dx);
            acomodar(e);
        } else if (e.t === "linea") {
            if (o.h > o.w) e.h = Math.max(min, o.h + dy); else e.w = Math.max(min, o.w + dx);
        } else if (e.t === "caja" || e.t === "barras") {
            e.w = Math.max(4, o.w + dx); if (modo === "esq") e.h = Math.max(4, o.h + dy);
        } else {
            var r = Math.max(min / Math.min(o.w, o.h), (o.w + dx) / o.w, (o.h + dy) / o.h);
            e.w = o.w * r; e.h = o.h * r;
        }
    }
    function trazar() { // el dibujo a mano es un solo elemento con todos los trazos hechos hasta tocar Listo
        var pts = [].concat.apply([], lapiz.trazos), g = lapiz.gr;
        var x0 = Math.min.apply(null, pts.map(function (p) { return p[0]; })) - g / 2, y0 = Math.min.apply(null, pts.map(function (p) { return p[1]; })) - g / 2;
        var w = Math.max.apply(null, pts.map(function (p) { return p[0]; })) + g / 2 - x0, h = Math.max.apply(null, pts.map(function (p) { return p[1]; })) + g / 2 - y0;
        var e = { t: "dibujo", x: x0, y: y0, w: w, h: h, gr: g, giro: 0, trazos: lapiz.trazos.map(function (t) { return t.map(function (p) { return [w - g > 0 ? +((p[0] - x0 - g / 2) / (w - g)).toFixed(4) : 0, h - g > 0 ? +((p[1] - y0 - g / 2) / (h - g)).toFixed(4) : 0]; }); }) };
        if (lapiz.i < 0) { m.els.push(e); lapiz.i = m.els.length - 1; } else m.els[lapiz.i] = e;
        repintar();
    }

    // ───────── panel de la derecha ─────────
    function bs(a, ops, act) { return '<div class="ee-f">' + ops.map(function (o) { return '<button class="ee-b ' + (o[1] === act ? "on" : "") + '" data-a="' + a + '" data-x="' + o[1] + '">' + o[0] + "</button>"; }).join("") + "</div>"; }
    function campo(l, h) { return '<div class="ee-c"><span class="ee-g">' + l + "</span>" + h + "</div>"; }
    var GR = function () { return chica() >= 60 ? [["Fino", .4], ["Medio", .8], ["Grueso", 2]] : [["Fino", .25], ["Medio", .4], ["Grueso", .8]]; };
    var TIT = { texto: "Texto", linea: "Línea", caja: "Recuadro", dibujo: "Dibujo", imagen: "Foto o logo", simbolo: "Símbolo", barras: "Código de barras", qr: "QR" };
    function panel() {
        var d = $(".ee-prop"); if (!d) return;
        var e = m.els[sel], h = "";
        if (lapiz) h = '<p class="ee-t">Dibujar a mano</p>' + campo("Grosor", bs("lapizGr", [["Fino", .5], ["Medio", 1], ["Grueso", 2.5]], lapiz.gr)) + '<button class="ee-b on ancho" data-a="lapizFin">Listo</button>';
        else if (e) {
            h = '<p class="ee-t">' + TIT[e.t] + "</p>";
            if (e.t === "texto") h += campo("Qué dice", '<textarea class="ee-in ancho" rows="2" aria-label="Qué dice">' + esc(e.txt) + "</textarea>") + (e.txt.search(RE) >= 0 ? '<div class="ee-nota">Lo que está entre { } se completa al usar el modelo.</div>' : "") + campo("Tamaño", '<div class="ee-f"><button class="ee-b" data-a="tam" data-x="-1">A−</button><button class="ee-b" data-a="tam" data-x="1">A+</button><button class="ee-b" data-a="todoAncho">Todo el ancho</button></div>') +
                campo("Estilo", '<div class="ee-f"><button class="ee-b ' + (e.negrita ? "on" : "") + '" data-a="prop" data-x="negrita">Negrita</button><button class="ee-b ' + (e.inv ? "on" : "") + '" data-a="prop" data-x="inv">Fondo negro</button></div>');
            if (e.t === "linea") h += campo("Grosor", bs("lineaGr", GR(), Math.min(e.w, e.h))) + campo("Tipo", '<div class="ee-f"><button class="ee-b ' + (e.punt ? "on" : "") + '" data-a="prop" data-x="punt">Punteada</button></div>');
            if (e.t === "caja") h += campo("Borde", bs("gr", GR(), e.gr)) + campo("Tipo", '<div class="ee-f"><button class="ee-b ' + (e.redondo ? "on" : "") + '" data-a="prop" data-x="redondo">Redondeado</button><button class="ee-b ' + (e.lleno ? "on" : "") + '" data-a="prop" data-x="lleno">Relleno</button></div>');
            if (e.t === "imagen") h += campo("Se imprime como", '<div class="ee-f"><button class="ee-b ' + (e.logo ? "" : "on") + '" data-a="logo" data-x="0">Foto</button><button class="ee-b ' + (e.logo ? "on" : "") + '" data-a="logo" data-x="1">Logo o letras</button></div>');
            if (e.t === "barras" || e.t === "qr") h += campo("Qué contiene", '<input class="ee-in ancho" maxlength="300" aria-label="Qué contiene" value="' + esc(e.dato) + '">') + (e.t === "barras" && barrasFinas(e) ? '<div class="ee-nota ojo">Muy finito: agrandalo o usá un QR para que se lea bien.</div>' : "");
            h += campo("Lugar", bs("lugar", [["Izq.", "i"], ["Centro", "c"], ["Der.", "d"]], e.t === "texto" ? e.al : ""));
            h += '<div class="ee-f ee-c"><button class="ee-b" data-a="girar">Girar</button><button class="ee-b" data-a="duplicar">Copiar</button><button class="ee-b" data-a="borrar">Borrar</button></div>';
        }
        d.innerHTML = h ? h + "<hr>" : "";
        var i = d.querySelector("textarea, input"), marcado = false;
        if (i) i.oninput = function () {
            var x = m.els[sel]; if (!x) return;
            if (!marcado) { marcar(); marcado = true; x = m.els[sel]; }
            if (x.t === "texto") { x.txt = i.value; acomodar(x); } else x.dato = i.value;
            repintar();
        };
    }
    function conSel(f) { var e = m.els[sel]; if (!e) return; marcar(); f(e); acomodar(e); panel(); repintar(); }

    // Pasa todo a otra medida o posición: el cuerpo al cuerpo y el talón al talón, achicando o agrandando parejo
    function pasarA(n) {
        marcar();
        var v = { ancho: m.ancho, alto: m.alto, troquel: m.troquel, gir: m.gir };
        function llevar(e, de, a) {
            var k = Math.min(a.w / de.w, a.h / de.h);
            e.x = a.x + (a.w - de.w * k) / 2 + (e.x - de.x) * k; e.y = a.y + (a.h - de.h * k) / 2 + (e.y - de.y) * k; e.w *= k; e.h *= k;
            if (e.tam) e.tam *= k; if (e.gr) e.gr *= k;
        }
        m.els.forEach(function (e) {
            var t = enTalon(v, e);
            if (t && n.troquel) llevar(e, talon(v), talon(n)); else llevar(e, cuerpo(v), cuerpo(n));
            if (t && !n.troquel) { e.x = Math.max(0, e.x); e.y = Math.max(0, e.y); }
        });
        m.ancho = n.ancho; m.alto = n.alto; m.troquel = n.troquel; m.gir = n.gir;
        m.els.forEach(acomodar);
        sel = -1; lapiz = null;
    }
    function cambiarMedida(n, gir) { // n = medida del rollo
        var h = papel(m);
        if (gir === undefined) gir = !!m.gir && (h.ancho > h.alto) === (n.ancho > n.alto);
        if (n.ancho === h.ancho && n.alto === h.alto && n.troquel === m.troquel && gir === !!m.gir) return;
        pasarA({ ancho: gir ? n.alto : n.ancho, alto: gir ? n.ancho : n.alto, troquel: n.troquel, gir: gir });
        cantidad = medida(m) ? medida(m).col : 1;
        dibujarEditor();
    }
    function posicion(x) {
        if ((m.ancho > m.alto) === (x === "h")) return;
        pasarA({ ancho: m.alto, alto: m.ancho, troquel: m.troquel, gir: !m.gir });
        dibujarEditor();
    }
    async function otraMedida() {
        var r = await ventana('<h3>Otra medida</h3><div class="ee-f"><label class="ee-c">Ancho (cm) <input class="ee-in ancho" name="a" inputmode="decimal" value="' + cm(papel(m).ancho) + '"></label><label class="ee-c">Alto (cm) <input class="ee-in ancho" name="h" inputmode="decimal" value="' + cm(papel(m).alto) + '"></label></div>', [["Cancelar", null], ["Usar", 1, "on"]]);
        if (!r || !m) return;
        var a = Math.round(parseFloat(r.d.a.replace(",", ".")) * 100) / 10, h = Math.round(parseFloat(r.d.h.replace(",", ".")) * 100) / 10;
        var gir; if (a > 104 && h <= 104) { gir = a; a = h; h = gir; gir = true; } // 15 × 10 = el rollo de 10 × 15 acostado
        if (!(a >= 15 && a <= 104 && h >= 10 && h <= 300)) return aviso("El ancho va de 1,5 a 10,4 cm y el alto de 1 a 30 cm", true);
        cambiarMedida(MEDIDAS.find(function (k) { return k.ancho === a && k.alto === h; }) || { ancho: a, alto: h, troquel: 0 }, gir);
    }
    async function guardar(comoNuevo) {
        cerrarLapiz();
        if (!m.els.length) return aviso("La etiqueta está vacía", true);
        var esNuevo = comoNuevo || !m.id, nombre = m.nombre;
        if (esNuevo) {
            var r = await ventana('<h3>Guardar modelo</h3><label class="ee-c">Nombre <input class="ee-in ancho" name="n" maxlength="100" value="' + esc(comoNuevo ? m.nombre + " (copia)" : m.nombre) + '"></label><p>Lo van a ver todos los que usan el sistema.</p>', [["Cancelar", null], ["Guardar", 1, "on"]]);
            if (!r || !m) return;
            nombre = r.d.n.trim(); if (!nombre) return aviso("Ponele un nombre al modelo", true);
        }
        var este = m, els = JSON.stringify(m.els), h = papel(m), diseno = m.gir ? JSON.stringify([{ t: "hoja", gir: true }].concat(m.els)) : els;
        try {
            var d = await api(esNuevo ? "POST" : "PUT", "/api/etiquetas-modelos" + (esNuevo ? "" : "/" + m.id), { nombre: nombre, ancho: h.ancho, alto: h.alto, troquel: m.troquel, diseno: diseno, version: m.version || 0 });
            este.id = d.id; este.nombre = d.nombre; este.version = d.version;
            if (m === este && vista === "crear") { if (JSON.stringify(m.els) === els) cambiado = false; var s = sel; dibujarEditor(); sel = s; panel(); capa(); }
            aviso("Modelo guardado");
        } catch (e) { aviso(e.message, true); }
    }
    async function borrarModelo() {
        if (!(await ventana("<h3>¿Borrar el modelo “" + esc(m.nombre) + "”?</h3><p>Deja de aparecer para todos.</p>", [["Cancelar", null], ["Borrar", 1, "on"]])) || !m) return;
        try { await api("DELETE", "/api/etiquetas-modelos/" + m.id); cambiado = false; verModelos(); } catch (e) { aviso(e.message, true); }
    }
    async function salir() {
        if (vista === "crear" && cambiado && !(await ventana("<h3>Hay cambios sin guardar</h3><p>Si salís ahora se pierden.</p>", [["Salir sin guardar", 1], ["Seguir editando", null, "on"]]))) return;
        cambiado = false; verModelos();
    }

    // ───────── botones ─────────
    var ACC = {
        nueva: nuevo, modelos: salir, deshacer: deshacer, borrarModelo: borrarModelo, otraMedida: otraMedida,
        guardar: function () { guardar(false); }, guardarNuevo: function () { guardar(true); },
        usar: function (b) { abrirUsar(modelo(b)); },
        editar: function (b) { abrirEditor(clon(modelo(b))); },
        copiar: function (b) { var x = clon(modelo(b)); delete x.id; delete x.version; x.nombre += " (copia)"; abrirEditor(x); cambiado = true; },
        posicion: function (b) { posicion(b.dataset.x); },
        medida: function (b) { cambiarMedida(MEDIDAS[+b.dataset.i]); },
        agregar: function (b) { accionAgregar(b.dataset.t); },
        imprimir: function () { imprimir(false); }, ventana: function () { imprimir(true); },
        impresora: async function () { var l = await window.zebraListar(); if (l.length) elegirImpresora(l); else aviso("No encontré el programa de la impresora (Zebra Browser Print o QZ Tray) abierto en esta compu", true); },
        menos: function () { cantidad = Math.max(1, cantidad - 1); $(".ee-cant").value = cantidad; botonImprimir(); },
        mas: function () { cantidad = Math.min(500, cantidad + 1); $(".ee-cant").value = cantidad; botonImprimir(); },
        tam: function (b) { conSel(function (e) { var k = b.dataset.x > 0 ? 1.12 : 1 / 1.12; e.tam = Math.min(120, Math.max(1.5, e.tam * k)); }); },
        todoAncho: function () {
            conSel(function (e) {
                var z = zonaDe(e), mar = z.w * .05, g = e.giro % 180, largo = (g ? z.h : z.w) - mar * 2;
                e.tam = Math.min(120, e.tam * largo / renglones(resolver(e.txt, null) || " ", e.tam, e.negrita, 1e6).max * .995);
                if (g) { e.h = largo; e.y = z.y + mar; } else { e.w = largo; e.x = z.x + mar; }
            });
        },
        prop: function (b) { conSel(function (e) { e[b.dataset.x] = !e[b.dataset.x]; }); },
        logo: function (b) { conSel(function (e) { e.logo = b.dataset.x === "1"; }); },
        gr: function (b) { conSel(function (e) { e.gr = +b.dataset.x; }); },
        lineaGr: function (b) { conSel(function (e) { if (e.h > e.w) e.w = +b.dataset.x; else e.h = +b.dataset.x; }); },
        lugar: function (b) {
            conSel(function (e) {
                var l = b.dataset.x, z = zonaDe(e), mar = z.w * .04;
                if (e.t === "texto" && !(e.giro % 180)) { e.al = l; if (e.w < z.w - mar * 2) { e.x = z.x + mar; e.w = z.w - mar * 2; } }
                else e.x = z.x + (l === "i" ? mar : l === "d" ? z.w - e.w - mar : (z.w - e.w) / 2);
            });
        },
        girar: function () { conSel(function (e) { var cx = e.x + e.w / 2, cy = e.y + e.h / 2, w = e.w; e.w = e.h; e.h = w; e.x = cx - e.w / 2; e.y = cy - e.h / 2; if (e.t !== "linea" && e.t !== "caja") e.giro = ((e.giro || 0) + 90) % 360; }); },
        duplicar: function () { var e = m.els[sel]; if (!e) return; e = clon(e); e.x += 3; e.y += 3; agregar(e); },
        borrar: function () { if (!m.els[sel]) return; marcar(); m.els.splice(sel, 1); sel = -1; panel(); repintar(); },
        lapizGr: function (b) { lapiz.gr = +b.dataset.x; panel(); if (lapiz.trazos) { marcar(); trazar(); } },
        lapizFin: cerrarLapiz
    };
    function modelo(b) { return m && m.id === +b.dataset.id ? m : modelos.find(function (x) { return x.id === +b.dataset.id; }); }
    function teclas(ev) {
        if (vista !== "crear" || /INPUT|TEXTAREA|SELECT/.test(ev.target.tagName) || raiz.querySelector(".ee-fondo")) return;
        if ((ev.ctrlKey || ev.metaKey) && ev.key.toLowerCase() === "z") { ev.preventDefault(); return deshacer(); }
        var e = m.els[sel], d = { ArrowLeft: [-.5, 0], ArrowRight: [.5, 0], ArrowUp: [0, -.5], ArrowDown: [0, .5] }[ev.key];
        if (!e || lapiz) return;
        if (ev.key === "Delete" || ev.key === "Backspace") { ev.preventDefault(); ACC.borrar(); }
        else if (d) { ev.preventDefault(); if (!ev.repeat) marcar(); e = m.els[sel]; e.x += d[0]; e.y += d[1]; adentro(e); repintar(); }
    }

    window.etiquetasEditor = {
        montar: function (el, operador) {
            this.desmontar();
            raiz = el; op = operador; buscar = "";
            var clic = function (ev) { var b = ev.target.closest("[data-a]"); if (b && raiz.contains(b) && !b.disabled) ACC[b.dataset.a](b); };
            raiz.addEventListener("click", clic);
            document.addEventListener("keydown", teclas);
            window.addEventListener("resize", encajar);
            limpiezas = [function () { el.removeEventListener("click", clic); document.removeEventListener("keydown", teclas); window.removeEventListener("resize", encajar); }];
            verModelos();
        },
        desmontar: function () { limpiezas.forEach(function (f) { f(); }); limpiezas = []; m = null; vista = ""; imagenes = {}; },
        _prueba: { armar: armarTrabajo, code128: code128, actual: function () { return m; } }
    };
})();
