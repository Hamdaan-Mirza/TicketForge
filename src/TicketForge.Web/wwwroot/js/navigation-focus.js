// Focus management for Blazor enhanced navigation (WCAG 2.4.3 Focus Order, 4.1.3 Status Messages).
//
// Enhanced navigation swaps page content without a full load, so the browser does not reset focus and screen
// readers do not announce the new page. After such a navigation we move focus to the page's <h1>, which has
// tabindex="-1". After an enhanced form post that returned errors, we move focus to the error summary instead.
//
// A full page load is left alone on purpose, so the first Tab still reaches the "Skip to main content" link.
// (The built-in FocusOnNavigate component also focuses the <h1> on full loads, which skips the link.)
(() => {
  let lastPath = location.pathname + location.search;

  function onEnhancedLoad() {
    const path = location.pathname + location.search;
    const navigated = path !== lastPath;
    lastPath = path;

    const errorSummary = document.querySelector('.error-summary');
    if (errorSummary) {
      errorSummary.focus();
      return;
    }

    // In-page links (e.g. the skip link) manage their own focus.
    if (navigated && !location.hash) {
      document.querySelector('main h1')?.focus();
    }
  }

  // Blazor intercepts same-page links such as the skip link and only scrolls to the target. Browsers also move
  // focus there (WCAG 2.4.1 Bypass Blocks), so do the same: the next Tab then continues from the target.
  function onClick(event) {
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    const link = event.target instanceof Element ? event.target.closest('a[href*="#"]') : null;
    if (!link) return;
    const url = new URL(link.href, location.href);
    if (!url.hash || url.origin !== location.origin || url.pathname + url.search !== location.pathname + location.search) return;
    const target = document.getElementById(decodeURIComponent(url.hash.slice(1)));
    if (target) {
      // Run after Blazor's own handler has scrolled to the target.
      setTimeout(() => target.focus({ preventScroll: true }), 0);
    }
  }

  document.addEventListener('click', onClick);

  if (window.Blazor) {
    window.Blazor.addEventListener('enhancedload', onEnhancedLoad);
  }
})();
