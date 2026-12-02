// Starmetry – browser scripts: keep the screen awake, connect a tablet, full screen.

// Keep the screen awake.
// In a secure context (HTTPS or localhost): Screen Wake Lock API.
// Otherwise (http://<PC IP> or http://<PC name>): video trick with NoSleep.js (MIT, lib/nosleep) –
// a tiny silent video in an endless loop. Needs a user gesture (tap).
// [guess] The page cannot see whether the trick works; hence the one-time note "auto-lock to Never".
// "Awake" is the default; the browser remembers the choice (localStorage).
(function () {
    const KEY = "sct.wake";
    const HINT_KEY = "sct.wakeHintSeen";
    const native = window.isSecureContext && "wakeLock" in navigator;
    const video = !native && typeof window.NoSleep === "function";
    let sentinel = null;   // native lock
    let noSleep = null;    // Video-Trick
    let wanted = true;
    try { wanted = localStorage.getItem(KEY) !== "0"; } catch { /* storage not available */ }

    function save() {
        try { localStorage.setItem(KEY, wanted ? "1" : "0"); } catch { /* ignore */ }
    }

    function videoActive() {
        if (!noSleep || !noSleep.isEnabled) return false;
        const v = noSleep.noSleepVideo; // internal in NoSleep 0.12; if missing, isEnabled applies
        return !(v && v.paused);
    }

    function active() { return native ? !!sentinel : videoActive(); }

    let busy = false;

    async function acquire() {
        if (busy || !wanted || document.visibilityState !== "visible" || active()) return;
        busy = true;
        try { await acquireNow(); } finally { busy = false; }
        render();
    }

    async function acquireNow() {
        if (native) {
            try {
                sentinel = await navigator.wakeLock.request("screen");
                sentinel.addEventListener("release", () => { sentinel = null; render(); });
            } catch (e) {
                console.log("[SCT] Wake lock refused:", e && e.name, e && e.message);
                sentinel = null;
            }
        } else if (video) {
            try {
                if (!noSleep) noSleep = new window.NoSleep();
                if (noSleep.isEnabled) noSleep.disable(); // restart a paused video
                await noSleep.enable();
                showHint();
            } catch (e) {
                // without a user gesture the browser refuses to play – try again on the next tap
                console.log("[SCT] Video trick refused:", e && e.name, e && e.message);
            }
        }
    }

    async function release() {
        if (native) {
            const s = sentinel;
            sentinel = null;
            if (s) { try { await s.release(); } catch { /* already released */ } }
        } else if (noSleep && noSleep.isEnabled) {
            noSleep.disable();
        }
        render();
    }

    // One-time, dismissable note without HTTPS
    function showHint() {
        try { if (localStorage.getItem(HINT_KEY) === "1") return; } catch { return; }
        if (document.querySelector(".wakehint")) return;
        const box = document.createElement("div");
        box.className = "wakehint";
        box.setAttribute("role", "status");
        box.innerHTML = '<span>If the screen still turns off: set auto-lock (screen timeout) to <strong>Never</strong> in the tablet\'s settings.</span>'
            + '<button type="button" class="btn small" data-wakehint-close>OK</button>';
        document.body.appendChild(box);
    }

    function render() {
        const on = active();
        document.querySelectorAll("[data-wake]").forEach(btn => {
            btn.classList.remove("wake-on", "wake-off", "wake-unavailable");
            if (!native && !video) {
                btn.classList.add("wake-unavailable");
                btn.textContent = "☾ n/a";
                btn.title = "This browser cannot keep the screen awake";
            } else if (on) {
                btn.classList.add("wake-on");
                btn.textContent = "☀ awake";
                btn.title = "Screen stays on – tap to turn off";
            } else {
                btn.classList.add("wake-off");
                btn.textContent = wanted ? "☾ tap" : "☾ off";
                btn.title = wanted ? "Keep awake not active yet – tap" : "Screen may turn off – tap to turn on";
            }
        });
    }

    document.addEventListener("click", ev => {
        const t = ev.target;
        if (!t || !t.closest) return;
        if (t.closest("[data-wakehint-close]")) {
            try { localStorage.setItem(HINT_KEY, "1"); } catch { /* ignore */ }
            const box = document.querySelector(".wakehint");
            if (box) box.remove();
            return;
        }
        const btn = t.closest("[data-wake]");
        if (!btn) return;
        ev.preventDefault();
        if (!native && !video) return;
        if (active()) { wanted = false; save(); release(); }
        else { wanted = true; save(); acquire(); }
    });

    // First touch anywhere: if the lock is missing (refused, video paused), try again now.
    // Only pointerdown with a mouse, pointerup without a mouse and touchend count as a user gesture
    // [verified: MDN "User activation", HTML spec "activation triggering input event"] –
    // pointerdown with a finger is not enough; that is why the video trick on the tablet only started via the button.
    // Not on the awake button itself, otherwise the following click turns it off again.
    function onGesture(ev) {
        if (ev.target && ev.target.closest && ev.target.closest("[data-wake]")) return;
        if (ev.type === "pointerdown" && ev.pointerType !== "mouse") return;
        if (ev.type === "pointerup" && ev.pointerType === "mouse") return;
        if (wanted && !active()) acquire();
    }
    document.addEventListener("pointerdown", onGesture, { passive: true });
    document.addEventListener("pointerup", onGesture, { passive: true });
    document.addEventListener("touchend", onGesture, { passive: true });

    // The browser releases the lock or pauses the video when the tab is hidden – get it again on return
    // (the video trick usually needs the next tap for that)
    document.addEventListener("visibilitychange", () => { if (document.visibilityState === "visible") acquire(); else render(); });

    // Blazor re-renders the header; refresh the button regularly
    setInterval(render, 1000);
    // The button is in Settings – label it right away on a page change, not only after 1 s
    let pending = false;
    new MutationObserver(() => {
        if (pending) return;
        pending = true;
        requestAnimationFrame(() => {
            pending = false;
            if (document.querySelector("[data-wake]:not(.wake-on):not(.wake-off):not(.wake-unavailable)")) render();
        });
    }).observe(document.body, { childList: true, subtree: true });
    window.addEventListener("load", () => { render(); acquire(); });
})();

// Connect a tablet.
// 1. If the tablet came via the IP (QR code), the page tries http://<PC name>:<port>/ping and
//    http://<PC name>.local:<port>/ping. If the same PC answers (same instance), it switches
//    there – the name survives an IP change. Otherwise it stays on the IP.
// 2. The browser remembers "Hide" for the block on the start page (on the PC itself).
(function () {
    const HIDE_KEY = "sct.hideConnect";
    const TRIED_KEY = "sct.nameTried";

    function applyHidden() {
        let hidden = false;
        try { hidden = localStorage.getItem(HIDE_KEY) === "1"; } catch { /* ignore */ }
        document.documentElement.classList.toggle("hide-connect", hidden);
    }
    applyHidden();

    document.addEventListener("click", ev => {
        const t = ev.target;
        if (!t || !t.closest) return;
        const hide = t.closest("[data-hide-connect]");
        const show = t.closest("[data-show-connect]");
        if (!hide && !show) return;
        ev.preventDefault();
        try { localStorage.setItem(HIDE_KEY, hide ? "1" : "0"); } catch { /* ignore */ }
        applyHidden();
    });

    // tap the QR code → full screen on white, another tap closes it
    document.addEventListener("click", ev => {
        const t = ev.target;
        if (!t || !t.closest) return;
        const open = document.querySelector(".qr-zoom");
        if (open && t.closest(".qr-zoom")) { open.remove(); return; }
        const qr = t.closest(".qr");
        if (!qr || open) return;
        const svg = qr.querySelector("svg");
        if (!svg) return;
        const zoom = document.createElement("div");
        zoom.className = "qr-zoom";
        zoom.appendChild(svg.cloneNode(true));
        const hint = document.createElement("div");
        hint.className = "qr-zoom-hint";
        hint.textContent = "Tap to close";
        zoom.appendChild(hint);
        document.body.appendChild(zoom);
    });
    document.addEventListener("keydown", ev => {
        if (ev.key === "Escape") { const z = document.querySelector(".qr-zoom"); if (z) z.remove(); }
    });

    async function probe(url) {
        const ctl = new AbortController();
        const timer = setTimeout(() => ctl.abort(), 2500);
        try {
            const r = await fetch(url, { cache: "no-store", signal: ctl.signal });
            if (!r.ok) return null;
            const j = await r.json();
            return j && j.app === "starmetry" ? j : null;
        } catch {
            return null;
        } finally {
            clearTimeout(timer);
        }
    }

    async function switchToName() {
        // only for http://<IPv4>; over HTTPS the browser would block the http request anyway
        if (location.protocol !== "http:" || !/^\d{1,3}(\.\d{1,3}){3}$/.test(location.hostname)) return;
        try {
            if (sessionStorage.getItem(TRIED_KEY)) return; // once per tab is enough
            sessionStorage.setItem(TRIED_KEY, "1");
        } catch { /* continue */ }

        const self = await probe("/ping");
        if (!self || !self.name) return;

        const meta = document.querySelector('meta[name="sct-token"]');
        const token = meta && meta.content;
        for (const host of [self.name, self.name + ".local"]) {
            const base = "http://" + host + ":" + self.port;
            const other = await probe(base + "/ping");
            if (other && other.instance === self.instance) {
                let search = location.search;
                if (token && !/[?&]token=/.test(search)) {
                    search += (search ? "&" : "?") + "token=" + encodeURIComponent(token);
                }
                console.log("[SCT] switching to", base);
                location.replace(base + location.pathname + search + location.hash);
                return;
            }
        }
        console.log("[SCT] PC name not reachable from here, staying on", location.host);
    }

    window.addEventListener("load", () => { switchToName(); });
})();

// The button "⛶" switches the page to full screen and back.
// requestFullscreen needs a user gesture (the click on the button is enough).
// If the browser cannot do full screen (e.g. Safari on the iPhone), the button stays hidden (CSS: html.fs-ok).
// Blazor changes pages without reloading – full screen stays on; a reload ends it.
(function () {
    const el = document.documentElement;
    const req = el.requestFullscreen || el.webkitRequestFullscreen;
    const exit = document.exitFullscreen || document.webkitExitFullscreen;
    const flag = document.fullscreenEnabled !== undefined ? document.fullscreenEnabled : document.webkitFullscreenEnabled;
    if (!req || !exit || flag === false) return;
    el.classList.add("fs-ok");

    const current = () => document.fullscreenElement || document.webkitFullscreenElement || null;

    function render() {
        const on = !!current();
        document.querySelectorAll("[data-fullscreen]").forEach(btn => {
            btn.classList.toggle("fs-on", on);
            btn.title = on ? "Leave full screen" : "Full screen";
        });
    }

    document.addEventListener("click", ev => {
        const btn = ev.target && ev.target.closest && ev.target.closest("[data-fullscreen]");
        if (!btn) return;
        ev.preventDefault();
        try {
            const p = current() ? exit.call(document) : req.call(el, { navigationUI: "hide" });
            if (p && p.catch) p.catch(e => console.log("[SCT] Full screen refused:", e && e.name, e && e.message));
        } catch (e) {
            console.log("[SCT] Full screen refused:", e && e.name, e && e.message);
        }
    });

    document.addEventListener("fullscreenchange", render);
    document.addEventListener("webkitfullscreenchange", render);
    // Blazor re-renders the header; refresh the button regularly
    setInterval(render, 1000);
    window.addEventListener("load", render);
})();
