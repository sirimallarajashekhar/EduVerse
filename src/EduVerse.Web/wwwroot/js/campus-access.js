// Presentation only. The API checks admin rights and that the login and campus are active in this institution.
(async function () {
  const form = document.getElementById('access-form');
  if (!form) return;
  const $ = (id) => document.getElementById(id);
  const message = (text) => { $('access-message').textContent = text; };
  const get = async (url) => {
    const response = await fetch(url, { headers: { Accept: 'application/json' } });
    if (!response.ok) throw new Error('Could not load data (' + response.status + ').');
    return response.json();
  };
  function fill(id, rows, label, empty) {
    const host = $(id);
    host.replaceChildren();
    const first = document.createElement('option');
    first.value = '';
    first.textContent = empty;
    host.append(first);
    for (const row of rows) {
      const option = document.createElement('option');
      option.value = row.id;
      option.textContent = label(row);
      host.append(option);
    }
  }
  try {
    const [campuses, users] = await Promise.all([get('/bff/institution-admin/campuses'), get('/bff/identity/users')]);
    fill('access-user', users, (u) => u.displayName + ' (' + u.email + ')', 'Select login');
    fill('access-campus', campuses, (c) => c.name + ' (' + c.code + ')', 'Select campus');
    if (!campuses.length) message('Create a campus first.');
  } catch (error) { message(error.message); }
  form.addEventListener('submit', async (event) => {
    event.preventDefault();
    message('Saving…');
    try {
      const token = document.querySelector('[name="__RequestVerificationToken"]')?.value;
      const response = await fetch('/bff/identity/campus-access', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', RequestVerificationToken: token },
        body: JSON.stringify({ userId: $('access-user').value, campusId: $('access-campus').value })
      });
      if (response.status === 404) throw new Error('Nothing changed. This login may already have access to the campus, or the login or campus is not active.');
      if (response.status === 403) throw new Error('You do not have permission to give campus access.');
      if (!response.ok) throw new Error('Request rejected (' + response.status + ').');
      message('Done. This login can now work on the selected campus.');
    } catch (error) { message(error.message); }
  });
})();
