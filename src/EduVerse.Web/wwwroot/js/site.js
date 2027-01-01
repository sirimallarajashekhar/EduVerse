// Presentation-only code. All system data comes from the relevant REST API through a thin same-origin proxy.
// Says so when a loaded list has no records, instead of leaving a blank box. Call only after a successful load.
window.evEmpty = (host, text = host?.dataset.evEmpty) => {
  if (!host || !text || host.children.length) return;
  const isTable = host.tagName === 'TBODY';
  const cell = document.createElement(isTable ? 'td' : 'li');
  cell.textContent = text;
  cell.className = 'text-secondary' + (isTable ? '' : ' list-unstyled');
  if (!isTable) { host.append(cell); return; }
  cell.colSpan = host.closest('table').querySelectorAll('thead th').length || 1;
  const row = document.createElement('tr');
  row.append(cell);
  host.append(row);
};
(async () => {
  const element = document.getElementById('api-status');
  if (!element) return;
  try {
    const response = await fetch('/bff/system/info', { headers: { Accept: 'application/json' } });
    if (!response.ok) throw new Error('API unavailable');
    const info = await response.json();
    element.textContent = info.application + ' API ' + info.apiVersion + ' is reachable.';
    element.className = 'mb-0 text-success';
  } catch {
    element.textContent = 'API is unavailable. Check whether EduVerse.Api is running.';
    element.className = 'mb-0 text-danger';
  }
})();
