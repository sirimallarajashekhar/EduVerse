// Shows the institution's logo in place of the default mark. Without a logo nothing changes.
(() => {
  const images = [...document.querySelectorAll('[data-ev-institution-logo]')];
  const show = (image, visible) => {
    image.hidden = !visible;
    const fallback = image.closest('[data-ev-logo-slot]')?.querySelector('[data-ev-logo-fallback]');
    if (fallback) fallback.hidden = visible;
  };
  const load = (version) => images.forEach((image) => {
    image.src = '/bff/institution-logo' + (version ? '?v=' + version : '');
  });
  images.forEach((image) => {
    image.addEventListener('load', () => show(image, true));
    image.addEventListener('error', () => show(image, false));
  });
  document.addEventListener('ev-logo-changed', () => load(Date.now()));
  if (images.length) load();
})();
