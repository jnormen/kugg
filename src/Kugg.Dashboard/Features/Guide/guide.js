'use strict'

document.documentElement.dataset.guide = 'map'
// Keep links from older dashboards, help buttons and bookmarks working.
const options = new URLSearchParams(location.search)
if (options.get('embed') === '1') document.documentElement.classList.add('embedded')
const scope = options.get('scope')
if (scope) {
  document.querySelector('.dashboard-link').href = '/?workspace=' + encodeURIComponent(scope) + '#view-boards'
  document.querySelector('.guide-tabs a:last-child').search = '?scope=' + encodeURIComponent(scope)
}
function followBookmark() {
  const key = location.hash.slice(1)
  if (options.get('embed') === '1' || !key || key === 'flow-map') return
  const page = key === 'handbook' ? 'intro' : key
  if (/^[a-z0-9_-]+(?:\/[a-z0-9_-]+)*$/i.test(page))
    location.replace('/guide/wiki/' + page + (scope ? '?scope=' + encodeURIComponent(scope) : ''))
}
followBookmark()
window.addEventListener('hashchange', followBookmark)
setInterval(() => {
  if (!document.hidden) fetch('/api/instance', {cache:'no-store'}).catch(() => {})
}, 60000)
