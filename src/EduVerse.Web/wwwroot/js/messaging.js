// Email-alert switch and delivery log. All values are inserted as text, never HTML.
(() => {
  const toggle = document.getElementById('email-enabled');
  const mode = document.getElementById('mode');
  const status = document.getElementById('status');
  const table = document.getElementById('deliveries');
  const empty = document.getElementById('empty');
  const token = document.querySelector('input[name="__RequestVerificationToken"]').value;
  const results = {
    PENDING: 'Waiting to send',
    SENT: 'Sent',
    TEST: 'Test mode, not sent',
    FAILED: 'Failed',
    SKIPPED: 'Not sent (switched off or opted out)'
  };

  async function load() {
    const response = await fetch('/bff/messaging', { cache: 'no-store' });
    if (!response.ok) throw new Error();
    const data = await response.json();
    toggle.checked = data.emailEnabled;
    toggle.disabled = false;
    mode.textContent = data.live
      ? 'Live mode: emails are sent to real inboxes.'
      : 'Test mode: nothing is sent. Messages are only listed below.';
    table.hidden = data.recent.length === 0;
    empty.hidden = data.recent.length > 0;
    empty.textContent = 'No emails yet.';
    table.tBodies[0].replaceChildren(...data.recent.map((item) => {
      const row = document.createElement('tr');
      const result = (results[item.status] || item.status) + (item.error ? ' — ' + item.error : '');
      [new Date(item.createdUtc).toLocaleString(), item.recipient + ' · ' + item.address, item.subject, result]
        .forEach((text) => { row.insertCell().textContent = text; });
      return row;
    }));
  }

  const unavailable = () => { status.textContent = 'Email alerts are unavailable. Try again.'; };

  toggle.addEventListener('change', async () => {
    toggle.disabled = true;
    status.textContent = 'Saving…';
    try {
      const response = await fetch('/bff/messaging/email', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', RequestVerificationToken: token },
        body: JSON.stringify({ enabled: toggle.checked })
      });
      if (!response.ok) throw new Error();
      status.textContent = toggle.checked ? 'Email alerts are on for new notifications.' : 'Email alerts are off.';
      await load();
    } catch {
      toggle.checked = !toggle.checked;
      toggle.disabled = false;
      status.textContent = 'Could not save. Try again.';
    }
  });
  document.getElementById('refresh').addEventListener('click', () => load().catch(unavailable));
  load().catch(unavailable);
})();
