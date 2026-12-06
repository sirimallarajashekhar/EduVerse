// Only display and proxy operations. Validation, permission enforcement and persistence live in the Identity API.
(async function () {
  const rows = document.getElementById('user-rows');
  const form = document.getElementById('invite-form');
  // The invite form and the user list are separate pages; either may be absent.
  if (!rows && !form) return;
  async function load() {
    if (!rows) return;
    try {
      const response = await fetch('/bff/identity/users', { headers: { Accept: 'application/json' } });
      if (!response.ok) throw new Error('Cannot load users');
      const users = await response.json();
      rows?.replaceChildren();
      for (const user of users) {
        const tr = document.createElement('tr');
        for (const value of [user.displayName, user.email, user.roleCode]) {
          const td = document.createElement('td');
          td.textContent = String(value ?? '');
          tr.appendChild(td);
        }
        const action = document.createElement('td');
        const deactivate = document.createElement('button');
        deactivate.type = 'button';
        deactivate.className = 'btn btn-sm btn-outline-danger';
        deactivate.textContent = 'Deactivate';
        deactivate.addEventListener('click', async () => {
          if (!window.confirm('Deactivate this user in the current institution?')) return;
          const csrf = document.querySelector('[name="__RequestVerificationToken"]')?.value;
          try {
            const response = await fetch('/bff/identity/users/' + encodeURIComponent(user.id) + '/deactivate',
            { method: 'POST', headers: { RequestVerificationToken: csrf } });
            if (!response.ok) throw new Error('Request failed');
            await load();
          } catch {
            document.getElementById('invite-message') ? document.getElementById('invite-message').textContent = 'Unable to deactivate this user.' : void 0;
          }
        });
        action.appendChild(deactivate);
        tr.appendChild(action);
        rows?.appendChild(tr);
      }
    } catch {
      rows?.replaceChildren();
      const tr = document.createElement('tr');
      const td = document.createElement('td');
      td.colSpan = 4;
      td.textContent = 'Users cannot be loaded.';
      tr.appendChild(td);
      rows?.appendChild(tr);
    }
  }
  form?.addEventListener('submit', async (event) => {
    event.preventDefault();
    const message = document.getElementById('invite-message');
    message ? message ? message.textContent = 'Submitting invitation…' : void 0 : void 0;
    try {
      const token = form?.querySelector('[name="__RequestVerificationToken"]')?.value;
      const response = await fetch('/bff/identity/users', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', RequestVerificationToken: token },
        body: JSON.stringify({
          email: form?.querySelector('#email')?.value,
          displayName: form?.querySelector('#displayName')?.value,
          roleCode: form?.querySelector('#roleCode')?.value
        })
      });
      if (!response.ok) throw new Error('Invitation rejected');
      const result = await response.json().catch(() => null);
      if (message) message.textContent = result?.activationEmailSent === false ?
      'Account created, but the activation email could not be sent. Check the email settings, then use "Forgot password".' :
      'Invitation sent.';
      form?.reset();
      await load();
    } catch {message ? message ? message.textContent = 'Could not invite user. Confirm access and account details.' : void 0 : void 0;}
  });
  await load();
})();
