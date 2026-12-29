// Render the chapter overview on entry. Defer diagrams in later sections until they approach the viewport.
(() => {
  const theme = () => document.documentElement.dataset.theme === 'light' ? 'neutral' : 'dark';
  const drawn = new Set();
  const runtimeUrl = new URL('mermaid.min.js', document.currentScript.src).href;
  let runtime, sequence = 0, queue = Promise.resolve();
  const entries = new WeakMap();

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
    queue = queue.then(async () => {
      try {
        const mermaid = await load();
        mermaid.initialize({ startOnLoad: false, securityLevel: 'strict', theme: theme(), fontFamily: 'system-ui, sans-serif' });
        // Isolate Mermaid's temporary measuring elements, including when parsing fails.
        const scratch = document.createElement('div');
        scratch.style.cssText = 'position:absolute;left:-100000px;top:0';
        document.body.append(scratch);
        let result;
        try { result = await mermaid.render(`documentation-diagram-${++sequence}`, entry.source, scratch); }
        finally { scratch.remove(); }
        entry.host.innerHTML = result.svg;
        const picture = entry.host.querySelector('svg');
        // Keep the text at its designed size; the containing diagram scrolls on narrow screens.
        picture.style.minWidth = `${picture.viewBox.baseVal.width}px`;
        if (entry.label) {
          picture.setAttribute('role', 'img');
          picture.setAttribute('aria-label', entry.label);
        }
        entry.host.dataset.diagramTheme = theme();
        drawn.add(entry);
      } catch {
        const status = document.createElement('p');
        status.setAttribute('role', 'status');
        status.textContent = 'Diagram unavailable. Mermaid source is shown below.';
        entry.host.replaceChildren(status, entry.original);
      }
    });
  }

  const observer = new IntersectionObserver(changes => {
    for (const change of changes) {
      if (!change.isIntersecting) continue;
      observer.unobserve(change.target);
      draw(entries.get(change.target));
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
    const entry = { source: block.textContent, label: original.getAttribute('aria-label') || heading?.textContent, original, host };
    original.replaceWith(host);
    host.append(original);
    entries.set(host, entry);
    // A linked section can begin with a table taller than the viewport.
    if (heading?.matches('h1') || (heading?.id && location.hash === '#' + heading.id)) draw(entry);
    else observer.observe(host);
  }
  addEventListener('themechange', () => drawn.forEach(draw));
})();
