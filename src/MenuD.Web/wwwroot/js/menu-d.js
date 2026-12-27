// Pequenos utilitários de interface. Funcionam sozinhos (sem chamada do Blazor),
// porque o Blazor pode recriar o DOM a qualquer momento.
window.menuD = (() => {
    let scheduled = false;
    let lastActive = null;

    /** Cardápio: sombra na barra de categorias quando "gruda" e destaque da categoria visível. */
    function update() {
        scheduled = false;
        const nav = document.getElementById("cat-nav");
        if (!nav) { lastActive = null; return; }
        nav.classList.toggle("stuck", nav.getBoundingClientRect().top <= 0);

        const chips = [...document.querySelectorAll(".cat-chip[data-target]")];
        if (!chips.length) return;
        const offset = nav.getBoundingClientRect().bottom + 24;
        let active = chips[0].dataset.target;
        for (const chip of chips) {
            const section = document.getElementById(chip.dataset.target);
            if (section && section.getBoundingClientRect().top <= offset) active = chip.dataset.target;
        }
        // No fim da página, a última categoria pode nunca chegar ao topo.
        if (window.innerHeight + window.scrollY >= document.documentElement.scrollHeight - 4)
            active = chips[chips.length - 1].dataset.target;

        for (const chip of chips) {
            const on = chip.dataset.target === active;
            if (chip.classList.contains("active") !== on) chip.classList.toggle("active", on);
            if (on && active !== lastActive) {
                const row = chip.parentElement;
                row.scrollTo({ left: chip.offsetLeft - (row.clientWidth - chip.offsetWidth) / 2, behavior: "smooth" });
            }
        }
        lastActive = active;
    }

    function schedule() {
        if (scheduled) return;
        scheduled = true;
        requestAnimationFrame(update);
    }

    window.addEventListener("scroll", schedule, { passive: true });
    window.addEventListener("resize", schedule);
    document.addEventListener("DOMContentLoaded", () => {
        new MutationObserver(schedule).observe(document.body, { childList: true, subtree: true });
        schedule();
    });

    /** Copia um texto; devolve true se deu certo. */
    async function copy(text) {
        try { await navigator.clipboard.writeText(text); return true; }
        catch { return false; }
    }

    /*
     * Aviso de pedido novo (painel). O navegador só deixa tocar som depois de um clique na página,
     * então qualquer clique no painel já libera o som.
     */
    let audio = null;
    function audioContext() {
        const Ctx = window.AudioContext || window.webkitAudioContext;
        if (!audio && Ctx) audio = new Ctx();
        return audio;
    }
    // Qualquer clique ou tecla no painel já libera o som.
    const unlockSound = () => {
        if (!document.querySelector("[data-order-alert]")) return;
        try { audioContext()?.resume(); } catch { /* sem som */ }
    };
    document.addEventListener("pointerdown", unlockSound, true);
    document.addEventListener("keydown", unlockSound, true);

    function soundReady() { return !!audio && audio.state === "running"; }

    async function enableSound() {
        try { await audioContext()?.resume(); } catch { /* sem som */ }
        if ("Notification" in window && Notification.permission === "default") {
            try { await Notification.requestPermission(); } catch { /* ignorado */ }
        }
        chime();
        return soundReady();
    }

    function chime() {
        const c = audio;
        if (!c || c.state !== "running") return false;
        const start = c.currentTime;
        [880, 1175, 1568].forEach((freq, i) => {
            const t = start + i * 0.18;
            const osc = c.createOscillator();
            const gain = c.createGain();
            osc.type = "sine";
            osc.frequency.value = freq;
            gain.gain.setValueAtTime(0.0001, t);
            gain.gain.exponentialRampToValueAtTime(0.5, t + 0.02);
            gain.gain.exponentialRampToValueAtTime(0.0001, t + 0.4);
            osc.connect(gain).connect(c.destination);
            osc.start(t);
            osc.stop(t + 0.45);
        });
        return true;
    }

    let baseTitle = null, blink = null;
    /** Toca o som, pisca o título da aba e, com a aba escondida, mostra notificação. Devolve true se o som tocou. */
    async function orderAlert(text, count) {
        // Cria o som aqui também: com o Chrome liberado para tocar sem clique, nem precisa de clique antes.
        // Sem clique, o navegador pode deixar o resume() esperando para sempre: espera no máximo meio segundo.
        try { const c = audioContext(); if (c && c.state === "suspended") await Promise.race([c.resume(), new Promise(r => setTimeout(r, 500))]); } catch { /* bloqueado */ }
        const played = chime();
        if (baseTitle === null) baseTitle = document.title;
        clearInterval(blink);
        let on = false;
        blink = setInterval(() => { on = !on; document.title = on ? `(${count}) ${text}!` : baseTitle; }, 1000);
        if (document.hidden && "Notification" in window && Notification.permission === "granted") {
            try { new Notification("Menu-D", { body: text, tag: "menud-order" }); } catch { /* ignorado */ }
        }
        return played;
    }

    function clearAlert() {
        clearInterval(blink);
        blink = null;
        if (baseTitle !== null) document.title = baseTitle;
        baseTitle = null;
    }

    /*
     * Aviso de pedido no celular (Web Push). O navegador cria uma "inscrição" deste aparelho, e o
     * servidor guarda para mandar o aviso mesmo com o painel fechado.
     * iPhone/iPad: só funciona com o painel adicionado à Tela de Início e aberto pelo ícone.
     */
    const PUSH_SCOPE = "/painel/";

    function pushDevice() {
        const ua = navigator.userAgent;
        if (/iPhone/.test(ua)) return "iPhone";
        if (/iPad|Macintosh/.test(ua) && navigator.maxTouchPoints > 1) return "iPad";
        if (/Android/.test(ua)) return "Android";
        if (/Windows/.test(ua)) return "Computador (Windows)";
        if (/Mac/.test(ua)) return "Computador (Mac)";
        return "Aparelho";
    }

    const isIos = () => /iPhone|iPad/.test(navigator.userAgent) || (/Macintosh/.test(navigator.userAgent) && navigator.maxTouchPoints > 1);
    const isStandalone = () => window.matchMedia("(display-mode: standalone)").matches || navigator.standalone === true;

    async function pushRegistration() {
        return await navigator.serviceWorker.register("/sw.js", { scope: PUSH_SCOPE });
    }

    /** Situação neste aparelho: supported, needsHomeScreen (iPhone fora do ícone), permission, endpoint. */
    async function pushStatus() {
        const supported = "serviceWorker" in navigator && "PushManager" in window && "Notification" in window;
        const result = { supported, needsHomeScreen: isIos() && !isStandalone(), permission: "Notification" in window ? Notification.permission : "unsupported", endpoint: null, device: pushDevice() };
        if (!supported) return result;
        try {
            const reg = await navigator.serviceWorker.getRegistration(PUSH_SCOPE);
            const sub = reg ? await reg.pushManager.getSubscription() : null;
            result.endpoint = sub ? sub.endpoint : null;
        } catch { /* sem inscrição */ }
        return result;
    }

    const keyBytes = base64url => {
        const s = base64url.replace(/-/g, "+").replace(/_/g, "/");
        const raw = atob(s + "=".repeat((4 - s.length % 4) % 4));
        return Uint8Array.from(raw, c => c.charCodeAt(0));
    };
    const toBase64Url = buffer => btoa(String.fromCharCode(...new Uint8Array(buffer))).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");

    /** Pede permissão e inscreve este aparelho. Devolve { endpoint, p256dh, auth, device } ou { error }. */
    async function pushSubscribe(publicKey) {
        try {
            const permission = await Notification.requestPermission();
            if (permission !== "granted") return { error: permission === "denied" ? "bloqueado" : "sem-permissao" };
            const reg = await pushRegistration();
            await navigator.serviceWorker.ready;
            let sub = await reg.pushManager.getSubscription();
            // Chave do servidor mudou (ou inscrição antiga): refaz.
            if (sub && sub.options && sub.options.applicationServerKey &&
                toBase64Url(sub.options.applicationServerKey) !== publicKey) { await sub.unsubscribe(); sub = null; }
            if (!sub) sub = await reg.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: keyBytes(publicKey) });
            return { endpoint: sub.endpoint, p256dh: toBase64Url(sub.getKey("p256dh")), auth: toBase64Url(sub.getKey("auth")), device: pushDevice() };
        } catch (e) {
            return { error: String(e && e.message || e) };
        }
    }

    /** Desinscreve este aparelho. Devolve o endereço que tinha (para o servidor apagar). */
    async function pushUnsubscribe() {
        try {
            const reg = await navigator.serviceWorker.getRegistration(PUSH_SCOPE);
            const sub = reg ? await reg.pushManager.getSubscription() : null;
            if (!sub) return null;
            const endpoint = sub.endpoint;
            await sub.unsubscribe();
            return endpoint;
        } catch { return null; }
    }

    /*
     * Impressora do pedido. A configuração fica neste computador (localStorage): só o computador
     * ligado na impressora imprime sozinho, e o celular do dono não.
     */
    const PRINTER_KEY = "menud:printer";
    const PRINTER_DEFAULTS = { auto: false, paper: "80", copies: "completo" };

    function printerSettings() {
        try { return { ...PRINTER_DEFAULTS, ...JSON.parse(localStorage.getItem(PRINTER_KEY) || "{}") }; }
        catch { return { ...PRINTER_DEFAULTS }; }
    }

    function savePrinterSettings(settings) {
        localStorage.setItem(PRINTER_KEY, JSON.stringify({ ...printerSettings(), ...settings }));
        return true;
    }

    function autoPrintOn() { return printerSettings().auto === true; }

    const printQueue = [];
    let printing = false;

    /**
     * Imprime os pedidos novos, um de cada vez, numa moldura escondida. Guarda o último número impresso:
     * duas abas do painel abertas não imprimem o mesmo pedido duas vezes.
     */
    function autoPrint(storeKey, orders) {
        const settings = printerSettings();
        if (!settings.auto) return;
        const key = `menud:printed:${storeKey}`;
        let last = parseInt(localStorage.getItem(key) || "0", 10) || 0;
        const vias = settings.copies === "ambas" ? ["completo", "cozinha"] : [settings.copies];
        for (const o of orders) {
            if (o.number <= last) continue;
            for (const via of vias) printQueue.push(`${o.url}?via=${via}`);
            last = o.number;
        }
        localStorage.setItem(key, String(last));
        nextPrint();
    }

    function nextPrint() {
        if (printing || !printQueue.length) return;
        printing = true;
        const frame = document.createElement("iframe");
        frame.setAttribute("aria-hidden", "true");
        frame.style.cssText = "position:fixed;right:0;bottom:0;width:1px;height:1px;border:0;opacity:0;pointer-events:none";
        let done = false;
        const finish = () => {
            if (done) return;
            done = true;
            // Dá tempo de o trabalho chegar na impressora antes de tirar a moldura.
            setTimeout(() => { frame.remove(); printing = false; nextPrint(); }, 2000);
        };
        frame.addEventListener("load", () => {
            try { frame.contentWindow.addEventListener("afterprint", finish); } catch { finish(); }
        });
        setTimeout(finish, 60000); // se algo travar, segue para o próximo
        frame.src = printQueue.shift();
        document.body.appendChild(frame);
    }

    // Página de impressão: ajusta ao papel deste computador e abre a janela de imprimir sozinha.
    window.addEventListener("load", () => {
        const ticket = document.querySelector("[data-autoprint]");
        if (!ticket) return;
        document.body.classList.toggle("paper-58", printerSettings().paper === "58");
        setTimeout(() => window.print(), 300);
    });

    /**
     * Telefone (data-phone): vira "(16) 99366-7884" enquanto se digita. Apagando, não mexe (senão o
     * traço ou o parêntese voltariam e a pessoa não conseguiria apagar); formata de novo ao sair do campo.
     * Com mais de 11 números (ex.: telefone de fora), fica como foi digitado.
     */
    const isPhone = el => el instanceof HTMLInputElement && el.dataset.phone !== undefined;

    function formatPhone(value) {
        if (/^\s*\+/.test(value) && !/^\s*\+\s*55/.test(value)) return value; // número de outro país
        let d = value.replace(/\D/g, "");
        if (d.length > 11 && d.startsWith("55")) d = d.slice(2); // colou com o +55 do Brasil
        if (d.length > 11 || !d) return d.length > 11 ? value : "";
        if (d.length <= 2) return `(${d}`;
        const ddd = d.slice(0, 2), rest = d.slice(2);
        if (rest.length <= 4) return `(${ddd}) ${rest}`;
        const cut = rest.length === 9 ? 5 : 4; // celular tem 9 números depois do DDD
        return `(${ddd}) ${rest.slice(0, cut)}-${rest.slice(cut)}`;
    }

    document.addEventListener("focusin", e => { if (isPhone(e.target)) e.target.dataset.phoneStart = e.target.value; });
    // O navegador já avisou o Blazor deste valor: não precisa avisar de novo ao sair do campo.
    document.addEventListener("change", e => { if (isPhone(e.target) && e.isTrusted) e.target.dataset.phoneStart = e.target.value; }, true);
    document.addEventListener("input", e => {
        if (!isPhone(e.target) || e.inputType?.startsWith("delete")) return;
        e.target.value = formatPhone(e.target.value);
        e.target.setSelectionRange(e.target.value.length, e.target.value.length);
    }, true);
    document.addEventListener("focusout", e => {
        const el = e.target;
        if (!isPhone(el)) return;
        el.value = formatPhone(el.value);
        // O script trocou o texto: avisa o Blazor, já que o navegador pode não disparar "change" sozinho.
        if (el.dataset.phoneStart !== el.value) el.dispatchEvent(new Event("change", { bubbles: true }));
        el.dataset.phoneStart = el.value;
    }, true);

    /**
     * Campos de valor (data-money): o que se digita entra como centavos, da direita para a esquerda.
     * Como o script troca o texto, o navegador pode não disparar "change" sozinho: avisamos o Blazor ao sair do campo.
     */
    const isMoney = el => el instanceof HTMLInputElement && el.dataset.money !== undefined;

    function formatMoney(input) {
        const digits = input.value.replace(/\D/g, "").replace(/^0+/, "").slice(0, 9);
        if (!digits) { input.value = input.dataset.money === "optional" ? "" : "0,00"; return; }
        const padded = digits.padStart(3, "0");
        input.value = padded.slice(0, -2).replace(/\B(?=(\d{3})+$)/g, ".") + "," + padded.slice(-2);
    }

    function commitMoney(input) {
        if (input.dataset.moneyStart === undefined || input.dataset.moneyStart === input.value) return;
        input.dataset.moneyStart = input.value;
        input.dispatchEvent(new Event("change", { bubbles: true }));
    }

    document.addEventListener("focusin", e => {
        if (!isMoney(e.target)) return;
        e.target.dataset.moneyStart = e.target.value;
        e.target.select(); // digitar já substitui o valor anterior
    });
    document.addEventListener("input", e => {
        if (!isMoney(e.target)) return;
        formatMoney(e.target);
        e.target.setSelectionRange(e.target.value.length, e.target.value.length);
    }, true);
    document.addEventListener("focusout", e => { if (isMoney(e.target)) commitMoney(e.target); }, true);
    document.addEventListener("keydown", e => { if (e.key === "Enter" && isMoney(e.target)) commitMoney(e.target); }, true);

    /** Página 404: a tampa desce, o prato é trocado embaixo dela e ela sobe de novo. */
    let serving = false;
    async function serveDish(page) {
        const lid = page.querySelector(".nf-lid");
        const dishes = [...page.querySelectorAll("[data-nf-dish]")];
        if (serving || !lid || !dishes.length) return;
        serving = true;
        const calm = matchMedia("(prefers-reduced-motion: reduce)").matches;
        const away = { transform: "translateY(-1100px)" }, closed = { transform: "translateY(0)" };
        try {
            if (!calm) await lid.animate([away, closed], { duration: 420, easing: "cubic-bezier(.2,.8,.3,1)", fill: "forwards" }).finished;
            const current = dishes.findIndex(d => d.style.display !== "none");
            const next = (current + 1) % dishes.length;
            dishes.forEach((d, i) => d.style.display = i === next ? "" : "none");
            const status = page.querySelector("[data-nf-status]");
            if (status) status.textContent = dishes[next].dataset.nfDish;
            if (!calm) await lid.animate([closed, away], { duration: 520, delay: 160, easing: "cubic-bezier(.6,-.2,.75,.4)", fill: "both" }).finished;
        } catch { /* a página saiu da tela no meio da animação */ }
        finally {
            lid.getAnimations().forEach(a => a.cancel());
            serving = false;
        }
    }
    document.addEventListener("click", e => {
        const page = e.target.closest?.("[data-nf-serve]")?.closest(".nf");
        if (page) serveDish(page);
    });

    return { copy, soundReady, enableSound, orderAlert, clearAlert, printerSettings, savePrinterSettings, autoPrintOn, autoPrint,
        pushStatus, pushSubscribe, pushUnsubscribe };
})();
