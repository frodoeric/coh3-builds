// The theme the visitor picked in the header (light or dark), set before the page is drawn so it never flashes the
// other one. Nothing saved = follow the system (prefers-color-scheme). A classic script in <head>: it runs before the
// first paint, unlike the module scripts.
try {
  const theme = localStorage.getItem('coh3-build-theme');
  if (theme === 'light' || theme === 'dark') document.documentElement.dataset.theme = theme;
} catch { }
