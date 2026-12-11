// Top-bar bell for the signed-in user's own in-app inbox. All text is inserted as text, never HTML.
(() => {
  const root = document.querySelector('[data-ev-notifications]');
  if (!root) return;
  const toggle = root.querySelector('.ev-notify-button');
  const badge = root.querySelector('.ev-notify-count');
  const panel = root.querySelector('.ev-notify-panel');
  const all = root.querySelector('.ev-notify-all');
  const empty = root.querySelector('.ev-notify-empty');
  const list = root.querySelector('.ev-notify-list');
  const email = root.querySelector('.ev-notify-email');
  const url = '/bff/notifications';
  let token = '';
  let timer = 0;

  const element = (name, className, text) => {
    const item = document.createElement(name);
    item.className = className;
    item.textContent = text;
    return item;
  };

  function render(inbox) {
    const unread = inbox.unread;
    badge.hidden = unread === 0;
    badge.textContent = unread > 99 ? '99+' : String(unread);
    toggle.setAttribute('aria-label', unread ? 'Notifications, ' + unread + ' unread' : 'Notifications');
    all.hidden = unread === 0;
    email.hidden = typeof inbox.emailCopies !== 'boolean';
    email.querySelector('input').checked = inbox.emailCopies === true;
    empty.hidden = inbox.items.length > 0;
    empty.textContent = 'No notifications.';
    list.replaceChildren(...inbox.items.map((item) => {
      const row = document.createElement('li');
      const entry = element('button', item.read ? 'ev-notify-item' : 'ev-notify-item is-unread', '');
      entry.type = 'button';
      entry.append(
        element('strong', '', item.title),
        element('span', '', item.body),
        element('small', '', new Date(item.deliveredUtc).toLocaleString()));
      if (!item.read) {
        entry.title = 'Mark as read';
        entry.addEventListener('click', () => mark(item.id + '/read'));
      }
      row.append(entry);
      return row;
    }));
  }

  function fail(message) {
    empty.hidden = false;
    empty.textContent = message;
  }

  async function load() {
    try {
      const response = await fetch(url, { headers: { Accept: 'application/json' }, cache: 'no-store' });
      if (response.status === 401 || response.status === 403) {
        // Signed out elsewhere or the session ended: stop asking.
        clearInterval(timer);
        fail('Sign in again to see notifications.');
        return;
      }
      if (!response.ok) { fail('Notifications are unavailable.'); return; }
      token = response.headers.get('X-EduVerse-Request-Token') || '';
      render(await response.json());
    } catch {
      fail('Notifications are unavailable.');
    }
  }

  async function mark(path, body) {
    try {
      const headers = { RequestVerificationToken: token };
      if (body) headers['Content-Type'] = 'application/json';
      const response = await fetch(url + '/' + path, { method: 'POST', headers, body: body && JSON.stringify(body) });
      if (!response.ok) { fail('Could not update notifications.'); return; }
    } catch {
      fail('Could not update notifications.');
      return;
    }
    await load();
  }

  function setOpen(open) {
    panel.hidden = !open;
    toggle.setAttribute('aria-expanded', String(open));
    if (open) load();
  }

  toggle.addEventListener('click', () => setOpen(panel.hidden));
  all.addEventListener('click', () => mark('read-all'));
  email.querySelector('input').addEventListener('change', (event) => mark('email', { enabled: event.target.checked }));
  // composedPath still includes the panel when a click re-renders the list under the pointer.
  document.addEventListener('click', (event) => {
    if (!panel.hidden && !event.composedPath().includes(root)) setOpen(false);
  });
  document.addEventListener('keydown', (event) => {
    if (event.key === 'Escape' && !panel.hidden) { setOpen(false); toggle.focus(); }
  });
  timer = setInterval(() => { if (!document.hidden) load(); }, 60000);
  load();
})();
