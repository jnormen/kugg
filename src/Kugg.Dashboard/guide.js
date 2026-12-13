'use strict'

const byId = id => document.getElementById(id)
// The board editor shows the flow map of its draft in a frame, without the guide around it.
const embedded = new URLSearchParams(location.search).get('embed') === '1'
if (embedded) document.documentElement.classList.add('embedded')
const dashboardScope = new URLSearchParams(location.search).get('scope')
if (dashboardScope) {
  const home = '/?workspace=' + encodeURIComponent(dashboardScope)
  document.querySelector('.dashboard-link').href = home + '#view-boards'
  for (const link of document.querySelectorAll('a[href="/#view-editor"]')) link.href = home + '#view-editor'
}
const article = byId('handbook')
for (const heading of article.querySelectorAll('h2[id]')) {
  const link = document.createElement('a')
  link.href = '#' + heading.id
  link.textContent = heading.textContent
  byId('sections').append(link)
}
const desktop = matchMedia('(min-width:1051px)')
function sizeContents() { byId('menu').open = desktop.matches }
desktop.addEventListener('change', sizeContents)
sizeContents()
function markSection() {
  const hash = embedded ? '#flow-map' : location.hash || '#flow-map'
  const tab = hash === '#flow-map' ? hash : '#handbook'
  document.documentElement.dataset.guide = tab === '#flow-map' ? 'map' : 'docs'
  for (const link of document.querySelectorAll('.guide-tabs a')) {
    if (link.hash === tab) link.setAttribute('aria-current','page')
    else link.removeAttribute('aria-current')
  }
  const target = document.getElementById(hash.slice(1))
  if (tab === '#flow-map') window.scrollTo(0,0)
  else target?.scrollIntoView()
  // A dialog can link directly to a subsection. Highlight its chapter in the contents.
  let chapter = target
  while (chapter && chapter !== article && !chapter.matches('h2, #flow-map')) chapter = chapter.previousElementSibling
  document.querySelectorAll('#menu nav a').forEach(link => {
    if (chapter && link.hash === '#' + chapter.id) link.setAttribute('aria-current', 'location')
    else link.removeAttribute('aria-current')
  })
}
window.addEventListener('hashchange', markSection)
markSection()
if (window.Prism) article.querySelectorAll('code.language-yaml, code.language-yml').forEach(code => Prism.highlightElement(code))

// Keep the local dashboard available while someone reads the handbook.
setInterval(() => {
  if (!document.hidden) fetch('/api/instance', {cache:'no-store'}).catch(() => {})
}, 60000)

