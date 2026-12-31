// 2026-11-28: imprimir un PDF sin descargarlo. Se carga en un iframe invisible
// (mismo sitio) y se abre el cuadro de impresión del navegador directo.
window.imprimirPdfSinBajar = function (url) {
    var viejo = document.getElementById('imprimir-pdf-frame');
    if (viejo) viejo.remove();
    var f = document.createElement('iframe');
    f.id = 'imprimir-pdf-frame';
    f.style.cssText = 'position:fixed;right:0;bottom:0;width:1px;height:1px;border:0;opacity:0;pointer-events:none;';
    f.onload = function () {
        setTimeout(function () {
            try { f.contentWindow.focus(); f.contentWindow.print(); }
            catch (e) { window.open(url, '_blank'); }
        }, 400);
    };
    f.src = url;
    document.body.appendChild(f);
};

// 2026-12-30: lo mismo con el PDF que ya viene en la respuesta (celu del depósito, que entra con clave y no con link).
// En el celu no se puede imprimir desde un cuadro invisible: se baja el PDF y se imprime o comparte desde ahí.
window.imprimirPdfBase64 = function (nombre, base64) {
    var bin = atob(base64), bytes = new Uint8Array(bin.length);
    for (var i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
    var url = URL.createObjectURL(new Blob([bytes], { type: 'application/pdf' }));
    if (window.matchMedia('(pointer: coarse)').matches) {
        var a = document.createElement('a');
        a.href = url; a.download = nombre;
        document.body.appendChild(a); a.click(); a.remove();
    } else window.imprimirPdfSinBajar(url);
    setTimeout(function () { URL.revokeObjectURL(url); }, 600000);
};

window.enfocarEnPc = function (id) {
    if (window.matchMedia('(pointer: coarse)').matches) return;
    var e = document.getElementById(id);
    if (e) { e.focus(); if (e.select) e.select(); }
};

// 2026-12-31: al bajar con las flechas, la opción marcada queda siempre a la vista.
window.verOpcion = function (id) {
    var e = document.getElementById(id);
    if (e) e.scrollIntoView({ block: 'nearest' });
};
