// Presentation-only code. All system data comes from the relevant REST API through a thin same-origin proxy.
(async () => {
  const element = document.getElementById('api-status');
  if (!element) return;
  try {
    const response = await fetch('/bff/system/info', { headers: { Accept: 'application/json' } });
    if (!response.ok) throw new Error('API unavailable');
    const info = await response.json();
    element.textContent = 'All systems operational · ' + info.application + ' ' + info.apiVersion;
    element.className = 'text-success';
  } catch {
    element.textContent = 'The service is temporarily unavailable. Please try again shortly.';
    element.className = 'text-danger';
  }
})();
