'use strict'

const scope = new URLSearchParams(location.search).get('scope')
const scoped = path => path + (scope ? '?scope=' + encodeURIComponent(scope) : '')
if (scope) {
  const home = '/?workspace=' + encodeURIComponent(scope)
  document.querySelector('.dashboard-link').href = home + '#view-boards'
  for (const link of document.querySelectorAll('a[href="/#view-editor"]')) link.href = home + '#view-editor'
  for (const link of document.querySelectorAll('a[href^="/guide/wiki/"],a[href="/guide"]')) link.href = scoped(link.pathname)
}

const desktop = matchMedia('(min-width: 941px)')
const menu = document.getElementById('menu')
function sizeMenu() { menu.open = desktop.matches }
sizeMenu()
desktop.addEventListener('change', sizeMenu)
menu.addEventListener('keydown', event => {
  if (event.key === 'Escape' && !desktop.matches) {
    menu.open = false
    menu.querySelector('summary').focus()
  }
})

// All artwork uses local vector paths, including on an offline runner.
const artwork = {
  ...ICON,
  git: '<rect x="4" y="4" width="16" height="16" rx="2" transform="rotate(45 12 12)" fill="currentColor"/><path d="M8 5 16 13M12 9V17" stroke="var(--panel)"/><g fill="var(--panel)" stroke="none"><circle cx="12" cy="9" r="2"/><circle cx="16" cy="13" r="2"/><circle cx="12" cy="17" r="2"/></g>',
  columns: '<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M9 4v16M15 4v16"/>',
  layers: '<path d="m2 7 10-5 10 5-10 5zM2 12l10 5 10-5M2 17l10 5 10-5"/>',
  link: '<path d="m9 15 6-6m-5-3 2-2a6 6 0 0 1 8 8l-2 2m-4 4-2 2a6 6 0 0 1-8-8l2-2"/>',
  book: '<path d="M12 6Q7 3 2 5v15q5-2 10 1 5-3 10-1V5q-5-2-10 1v15"/>'
}
const locationsList = document.querySelector('#how-it-works + p + ul')
if (locationsList) {
  locationsList.className = 'code-locations'
  locationsList.querySelectorAll('strong').forEach((el, i) => {
    const icon = document.createElement('i')
    icon.dataset.icon = ['layers', 'code', 'git'][i]
    el.prepend(icon)
  })
}
for (const el of document.querySelectorAll('[data-icon]')) {
  el.innerHTML = '<svg aria-hidden="true" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">' +
    (artwork[el.dataset.icon] || ICON.docs) + '</svg>'
}
if (window.Prism) document.querySelectorAll('code.language-yaml, code.language-yml').forEach(code => Prism.highlightElement(code))

function bindSearch(input, skills, display) {
  let timer, pending
  input.addEventListener('input', () => {
    clearTimeout(timer)
    pending?.abort()
    const value = input.value.trim()
    if (!value) return display(null)
    timer = setTimeout(async () => {
      pending = new AbortController()
      try {
        const response = await fetch('/guide/search?' + (skills ? 'skills=1&' : '') + 'q=' + encodeURIComponent(value), {signal:pending.signal})
        if (!response.ok) throw new Error()
        const pages = await response.json()
        if (input.value.trim() === value) display(pages)
      } catch (error) {
        if (error.name !== 'AbortError') display([], 'Search unavailable. Clear the field to browse.')
      }
    }, 100)
  })
}

bindSearch(document.getElementById('topics'), false, (pages, error) => {
  const results = document.getElementById('matches')
  results.hidden = !pages
  document.getElementById('sections').hidden = !!pages
  results.replaceChildren()
  if (!pages) return
  if (!pages.length) results.textContent = error || 'No matching topics.'
  for (const page of pages) {
    const a = document.createElement('a')
    a.href = scoped('/guide/wiki/' + page.id)
    a.textContent = page.title
    results.append(a)
  }
})
const search = document.getElementById('skill-search')
if (search) {
  const entries = document.querySelectorAll('.skill-entry')
  const count = document.getElementById('skill-count')
  count.textContent = entries.length + ' guides'
  bindSearch(search, true, (pages, error) => {
    const ids = pages && new Set(pages.map(page => page.id))
    for (const entry of entries) entry.hidden = !!ids && !ids.has(entry.dataset.id)
    for (const group of document.querySelectorAll('#skill-results details')) {
      const visible = group.querySelectorAll('a:not([hidden])').length
      group.hidden = !visible
      group.open = !!ids && visible > 0
      group.querySelector('summary span').textContent = visible
    }
    const n = ids?.size ?? entries.length
    count.textContent = error || (n ? n + (n === 1 ? ' guide' : ' guides') : 'No matching guides. Try another word.')
  })
}

setInterval(() => {
  if (!document.hidden) fetch('/api/instance', {cache:'no-store'}).catch(() => {})
}, 60000)

// A reader guide is useful on its own. Preserve the Markdown text as the no-script fallback.
function decisionTree(block) {
  const tree = document.createElement('ol')
  tree.className = 'decisions'
  const levels = [{indent:-1, list:tree}]
  for (const raw of block.textContent.trimEnd().split('\n')) {
    if (!raw.trim() || raw.trim() === '↓') continue
    const indent = raw.search(/[├└]/)
    while (levels.at(-1).indent > indent) levels.pop()
    if (indent > levels.at(-1).indent && levels.at(-1).list.lastChild) {
      const list = document.createElement('ul')
      levels.at(-1).list.lastChild.append(list)
      levels.push({indent, list})
    }
    const item = document.createElement('li')
    const text = indent < 0 ? raw.trim() : raw.slice(indent + 1).replace(/^─+/, '').trim()
    const [condition, ...outcome] = text.split(' → ')
    item.append(condition)
    if (outcome.length) {
      const result = document.createElement('strong')
      result.textContent = outcome.join(' → ')
      item.append(' → ', result)
    }
    levels.at(-1).list.append(item)
  }
  block.parentElement.replaceWith(tree)
}
if (document.querySelector('h1[id^="skill/"]')) {
  for (const block of document.querySelectorAll('pre code.language-text')) decisionTree(block)
  for (const heading of document.querySelectorAll('article > h2')) {
    if (!['Technical detail', 'Example', 'Examples', 'What it uses'].includes(heading.textContent)) continue
    const details = document.createElement('details')
    const summary = document.createElement('summary')
    summary.textContent = heading.textContent
    details.append(summary)
    while (heading.nextElementSibling && !heading.nextElementSibling.matches('h2,.return')) details.append(heading.nextElementSibling)
    heading.replaceWith(details)
  }
}

// Long reference tables stay searchable. Read one dashboard view or field at a time.
for (const table of document.querySelectorAll('article table')) {
  if (table.rows.length < 12 || table.rows[0].cells.length !== 2) continue
  const topics = document.createElement('div')
  topics.className = 'directory'
  for (const row of table.tBodies[0].rows) {
    const details = document.createElement('details')
    const summary = document.createElement('summary')
    summary.append(...row.cells[0].childNodes)
    details.append(summary, ...row.cells[1].childNodes)
    topics.append(details)
  }
  table.replaceWith(topics)
}
const examples = document.querySelectorAll('pre code.language-yaml')
for (const block of examples) {
  const pre = block.parentElement
  const label = pre.previousElementSibling
  const named = label?.matches('p') && label.firstChild?.nodeName === 'STRONG' && label.childNodes.length === 1
  if (examples.length < 3 && block.textContent.trim().split('\n').length < 16) continue
  const details = document.createElement('details')
  const summary = document.createElement('summary')
  summary.textContent = named ? label.textContent + ' · YAML' : 'View YAML example'
  if (named) label.remove()
  pre.replaceWith(details)
  details.append(summary, pre)
}
