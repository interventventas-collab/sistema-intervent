// 2026-11-30: ☁ Nube — subir archivos con barrita de avance (el navegador manda el archivo directo,
// sin pasar por la memoria de Blazor: sirve para instaladores grandes) + "ding" de Compartir.
(function () {
  window.nubeElegir = function (inputId) {
    const el = document.getElementById(inputId);
    if (el) { el.value = ''; el.click(); }
  };

  // Sube los archivos del <input> o del último drop. dotnet.invokeMethodAsync('Avance', nombre, pct)
  // y al final devuelve [{nombre, ok, error}].
  let soltados = null;
  window.nubeEngancharDrop = function (zonaId, dotnet) {
    const z = document.getElementById(zonaId);
    if (!z || z._nubeOk) return;
    z._nubeOk = true;
    const on = (e) => { e.preventDefault(); z.classList.add('nube-drop-on'); };
    const off = (e) => { e.preventDefault(); z.classList.remove('nube-drop-on'); };
    z.addEventListener('dragenter', on); z.addEventListener('dragover', on);
    z.addEventListener('dragleave', off);
    z.addEventListener('drop', (e) => {
      off(e);
      if (!e.dataTransfer || !e.dataTransfer.files || !e.dataTransfer.files.length) return;
      soltados = Array.from(e.dataTransfer.files);
      dotnet.invokeMethodAsync('Soltaron', soltados.map(f => f.name));
    });
  };

  window.nubeSubir = async function (inputId, seccionId, nota, por, dotnet) {
    let files = [];
    if (inputId) {
      const el = document.getElementById(inputId);
      files = el && el.files ? Array.from(el.files) : [];
    } else if (soltados) { files = soltados; soltados = null; }
    const res = [];
    for (const f of files) {
      const r = await new Promise((resolve) => {
        const fd = new FormData();
        fd.append('seccionId', String(seccionId));
        fd.append('nota', nota || '');
        fd.append('por', por || '');
        fd.append('archivo', f, f.name);
        const x = new XMLHttpRequest();
        x.open('POST', '/api/nube/archivos');
        x.withCredentials = true;
        x.upload.onprogress = (ev) => {
          if (ev.lengthComputable) dotnet.invokeMethodAsync('Avance', f.name, Math.round(ev.loaded * 100 / ev.total));
        };
        x.onload = () => {
          let err = null;
          if (x.status < 200 || x.status >= 300) {
            try { err = JSON.parse(x.responseText).error; } catch { }
            err = err || (x.status === 413 ? 'El archivo es muy grande' : x.status === 403 ? 'No tenés permiso para subir' : 'Error ' + x.status);
          }
          resolve({ nombre: f.name, ok: !err, error: err });
        };
        x.onerror = () => resolve({ nombre: f.name, ok: false, error: 'Se cortó la conexión' });
        x.send(fd);
      });
      res.push(r);
    }
    return res;
  };

  // Ding: dos notas. Urgente = más fuerte y tres veces.
  window.nubeDing = function (urgente) {
    try {
      const C = window.AudioContext || window.webkitAudioContext;
      const ctx = new C();
      const vol = urgente ? 0.5 : 0.22;
      const veces = urgente ? 3 : 1;
      for (let k = 0; k < veces; k++) {
        [[880, 0], [1320, 0.16]].forEach(([fr, t0]) => {
          const t = ctx.currentTime + k * 0.55 + t0;
          const o = ctx.createOscillator(), g = ctx.createGain();
          o.type = 'sine'; o.frequency.value = fr;
          g.gain.setValueAtTime(0.0001, t);
          g.gain.exponentialRampToValueAtTime(vol, t + 0.02);
          g.gain.exponentialRampToValueAtTime(0.0001, t + 0.4);
          o.connect(g); g.connect(ctx.destination); o.start(t); o.stop(t + 0.45);
        });
      }
      setTimeout(() => ctx.close(), 2500);
    } catch { }
  };

  window.nubeBajar = function (url) {
    const a = document.createElement('a');
    a.href = url; a.download = ''; document.body.appendChild(a); a.click(); a.remove();
  };
})();
