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
const article = byId('handbook-text')
// Keep the Markdown readable on GitHub and add illustrations only in the handbook.
const locationsList = article.querySelector('#how-it-works + p + ul')
if (locationsList) {
  const paths = [
    '<rect x="3" y="3" width="18" height="7" rx="2"/><rect x="3" y="14" width="18" height="7" rx="2"/><path d="M7 6.5h1M7 17.5h1"/>',
    '<rect x="4" y="4" width="16" height="13" rx="2"/><path d="M2 20h20M10 9l-2 2 2 2m4-4 2 2-2 2"/>',
    '<circle cx="6" cy="5" r="2.5"/><circle cx="18" cy="6" r="2.5"/><circle cx="6" cy="19" r="2.5"/><path d="M6 8v8m12-7c0 6-12 2-12 7"/>'
  ]
  locationsList.classList.add('code-locations')
  locationsList.querySelectorAll('li > strong').forEach((title, i) => {
    if (paths[i]) title.insertAdjacentHTML('afterbegin', '<svg aria-hidden="true" width="34" height="34" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round">' + paths[i] + '</svg>')
  })
}
// Named groups keep tasks together even when their reference material lives elsewhere.
const chapters = [
  ['Get started', 'how-to-guides-and-faq', 'how-it-works', 'how-the-pieces-fit', 'open-the-default-board', 'enterprise-demo'],
  ['Run and troubleshoot', 'explore-your-own-flow', 'start-a-card-from-jobs', 'run-and-resume',
    'when-an-agent-gets-stuck', 'move-a-card-to-another-board'],
  ['Agents and memory', 'standalone-agents', 'assign-skills-and-edit-their-source', 'document-a-reusable-skill',
    'check-a-skill', 'optimize-a-skill', 'remember-a-decision', 'ask-an-agent-before-you-answer'],
  ['Configure a workspace', 'create-or-copy-a-board', 'connect-a-repository', 'templates-and-updates',
    'manage-workspace-triggers', 'connections-and-external-trigger-previews', 'board-settings'],
  ['Build and test a board', 'build-a-board-that-asks-for-help', 'add-a-reviewer-to-dark-factory',
    'test-a-route-on-your-board', 'compare-a-step-with-a-real-job', 'try-a-board-change'],
  ['Delivery and approval', 'default-board-routes', 'how-the-dark-factory-board-is-configured',
    'how-acceptance-criteria-are-verified', 'human-review-on-a-pull-request', 'change-what-approve-means',
    'pull-request-metrics', 'learning-from-card-history'],
  ['Technical reference', 'factory-contract', 'read-the-boards-from-an-agent-cli', 'what-do-i-configure-in-yaml',
    'board-and-column-fields', 'step-and-agent-fields', 'route-and-approval-fields']
]
const menu = byId('menu')
const links = new Map(Array.from(menu.querySelectorAll('nav a'), link => [link.hash.slice(1),link]))
function addTopic(group, heading) {
  const link = document.createElement('a')
  link.href = '#' + heading.id
  link.textContent = heading.textContent
  group.append(link)
  links.set(heading.id, link)
}
for (const [title, ...ids] of chapters) {
  const group = document.createElement('details')
  const summary = document.createElement('summary')
  summary.textContent = title
  group.append(summary)
  for (const id of ids) if (byId(id)) addTopic(group, byId(id))
  byId('sections').append(group)
}
// Newly written chapters remain discoverable before anyone curates the menu.
for (const heading of article.querySelectorAll(':scope > h2[id]')) {
  if (!links.has(heading.id)) addTopic(byId('sections').lastElementChild, heading)
}
const desktop = matchMedia('(min-width:1051px)')
function sizeContents() { menu.open = desktop.matches }
desktop.addEventListener('change', sizeContents)
sizeContents()
menu.addEventListener('click', event => {
  if (!desktop.matches && event.target.closest('a')) menu.open = false
})

const directoryLink = article.querySelector('a[href="skills.md"]')
const directoryTemplate = byId('catalog-template').content
if (directoryLink) directoryLink.parentElement.replaceWith(directoryTemplate)
else byId('skill-guides').after(directoryTemplate)
const search = byId('skill-search')
const results = byId('skill-results')
const statusText = byId('skill-catalog').querySelector('[role=status]')
let catalog
function filterSkills(selected) {
  const terms = search.value.toLowerCase().trim().split(/\s+/)
  let count = 0
  for (const group of results.children) {
    let matches = 0
    for (const item of group.querySelectorAll('.skill-entry')) {
      const text = item.textContent.toLowerCase()
      item.hidden = selected ? item !== selected : !terms.every(term => text.includes(term))
      item.querySelector(':scope > div').hidden = item !== selected
      if (!item.hidden) matches++
    }
    group.hidden = matches === 0
    group.open = matches > 0 && (!!selected || !!terms[0])
    group.querySelector('summary span').textContent = matches
    count += matches
  }
  statusText.textContent = count ? count + (count === 1 ? ' guide' : ' guides')
    : 'No matching guides. Try another word or clear the search.'
}
search.addEventListener('input', () => {
  if (location.hash.startsWith('#skill/')) history.replaceState(null, '', '#skill-guides')
  filterSkills()
})
function loadCatalog() {
  // The flow map and embedded board editor do not need the bundled reader guides.
  return catalog ??= fetch('/guide/skills').then(async response => {
    if (!response.ok) throw new Error()
    results.innerHTML = await response.text()
    filterSkills()
  }).catch(() => {
    catalog = null
    statusText.textContent = 'Could not load the guides. Reload the handbook to try again.'
  })
}
async function markSection() {
  const hash = embedded ? '#flow-map' : location.hash || '#flow-map'
  const tab = hash === '#flow-map' ? hash : '#handbook'
  document.documentElement.dataset.guide = tab === '#flow-map' ? 'map' : 'docs'
  for (const link of document.querySelectorAll('.guide-tabs a')) {
    if (link.hash === tab) link.setAttribute('aria-current','page')
    else link.removeAttribute('aria-current')
  }
  if (tab === '#flow-map') return window.scrollTo(0,0)
  const skill = hash.startsWith('#skill/')
  if (skill) {
    await loadCatalog()
    if (location.hash !== hash) return
  } else loadCatalog()
  const target = byId(hash.slice(1))
  if (results.children.length && (skill || hash === '#skill-guides' || results.querySelector('.skill-entry > div:not([hidden])'))) {
    filterSkills(skill ? target : null)
    if (skill && !target) statusText.textContent = 'This skill is unavailable in this build. Choose another guide.'
  }
  let chapter = skill ? byId('skill-guides') : target
  while (chapter && !links.has(chapter.id)) chapter = chapter.previousElementSibling
  const active = links.get(chapter?.id)
  for (const link of links.values()) {
    if (link === active) link.setAttribute('aria-current', 'location')
    else link.removeAttribute('aria-current')
  }
  for (const group of byId('sections').children) {
    group.open = group.contains(active) || (hash === '#handbook' && !group.previousElementSibling)
  }
  if (desktop.matches) active?.scrollIntoView({block:'nearest'})
  if (hash === '#handbook') window.scrollTo(0,0)
  else (target ?? chapter)?.scrollIntoView()
}
window.addEventListener('hashchange', markSection)
markSection()
if (window.Prism) article.querySelectorAll('code.language-yaml, code.language-yml').forEach(code => Prism.highlightElement(code))

// Keep the local dashboard available while someone reads the handbook.
setInterval(() => {
  if (!document.hidden) fetch('/api/instance', {cache:'no-store'}).catch(() => {})
}, 60000)

