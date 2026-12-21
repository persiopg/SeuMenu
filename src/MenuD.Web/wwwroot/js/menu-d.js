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
    document.addEventListener("pointerdown", () => {
        if (!document.querySelector("[data-order-alert]")) return;
        try { audioContext()?.resume(); } catch { /* sem som */ }
    }, true);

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
        if (audio && audio.state === "suspended") { try { await audio.resume(); } catch { /* bloqueado */ } }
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

    return { copy, soundReady, enableSound, orderAlert, clearAlert, printerSettings, savePrinterSettings, autoPrintOn, autoPrint };
})();
