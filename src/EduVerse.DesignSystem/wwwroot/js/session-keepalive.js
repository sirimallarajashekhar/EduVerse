// Keeps someone signed in while they use a page. Background requests, such as the notification bell, do not count.
(() => {
  if (!document.body.classList.contains('ev-app-shell')) return;
  const KEY = 'ev-session-renewed', EVERY = 2 * 60 * 1000;
  let active = Date.now(); // Opening a page is activity.
  let busy = false, own = 0;
  // Shared by all open tabs, so several tabs do not each renew.
  const last = () => { try { return Number(localStorage.getItem(KEY)) || own; } catch { return own; } };
  const check = async () => {
    const now = Date.now(), renewed = last();
    if (busy || !active) return;
    // A time in the future means the computer's clock was changed, so it is ignored.
    if (renewed <= now && (active <= renewed || now - renewed < EVERY)) return;
    busy = true;
    try {
      const response = await fetch('/account/session/renew', {
        method: 'POST', credentials: 'same-origin', redirect: 'manual', headers: { 'X-EduVerse-Keepalive': '1' }
      });
      if (response.status === 204) {
        own = now;
        try { localStorage.setItem(KEY, String(now)); } catch { /* this tab still remembers */ }
      } else if (response.status !== 503) active = 0; // Signed out: wait for the next activity.
    } catch { /* offline: try again on the next check */ } finally { busy = false; }
  };
  for (const name of ['pointerdown', 'keydown', 'input', 'wheel', 'touchstart'])
    document.addEventListener(name, () => { active = Date.now(); }, { capture: true, passive: true });
  setInterval(check, 30 * 1000);
  check();
})();
