// Documentation keeps Mermaid source. Load the offline renderer only when a diagram is visible.
(() => {
  const runtimeUrl = new URL('mermaid.min.js', document.currentScript.src).href;
  const media = matchMedia('(prefers-color-scheme: dark)');
  const theme = () => document.documentElement.dataset.theme === 'dark' ? 'dark'
    : document.documentElement.dataset.theme === 'light' ? 'neutral' : media.matches ? 'dark' : 'neutral';
  let runtime, sequence = 0, queue = Promise.resolve();
  const entries = [];

  function load() {
    return runtime ??= new Promise((resolve, reject) => {
      const script = document.createElement('script');
      script.src = runtimeUrl;
      script.onload = () => globalThis.mermaid ? resolve(globalThis.mermaid) : reject(new Error('Missing Mermaid renderer'));
      script.onerror = () => reject(new Error('Could not load Mermaid renderer'));
      document.head.append(script);
    });
  }

  function draw(entry) {
    if (!entry.visible || entry.pending || entry.failed || entry.theme === theme()) return;
    entry.pending = true;
    queue = queue.then(async () => {
      const selected = theme();
      try {
        const mermaid = await load();
        mermaid.initialize({ startOnLoad: false, securityLevel: 'strict', theme: selected, fontFamily: 'system-ui, sans-serif' });
        // Isolate Mermaid's temporary measuring elements, including when parsing fails.
        const scratch = document.createElement('div');
        scratch.style.cssText = 'position:absolute;left:-100000px;top:0';
        document.body.append(scratch);
        let result;
        try { result = await mermaid.render(`documentation-diagram-${++sequence}`, entry.source, scratch); }
        finally { scratch.remove(); }
        if (selected === theme()) {
          entry.host.innerHTML = result.svg;
          const picture = entry.host.querySelector('svg');
          // Keep the text at its designed size; the containing diagram scrolls on narrow screens.
          picture.style.minWidth = `${picture.viewBox.baseVal.width}px`;
          if (entry.label) {
            picture.setAttribute('role', 'img');
            picture.setAttribute('aria-label', entry.label);
          }
          entry.host.dataset.diagramTheme = selected;
          entry.theme = selected;
        }
      } catch {
        entry.failed = true;
        const status = document.createElement('p');
        status.setAttribute('role', 'status');
        status.textContent = 'Diagram unavailable. Mermaid source is shown below.';
        entry.host.replaceChildren(status, entry.original);
      } finally {
        entry.pending = false;
        draw(entry);
      }
    });
  }

  const observer = new IntersectionObserver(changes => {
    for (const change of changes) {
      const entry = entries.find(item => item.host === change.target);
      entry.visible = change.isIntersecting;
      draw(entry);
    }
  }, { rootMargin: '300px' });
  for (const block of document.querySelectorAll('pre code.language-mermaid, pre.mermaid')) {
    const original = block.closest('pre');
    const host = document.createElement('div');
    host.className = 'diagram';
    let heading = original.previousElementSibling;
    while (heading && !heading.matches('h1,h2,h3,h4')) heading = heading.previousElementSibling;
    if (heading?.matches('#from-request-to-commit, #when-a-computer-goes-offline')) {
      host.dataset.journey = heading.id;
      host.tabIndex = 0;
    }
    const entry = { source: block.textContent, label: original.getAttribute('aria-label') || heading?.textContent, original, host, visible: false, pending: false };
    original.replaceWith(host);
    host.append(original);
    entries.push(entry);
    observer.observe(host);
  }
  const redraw = () => entries.forEach(draw);
  new MutationObserver(redraw).observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme'] });
  media.addEventListener('change', redraw);
})();
