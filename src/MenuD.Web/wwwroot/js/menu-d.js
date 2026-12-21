// Pequenos utilitários de interface. Funcionam sozinhos (sem chamada do Blazor),
// porque o Blazor pode recriar o DOM a qualquer momento.
window.seuMenu = (() => {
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

    return { copy };
})();
