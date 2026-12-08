// Color theme switch. Runs in <head> so the saved theme is applied before the page paints.
(() => {
  const KEY = 'ev-theme', themes = [['forest', 'Forest green'], ['maroon', 'Maroon and sand']];
  const read = () => { try { return localStorage.getItem(KEY); } catch { return null; } };
  const apply = (name) => {
    if (name === 'maroon') document.documentElement.setAttribute('data-theme', 'maroon');
    else document.documentElement.removeAttribute('data-theme');
  };
  apply(read());
  document.addEventListener('DOMContentLoaded', () => {
    const host = document.getElementById('ev-theme-switch');
    if (!host) return;
    host.className = 'ev-theme-switch';
    const select = document.createElement('select');
    select.className = 'form-select form-select-sm';
    select.setAttribute('aria-label', 'Color theme');
    for (const [value, label] of themes) {
      const option = document.createElement('option');
      option.value = value; option.textContent = label; select.append(option);
    }
    select.value = read() === 'maroon' ? 'maroon' : 'forest';
    select.addEventListener('change', () => {
      try { localStorage.setItem(KEY, select.value); } catch { /* theme still applies for this visit */ }
      apply(select.value);
    });
    host.append(select);
  });
})();
