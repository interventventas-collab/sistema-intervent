// 2026-11-26: telefono dentro del sistema.
// El navegador se conecta a la central telefonica (Asterisk, carpeta telefonia/) como
// interno 103, por wss://DOMINIO/telefono-ws (Caddy lo pasa a la central).
// La pantalla (Shared/TelefonoSistema.razor) llama a estas funciones y recibe avisos
// por dotnet.invokeMethodAsync: OnEstado, OnEntrante, OnLlamando, OnHablando, OnFin.
(function () {
    const LIB = 'js/lib/jssip-3.13.9.min.js?v=20261202';
    let ua = null, sesion = null, dotnet = null, cfg = null;
    let audioRemoto = null, ring = null;
    // 02/12/2026: datos de la llamada en curso, para que la pantalla se pueda "reenganchar"
    // si Blazor la vuelve a dibujar (ej. el repartidor toca 🔄 hablando).
    let enCurso = null;   // { num, nom, hablando, desde }
    let wakeLock = null, iceTimer = null;

    // ---- 02/12/2026: que la llamada aguante en el celu ----
    // 1) pantalla prendida mientras dura la llamada (si la apagan con el botón, sigue igual)
    async function pantallaOn() {
        try { if ('wakeLock' in navigator && !wakeLock && document.visibilityState === 'visible') {
            wakeLock = await navigator.wakeLock.request('screen');
            wakeLock.addEventListener('release', () => { wakeLock = null; });
        } } catch (e) { wakeLock = null; }
    }
    function pantallaOff() { try { if (wakeLock) wakeLock.release(); } catch (e) { } wakeLock = null; }
    // 2) la llamada figura como "sonido en curso" en el celu: Android no duerme tan fácil la página
    function avisoCelu(nom) {
        try {
            if (!('mediaSession' in navigator)) return;
            if (nom) {
                navigator.mediaSession.metadata = new MediaMetadata({ title: 'Llamada en curso', artist: nom });
                navigator.mediaSession.playbackState = 'playing';
            } else {
                navigator.mediaSession.metadata = null;
                navigator.mediaSession.playbackState = 'none';
            }
        } catch (e) { }
    }
    // 3) si la conexión se traba (cambio de antena, celu en segundo plano), NO colgar:
    // se intenta reconectar y recién se corta si a los 45 s sigue sin volver.
    function reconectar() {
        const s = sesion;
        if (!s || !s.isEstablished()) return;
        try { s.renegotiate({ rtcOfferConstraints: { iceRestart: true } }); } catch (e) { }
    }
    function iceFallo(s) {
        reconectar();
        if (iceTimer) return;
        iceTimer = setTimeout(() => {
            iceTimer = null;
            const st = s.connection && s.connection.iceConnectionState;
            if (sesion === s && st !== 'connected' && st !== 'completed') { try { s.terminate(); } catch (e) { } }
        }, 45000);
    }
    document.addEventListener('visibilitychange', () => {
        if (document.visibilityState !== 'visible' || !sesion) return;
        if (enCurso && enCurso.hablando) pantallaOn();
        const st = sesion.connection && sesion.connection.iceConnectionState;
        if (st === 'failed' || st === 'disconnected') reconectar();
        if (audioRemoto && audioRemoto.paused) audioRemoto.play().catch(() => { });
    });

    function cargarLib() {
        if (window.JsSIP) return Promise.resolve();
        return new Promise((ok, mal) => {
            const s = document.createElement('script');
            s.src = LIB; s.onload = ok; s.onerror = () => mal(new Error('no cargo jssip'));
            document.head.appendChild(s);
        });
    }

    function avisar(metodo, ...args) {
        if (!dotnet) return;
        try { dotnet.invokeMethodAsync(metodo, ...args); } catch (e) { /* pantalla cerrada */ }
    }

    // ---- timbre: tono de llamada hecho con el parlante de la compu (sin archivos) ----
    function timbreOn() {
        timbreOff();
        try {
            const ctx = new (window.AudioContext || window.webkitAudioContext)();
            const gain = ctx.createGain(); gain.gain.value = 0; gain.connect(ctx.destination);
            [440, 480].forEach(f => { const o = ctx.createOscillator(); o.frequency.value = f; o.connect(gain); o.start(); });
            let on = false;
            const t = setInterval(() => { on = !on; gain.gain.value = on ? 0.15 : 0; }, 1000);
            gain.gain.value = 0.15; on = true;
            ring = { ctx, t };
        } catch (e) { ring = null; }
    }
    function timbreOff() {
        if (!ring) return;
        clearInterval(ring.t);
        try { ring.ctx.close(); } catch (e) { }
        ring = null;
    }

    // ---- 31/12/2026: tono de llamada para el que LLAMA (el "tuuu... tuuu..." mientras suena
    // del otro lado). La central solo avisa "esta sonando" (180), el sonido lo hace el navegador.
    // Tono argentino: 425 Hz, 1 s suena y 4 s silencio.
    let tono = null;
    function tonoOn() {
        if (tono) return;
        try {
            const ctx = new (window.AudioContext || window.webkitAudioContext)();
            const gain = ctx.createGain(); gain.gain.value = 0; gain.connect(ctx.destination);
            const o = ctx.createOscillator(); o.frequency.value = 425; o.connect(gain); o.start();
            const sonar = () => {
                const t = ctx.currentTime;
                gain.gain.setTargetAtTime(0.12, t, 0.01);
                gain.gain.setTargetAtTime(0, t + 1, 0.01);
            };
            sonar();
            tono = { ctx, t: setInterval(sonar, 5000) };
        } catch (e) { tono = null; }
    }
    function tonoOff() {
        if (!tono) return;
        clearInterval(tono.t);
        try { tono.ctx.close(); } catch (e) { }
        tono = null;
    }

    function nombreDe(s) {
        const id = s.remote_identity;
        const num = (id && id.uri && id.uri.user) || '';
        const nom = (id && id.display_name) || '';
        return { num, nom };
    }

    function opcionesMedia() {
        return {
            mediaConstraints: { audio: true, video: false },
            pcConfig: { iceServers: [{ urls: 'stun:stun.l.google.com:19302' }] },
            rtcOfferConstraints: { offerToReceiveAudio: true, offerToReceiveVideo: false }
        };
    }

    function engancharAudio(s) {
        s.on('peerconnection', ev => {
            ev.peerconnection.addEventListener('track', t => {
                if (!audioRemoto) {
                    audioRemoto = document.createElement('audio');
                    audioRemoto.autoplay = true;
                    document.body.appendChild(audioRemoto);
                }
                audioRemoto.srcObject = t.streams[0];
                audioRemoto.play().catch(() => { });
            });
        });
        // si la llamada es saliente la peerconnection ya existe
        if (s.connection) {
            s.connection.addEventListener('track', t => {
                if (!audioRemoto) {
                    audioRemoto = document.createElement('audio');
                    audioRemoto.autoplay = true;
                    document.body.appendChild(audioRemoto);
                }
                audioRemoto.srcObject = t.streams[0];
                audioRemoto.play().catch(() => { });
            });
        }
    }

    function nuevaSesion(s, entrante, req) {
        if (sesion) { // ya hay una llamada: rechazar la nueva como "ocupado"
            if (entrante) s.terminate({ status_code: 486 });
            return;
        }
        sesion = s;
        const { num, nom } = nombreDe(s);
        enCurso = { num, nom, hablando: false, desde: 0 };
        engancharAudio(s);
        s.on('icefailed', () => iceFallo(s));
        s.on('peerconnection', ev => ev.peerconnection.addEventListener('iceconnectionstatechange', () => {
            const st = ev.peerconnection.iceConnectionState;
            if ((st === 'connected' || st === 'completed') && iceTimer) { clearTimeout(iceTimer); iceTimer = null; }
        }));
        // JsSIP espera a juntar TODAS las direcciones de red antes de mandar la llamada y eso
        // puede tardar mucho (o no terminar). Con la primera direccion publica, o a los 1,5 s,
        // alcanza: la central esta en una IP publica.
        let listo = null;
        s.on('icecandidate', e => {
            if (!listo) listo = setTimeout(() => { try { e.ready(); } catch (x) { } }, 1500);
            if (e.candidate && e.candidate.type === 'srflx') { clearTimeout(listo); try { e.ready(); } catch (x) { } }
        });
        // el otro telefono empezo a sonar: tono para el que llama (hasta que atiendan o se corte)
        if (!entrante) s.on('progress', () => { if (sesion === s && !s.isEstablished()) tonoOn(); });
        s.on('accepted', () => {
            timbreOff(); tonoOff();
            if (enCurso) { enCurso.hablando = true; enCurso.desde = Date.now(); }
            pantallaOn(); avisoCelu(nom || num);
            avisar('OnHablando', num, nom);
        });
        s.on('confirmed', () => { timbreOff(); tonoOff(); });
        const fin = (e) => {
            timbreOff();
            if (sesion !== s) return;
            tonoOff();
            sesion = null; enCurso = null;
            if (iceTimer) { clearTimeout(iceTimer); iceTimer = null; }
            pantallaOff(); avisoCelu(null);
            if (audioRemoto) audioRemoto.srcObject = null;
            avisar('OnFin', (e && e.cause) || '');
        };
        s.on('ended', fin);
        s.on('failed', fin);
        if (entrante) {
            // 211-215: la central manda a quien buscan en el deposito (X-Busca: WALTER)
            let busca = '';
            try { busca = (req && req.getHeader('X-Busca')) || ''; } catch (e) { }
            timbreOn(); avisar('OnEntrante', num, nom, busca);
        }
        else avisar('OnLlamando', num, nom);
    }

    window.telefono = {
        init: async function (config, dotnetRef) {
            if (ua && cfg && cfg.usuario === config.usuario) { dotnet = dotnetRef; return; }
            if (ua) { try { ua.stop(); } catch (e) { } ua = null; sesion = null; tonoOff(); }
            dotnet = dotnetRef; cfg = config;
            try { await cargarLib(); } catch (e) { avisar('OnEstado', 'error'); return; }
            JsSIP.debug.disable('JsSIP:*');
            const socket = new JsSIP.WebSocketInterface(cfg.wsUrl);
            ua = new JsSIP.UA({
                sockets: [socket],
                uri: 'sip:' + cfg.usuario + '@' + cfg.dominio,
                password: cfg.clave,
                display_name: cfg.nombre || 'Sistema',
                register: true,
                register_expires: 120,
                session_timers: false,
                connection_recovery_min_interval: 2,
                connection_recovery_max_interval: 30
            });
            ua.on('registered', () => avisar('OnEstado', 'conectado'));
            ua.on('unregistered', () => avisar('OnEstado', 'desconectado'));
            ua.on('registrationFailed', () => avisar('OnEstado', 'desconectado'));
            ua.on('disconnected', () => avisar('OnEstado', 'desconectado'));
            ua.on('newRTCSession', ev => nuevaSesion(ev.session, ev.originator === 'remote', ev.request));
            avisar('OnEstado', 'conectando');
            ua.start();
        },
        llamar: function (numero) {
            if (!ua || sesion) return false;
            const n = String(numero || '').replace(/[^0-9*#]/g, '');
            if (!n) return false;
            ua.call('sip:' + n + '@' + cfg.dominio, opcionesMedia());
            return true;
        },
        atender: function () {
            if (sesion && sesion.direction === 'incoming' && !sesion.isEstablished()) {
                timbreOff();
                sesion.answer(opcionesMedia());
            }
        },
        cortar: function () {
            timbreOff(); tonoOff();
            if (sesion) { try { sesion.terminate(); } catch (e) { sesion = null; } }
        },
        silenciar: function (si) {
            if (!sesion) return;
            if (si) sesion.mute({ audio: true }); else sesion.unmute({ audio: true });
        },
        tecla: function (t) {
            if (sesion && sesion.isEstablished()) { try { sesion.sendDTMF(String(t)); } catch (e) { } }
        },
        // 02/12/2026: la pantalla se cierra/redibuja. Si hay una llamada, NO cortarla: queda
        // andando y la pantalla nueva se reengancha con estado() + reenganchar().
        soltar: function () {
            if (sesion) { dotnet = null; return; }
            window.telefono.apagar();
        },
        estado: function () {
            if (!sesion || !enCurso) return null;
            return { num: enCurso.num, nom: enCurso.nom, hablando: enCurso.hablando,
                     segundos: enCurso.hablando ? Math.floor((Date.now() - enCurso.desde) / 1000) : 0 };
        },
        reenganchar: function (dotnetRef) { dotnet = dotnetRef; },
        apagar: function () {
            timbreOff(); tonoOff();
            try { if (sesion) sesion.terminate(); } catch (e) { }
            try { if (ua) ua.stop(); } catch (e) { }
            ua = null; sesion = null; dotnet = null; enCurso = null;
            pantallaOff(); avisoCelu(null);
        }
    };
})();
