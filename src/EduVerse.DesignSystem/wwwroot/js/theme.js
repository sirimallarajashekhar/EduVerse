// Color theme switch. Runs in <head> so the saved theme is applied before the page paints.
(() => {
  const KEY = 'ev-theme', themes = [['forest', 'Forest green'], ['blue', 'Ocean blue']];
  // 'maroon' was the second theme before blue replaced it.
  const read = () => {
    try { return ['blue', 'maroon'].includes(localStorage.getItem(KEY)) ? 'blue' : 'forest'; } catch { return 'forest'; }
  };
  const SVG = 'http://www.w3.org/2000/svg';
  const apply = (name) => {
    if (name === 'blue') document.documentElement.setAttribute('data-theme', 'blue');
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
    select.value = read();
    const icon = document.createElementNS(SVG, 'svg'), use = document.createElementNS(SVG, 'use');
    icon.setAttribute('class', 'ev-icon');icon.setAttribute('aria-hidden', 'true');icon.append(use);
    const mark = () => use.setAttribute('href', '/_content/EduVerse.DesignSystem/img/icons.svg?v=1#' + (select.value === 'blue' ? 'drop' : 'leaf'));
    mark();
    select.addEventListener('change', () => {
      try { localStorage.setItem(KEY, select.value); } catch { /* theme still applies for this visit */ }
      apply(select.value);
      mark();
    });
    host.append(icon, select);
  });
})();
