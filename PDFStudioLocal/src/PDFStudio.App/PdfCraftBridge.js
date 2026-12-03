(() => {
    const canvas = document.getElementById("pdfcraft");
    const pending = new Map();
    let saving = Promise.resolve();
    canvas.dataset.host = "page";
    const notify = (type, value) => window.chrome.webview.postMessage({ type, value });
    const fail = error => notify("error", String(error));
    window.addEventListener("error", e => fail(e.message || "Falha ao carregar o PdfCraft."));
    window.addEventListener("unhandledrejection", e => fail(e.reason));
    canvas.addEventListener("pdfcraft:failed", e => fail(e.detail.error));
    canvas.addEventListener("pdfcraft:dirty", e => notify("dirty", e.detail.dirty));
    canvas.addEventListener("pdfcraft:ready", async () => {
        try {
            const response = await fetch("/session/document", { cache: "no-store" });
            if (response.status !== 204) {
                if (!response.ok) throw new Error("Não foi possível carregar o PDF.");
                const name = decodeURIComponent(response.headers.get("X-File-Name"));
                const bytes = await response.arrayBuffer();
                canvas.dispatchEvent(new CustomEvent("pdfcraft:open", { detail: { name, bytes } }));
            }
            notify("ready", true);
        } catch (error) { fail(error); }
    });
    const write = async detail => {
        try {
            const response = await fetch("/session/save?name=" + encodeURIComponent(detail.name),
                { method: "POST", body: detail.bytes });
            if (!response.ok) return;
            if (pending.get(detail.name) === detail) pending.delete(detail.name);
            if (detail.id != null)
                canvas.dispatchEvent(new CustomEvent("pdfcraft:saved", { detail: { id: detail.id } }));
        } catch (error) { fail(error); }
        finally { notify("pending", pending.size); }
    };
    canvas.addEventListener("pdfcraft:save", e => {
        const detail = e.detail;
        pending.set(detail.name, detail);
        notify("pending", pending.size);
        saving = saving.then(() => write(detail));
    });
    window.chrome.webview.addEventListener("message", e => {
        if (e.data === "retry") {
            for (const detail of pending.values()) saving = saving.then(() => write(detail));
        }
    });
})();
