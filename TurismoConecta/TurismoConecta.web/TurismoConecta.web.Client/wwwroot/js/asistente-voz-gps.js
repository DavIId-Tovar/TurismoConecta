// Utilidades de voz (Web Speech API), notificaciones del navegador e historial de búsquedas para Cóndor Guía
window.condorVoz = {
    activa: false,
    hablar: function (texto) {
        if (!('speechSynthesis' in window) || !texto) return;
        try {
            window.speechSynthesis.cancel();
            const limpio = texto.replace(/\*\*/g, '').replace(/•/g, ', ');
            const u = new SpeechSynthesisUtterance(limpio);
            u.lang = 'es-CO';
            u.rate = 1.03;
            u.pitch = 1.0;
            window.speechSynthesis.speak(u);
        } catch (e) {
            console.warn('[CondorVoz]', e);
        }
    },
    detener: function () {
        if ('speechSynthesis' in window) window.speechSynthesis.cancel();
    },
    soportaReconocimiento: function () {
        return 'SpeechRecognition' in window || 'webkitSpeechRecognition' in window;
    },
    escuchar: function (dotNetRef, metodo) {
        const SR = window.SpeechRecognition || window.webkitSpeechRecognition;
        if (!SR) return false;
        try {
            const rec = new SR();
            rec.lang = 'es-CO';
            rec.interimResults = false;
            rec.maxAlternatives = 1;
            rec.onresult = function (e) {
                const texto = e.results[0][0].transcript;
                dotNetRef.invokeMethodAsync(metodo, texto);
            };
            rec.onerror = function () {
                dotNetRef.invokeMethodAsync(metodo, '');
            };
            rec.start();
            return true;
        } catch {
            return false;
        }
    }
};

window.condorNotif = {
    pedirPermiso: async function () {
        if (!('Notification' in window)) return 'unsupported';
        if (Notification.permission === 'granted') return 'granted';
        return await Notification.requestPermission();
    },
    mostrar: function (titulo, cuerpo, urlDestino) {
        if (!('Notification' in window) || Notification.permission !== 'granted') return false;
        try {
            const n = new Notification(titulo, {
                body: cuerpo,
                icon: '/images/turismo-conecta-logo.png'
            });
            n.onclick = function () {
                window.focus();
                if (urlDestino) window.location.href = urlDestino;
                n.close();
            };
            return true;
        } catch {
            return false;
        }
    }
};

window.condorBusquedas = {
    clave: 'tc_busquedas',
    registrar: function (termino) {
        if (!termino || !termino.trim()) return;
        try {
            const limpio = termino.trim();
            let lista = JSON.parse(localStorage.getItem(this.clave) || '[]');
            lista = lista.filter(x => x.toLowerCase() !== limpio.toLowerCase());
            lista.unshift(limpio);
            localStorage.setItem(this.clave, JSON.stringify(lista.slice(0, 10)));
        } catch { }
    },
    obtener: function () {
        try {
            return JSON.parse(localStorage.getItem(this.clave) || '[]');
        } catch {
            return [];
        }
    }
};
