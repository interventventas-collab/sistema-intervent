// 2026-12-19: baja la temporada de vacaciones como imagen (PNG) o PDF (A4 acostado) para mandarla.
// Dibuja lo mismo que la pantalla a partir de los datos que arma NomVacaciones.razor; no pasa por la API.
(function () {
    const ANCHO = 1600, M = 32, NOMBRE = 150, TOTAL = 100, FILA = 54, ESCALA = 2;
    const NEGRO = '#111827', GRIS = '#6b7280', LINEA = '#e5e7eb', LINEA_MES = '#9ca3af';

    function dibujar(d) {
        const x0 = M + NOMBRE, w = ANCHO - M * 2 - NOMBRE - TOTAL, dia = w / d.dias;
        const yMes = 100, yFilas = 166, yFin = yFilas + d.filas.length * FILA, alto = yFin + 56;
        const cv = document.createElement('canvas');
        cv.width = ANCHO * ESCALA; cv.height = alto * ESCALA;
        const g = cv.getContext('2d');
        g.scale(ESCALA, ESCALA);
        const familia = getComputedStyle(document.body).fontFamily || 'Arial, sans-serif';
        const txt = (t, x, y, tam, color, peso, lado) => {
            g.font = `${peso || 400} ${tam}px ${familia}`;
            g.fillStyle = color; g.textAlign = lado || 'left'; g.textBaseline = 'middle';
            g.fillText(t, x, y);
        };
        const linea = (x1, y1, x2, y2, color) => {
            g.strokeStyle = color; g.lineWidth = 1; g.setLineDash([]);
            g.beginPath(); g.moveTo(x1, y1); g.lineTo(x2, y2); g.stroke();
        };

        g.fillStyle = '#fff'; g.fillRect(0, 0, ANCHO, alto);
        txt(d.titulo, M, 44, 26, NEGRO, 700);
        txt(d.subtitulo, M, 72, 15, GRIS);
        txt(d.actualizado, ANCHO - M, 58, 15, GRIS, 400, 'right');

        g.fillStyle = '#f3f4f6';
        d.findes.forEach(o => g.fillRect(x0 + o * dia, yFilas, dia + 0.5, yFin - yFilas));
        g.fillStyle = '#fde68a';
        d.feriados.forEach(o => g.fillRect(x0 + o * dia, yFilas, dia + 0.5, yFin - yFilas));

        const muchos = d.meses.length > 6;
        d.meses.forEach(m => {
            const x = x0 + m.off * dia;
            linea(x, yMes, x, yFin, LINEA_MES);
            txt(muchos ? m.corto : m.texto, x + 8, yMes + 16, muchos ? 14 : 17, NEGRO, 700);
        });
        d.lunes.forEach(l => txt(String(l.dia), x0 + l.off * dia + 2, yFilas - 14, muchos ? 10 : 13, GRIS));
        txt('Empleado', M, yFilas - 14, 13, GRIS);
        txt('Total', ANCHO - M, yFilas - 14, 13, GRIS, 400, 'right');
        linea(M, yFilas, ANCHO - M, yFilas, LINEA_MES);

        d.filas.forEach((f, i) => {
            const y = yFilas + i * FILA, medio = y + FILA / 2;
            linea(M, y + FILA, ANCHO - M, y + FILA, LINEA);
            g.fillStyle = f.color; g.beginPath(); g.arc(M + 6, medio, 6, 0, Math.PI * 2); g.fill();
            txt(f.nombre, M + 22, medio, 17, NEGRO, 700);
            txt(f.total, ANCHO - M, medio, 16, NEGRO, 700, 'right');
            if (!f.barras.length) {
                g.font = `400 15px ${familia}`;
                g.fillStyle = '#fff'; g.fillRect(x0 + 8, medio - 11, g.measureText('Sin vacaciones cargadas').width + 12, 22);
                txt('Sin vacaciones cargadas', x0 + 14, medio, 15, GRIS);
            }
            f.barras.forEach(b => {
                const x = x0 + b.off * dia, an = b.dias * dia;
                g.beginPath(); g.roundRect(x + 1, medio - 17, an - 2, 34, 6);
                if (b.pedida) {
                    g.fillStyle = '#fff'; g.fill();
                    g.strokeStyle = f.color; g.lineWidth = 2; g.setLineDash([6, 4]); g.stroke(); g.setLineDash([]);
                } else { g.fillStyle = f.color; g.fill(); }
                g.font = `700 14px ${familia}`;
                const tw = g.measureText(b.texto).width;
                if (tw + 8 <= an) txt(b.texto, x + an / 2, medio, 14, b.pedida ? f.color : '#fff', 700, 'center');
                else if (x + an + tw + 8 < x0 + w) txt(b.texto, x + an + 6, medio, 14, NEGRO, 700);
                else txt(b.texto, x - 6, medio, 14, NEGRO, 700, 'right');
            });
        });

        // Referencias
        let x = M; const yl = yFin + 26;
        const ref = (color, t, punteado) => {
            g.fillStyle = color; g.fillRect(x, yl - 6, 12, 12);
            g.strokeStyle = punteado ? GRIS : '#d1d5db'; g.lineWidth = 1; g.setLineDash(punteado ? [3, 2] : []);
            g.strokeRect(x, yl - 6, 12, 12); g.setLineDash([]);
            txt(t, x + 18, yl, 14, GRIS);
            x += 18 + g.measureText(t).width + 18;
        };
        ref('#f3f4f6', 'fin de semana');
        if (d.feriados.length) ref('#fde68a', 'feriado');
        if (d.filas.some(f => f.barras.some(b => b.pedida))) ref('#fff', 'pedidas, falta aprobar', true);
        txt('Los números de arriba son los lunes.', x, yl, 14, GRIS);
        return cv;
    }

    // PDF de una hoja A4 acostada con la imagen adentro.
    function armarPdf(cv) {
        const jpg = Uint8Array.from(atob(cv.toDataURL('image/jpeg', 0.95).split(',')[1]), c => c.charCodeAt(0));
        const W = 841.89, H = 595.28, mg = 24;
        const k = Math.min((W - mg * 2) / cv.width, (H - mg * 2) / cv.height);
        const iw = cv.width * k, ih = cv.height * k;
        const dib = `q ${iw.toFixed(2)} 0 0 ${ih.toFixed(2)} ${((W - iw) / 2).toFixed(2)} ${(H - mg - ih).toFixed(2)} cm /Im0 Do Q`;
        const partes = [], pos = []; let largo = 0;
        const enc = new TextEncoder();
        const add = p => { const b = typeof p === 'string' ? enc.encode(p) : p; partes.push(b); largo += b.length; };
        const obj = (n, ...cont) => { pos[n] = largo; add(`${n} 0 obj\n`); cont.forEach(add); add('\nendobj\n'); };
        add('%PDF-1.4\n');
        obj(1, '<</Type/Catalog/Pages 2 0 R>>');
        obj(2, '<</Type/Pages/Kids[3 0 R]/Count 1>>');
        obj(3, `<</Type/Page/Parent 2 0 R/MediaBox[0 0 ${W} ${H}]/Resources<</XObject<</Im0 4 0 R>>>>/Contents 5 0 R>>`);
        obj(4, `<</Type/XObject/Subtype/Image/Width ${cv.width}/Height ${cv.height}/ColorSpace/DeviceRGB/BitsPerComponent 8/Filter/DCTDecode/Length ${jpg.length}>>\nstream\n`, jpg, '\nendstream');
        obj(5, `<</Length ${dib.length}>>\nstream\n${dib}\nendstream`);
        const xref = largo;
        add('xref\n0 6\n0000000000 65535 f \n');
        for (let n = 1; n <= 5; n++) add(String(pos[n]).padStart(10, '0') + ' 00000 n \n');
        add(`trailer\n<</Size 6/Root 1 0 R>>\nstartxref\n${xref}\n%%EOF`);
        return new Blob(partes, { type: 'application/pdf' });
    }

    window.vacacionesDescargar = async function (datos, tipo, nombre) {
        await document.fonts.ready;
        const cv = dibujar(datos);
        const blob = tipo === 'pdf' ? armarPdf(cv) : await new Promise(r => cv.toBlob(r, 'image/png'));
        if (!blob) throw new Error('el navegador no pudo armar la imagen');
        const a = document.createElement('a');
        a.href = URL.createObjectURL(blob);
        a.download = nombre;
        document.body.appendChild(a); a.click(); a.remove();
        setTimeout(() => URL.revokeObjectURL(a.href), 60000);
    };
})();
