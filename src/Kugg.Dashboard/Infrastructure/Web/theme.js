// Light or dark, set before the page is drawn. System follows the computer, also while the page is open.
globalThis.KuggTheme = (() => {
  // Not factory.theme: an old version saved a theme there, and nobody has chosen this one yet.
  const KEY = 'kugg.theme', computer = matchMedia('(prefers-color-scheme: dark)')
  const choice = () => {
    let saved = null
    try { saved = localStorage.getItem(KEY) } catch { /* Storage can be blocked. The computer's setting still applies. */ }
    return ['light', 'dark'].includes(saved) ? saved : 'system'
  }
  let picked = choice()
  const apply = () => {
    const theme = picked === 'system' ? computer.matches ? 'dark' : 'light' : picked
    if (document.documentElement.dataset.theme === theme) return
    document.documentElement.dataset.theme = theme
    dispatchEvent(new Event('themechange'))
  }
  function choose(theme) {
    picked = theme
    try { theme === 'system' ? localStorage.removeItem(KEY) : localStorage.setItem(KEY, theme) } catch { /* The choice lasts until the page is closed. */ }
    apply()
  }
  apply()
  computer.addEventListener('change', apply)
  addEventListener('storage', () => { picked = choice(); apply() })
  return {choice: () => picked, choose}
})()
