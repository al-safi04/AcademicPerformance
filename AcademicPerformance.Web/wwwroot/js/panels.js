// Drag-to-resize for the course viewer panels (files | viewer | AI).
// Widths are stored as CSS variables on the container and remembered per browser.
window.apPanels = {
    init(container) {
        if (!container || container.dataset.ready) return;
        container.dataset.ready = "1";

        const KEY = "ap-panel-widths";
        try {
            const saved = JSON.parse(localStorage.getItem(KEY) || "{}");
            if (saved.files) container.style.setProperty("--w-files", saved.files + "px");
            if (saved.ai) container.style.setProperty("--w-ai", saved.ai + "px");
        } catch { }

        container.querySelectorAll(".splitter").forEach(sp => {
            sp.addEventListener("pointerdown", e => {
                e.preventDefault();
                sp.setPointerCapture(e.pointerId);
                sp.classList.add("dragging");
                document.body.classList.add("resizing");
                const target = sp.dataset.target; // "files" | "ai"
                const rtl = getComputedStyle(container).direction === "rtl";

                const move = ev => {
                    const r = container.getBoundingClientRect();
                    // "files" sits at the inline-start edge, "ai" at the inline-end edge.
                    const fromStart = rtl ? r.right - ev.clientX : ev.clientX - r.left;
                    let w = target === "files" ? fromStart : r.width - fromStart;
                    w = Math.max(180, Math.min(w, r.width * 0.5));
                    container.style.setProperty(target === "files" ? "--w-files" : "--w-ai", Math.round(w) + "px");
                };
                const up = () => {
                    sp.classList.remove("dragging");
                    document.body.classList.remove("resizing");
                    sp.removeEventListener("pointermove", move);
                    sp.removeEventListener("pointerup", up);
                    try {
                        localStorage.setItem(KEY, JSON.stringify({
                            files: parseInt(container.style.getPropertyValue("--w-files")) || undefined,
                            ai: parseInt(container.style.getPropertyValue("--w-ai")) || undefined
                        }));
                    } catch { }
                };
                sp.addEventListener("pointermove", move);
                sp.addEventListener("pointerup", up);
            });
        });
    }
};
