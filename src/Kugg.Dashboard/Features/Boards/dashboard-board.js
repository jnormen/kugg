// The board keeps its filters and card actions separate from Jobs and the card drawer.
const BoardControls = (() => {
  const area = document.querySelector('.board-area')
  const search = document.getElementById('board-search')
  const dialog = document.getElementById('card-actions')
  const tagRow = document.getElementById('board-tags')
  let pendingLink, menuCard, menuState, anchor, tag = '', unfiltered = 0

  function navigate(board, params) {
    dialog.close()
    if (board) {
      if (params.get('repo') && params.get('job')) {
        pendingLink = {repo:params.get('repo'), job:params.get('job')}
        if (loaded) followLink()
      }
    } else {
      pendingLink = null
      if (search.value || tag) {
        showAll()
        render()
      }
    }
  }

  function followLink() {
    const target = pendingLink
    // The job may be archived. The link waits until that is known.
    if (!locate(target) && !archiveReady()) return requestArchive()
    pendingLink = null
    if (locate(target)) openDrawer(target.repo, target.job, search)
    else $('board-total').textContent = 'Card no longer available'
  }

  search.oninput = () => {
    boardFocus = null
    lastBoard = null
    render()
    if (search.value.trim()) area.querySelector('article.card')?.scrollIntoView({block:'nearest', inline:'nearest'})
  }
  // A job opened from elsewhere must be on the board that opens.
  function showAll() {
    search.value = tag = ''
  }

  // Tags that differ only in case are the same tag. The row counts every card, whatever is chosen.
  function drawTags(jobs) {
    const tags = new Map()
    for (const {job} of jobs) for (const name of job.tags || []) {
      const key = name.toLowerCase()
      tags.set(key, {name:tags.get(key)?.name || name, count:(tags.get(key)?.count || 0) + 1})
    }
    if (!tags.has(tag)) tag = ''
    unfiltered = jobs.length
    tagRow.hidden = !tags.size
    const focused = tagRow.contains(document.activeElement) ? document.activeElement.dataset.tag : null
    const chip = (key, name, count) => `<button type="button" data-tag="${esc(key)}" aria-pressed="${key === tag}">${
      key ? `<span class="mark">${tagDot(name)}</span>` : ''}${esc(name)}<span class="count">${count}</span></button>`
    setHtml(tagRow, chip('', 'All', jobs.length) + [...tags].sort(([a], [b]) => a.localeCompare(b))
      .map(([key, {name, count}]) => chip(key, name, count)).join(''))
    if (focused !== null) [...tagRow.children].find(button => button.dataset.tag === focused)?.focus({preventScroll:true})
  }
  tagRow.onclick = event => {
    const button = event.target.closest('[data-tag]')
    if (!button) return
    tag = button.dataset.tag === tag ? '' : button.dataset.tag
    boardFocus = null
    render()
  }

  function filter(jobs) {
    drawTags(jobs)
    if (tag) jobs = jobs.filter(({job}) => job.tags?.some(name => name.toLowerCase() === tag))
    const query = search.value.trim().toLowerCase()
    return query ? jobs.filter(({job}) => [job.title, '#' + job.id, job.reference]
      .some(value => value?.toLowerCase().includes(query))) : jobs
  }

  function refresh(boards, jobs) {
    const total = jobs.length
    const count = tag && !search.value.trim() ? total + ' of ' + unfiltered + ' cards' : total + (total === 1 ? ' card' : ' cards')
    const label = search.value.trim() ? (total ? count + ' found' : 'No matching cards')
      : (boards.length > 1 ? boards.length + ' boards · ' : '') + count
    if ($('board-total').textContent !== label) $('board-total').textContent = label
    if (pendingLink) followLink()
    sync()
  }

  // A live update can replace a control, move the card or withdraw the action.
  // Never send a choice made against one card to a different card.
  function state(card) {
    const {repo, job} = card.dataset
    const entry = locate({repo, job})
    if (!entry || entry.repo.id !== repo) return null
    const {stage, workflow, actions, publishedHead, mergeCommit, pullRequest, title} = entry.job
    return JSON.stringify([repo, job, stage, workflow?.visit, actions, publishedHead, mergeCommit,
      pullRequest?.url, title, card.querySelector('.c-state').textContent,
      card.querySelector('.c-stop')?.disabled, card.classList.contains('lit')])
  }
  function sync() {
    if (dialog.open && (!menuCard.isConnected || state(menuCard) !== menuState)) dialog.close()
  }

  area.addEventListener('contextmenu', event => {
    const card = event.target.closest('article.card')
    if (!card || event.target.closest('a, input, textarea')) return
    event.preventDefault()
    const {clientX:x, clientY:y} = event
    show(card, card.querySelector('.c-actions'), x || y ? {x, y} : null)
  })

  function positionMenu() {
    if (!dialog.open) return
    const view = window.visualViewport
    const left = view?.offsetLeft || 0, top = view?.offsetTop || 0
    const right = left + (view?.width || innerWidth), bottom = top + (view?.height || innerHeight)
    const gap = 10
    dialog.style.maxHeight = Math.max(0, bottom - top - 2*gap) + 'px'
    const {width, height} = dialog.getBoundingClientRect()
    const x = anchor.x + width > right - gap && anchor.right - width >= left + gap ? anchor.right - width : anchor.x
    const y = anchor.y + height > bottom - gap && anchor.top - height >= top + gap ? anchor.top - height : anchor.y
    dialog.style.left = Math.max(left + gap, Math.min(x, right - gap - width)) + 'px'
    dialog.style.top = Math.max(top + gap, Math.min(y, bottom - gap - height)) + 'px'
  }
  window.addEventListener('resize', positionMenu)
  window.visualViewport?.addEventListener('resize', positionMenu)
  const list = document.getElementById('actions-list')
  const query = document.getElementById('actions-search')
  query.onkeydown = event => {
    if (event.key !== 'Escape' || event.isComposing) return
    event.preventDefault()
    event.stopPropagation()
    dialog.close()
  }
  query.oninput = () => {
    const text = query.value.trim().toLowerCase()
    for (const button of list.querySelectorAll('button')) button.hidden = !button.textContent.toLowerCase().includes(text)
    list.querySelector('p').hidden = !!list.querySelector('button:not([hidden])')
  }
  dialog.onclose = () => {
    if (!dialog.open) {
      list.replaceChildren()
      menuCard = null
    }
  }
  dialog.onclick = e => {
    if (e.target.closest('[data-dismiss-actions]')) dialog.close()
    if (e.target !== dialog) return
    const box = dialog.getBoundingClientRect()
    if (e.clientX < box.left || e.clientX > box.right || e.clientY < box.top || e.clientY > box.bottom) dialog.close()
  }

  function show(card, opener, point) {
    if (!card?.isConnected) return
    menuCard = card
    menuState = state(card)
    const {repo, job} = card.dataset
    const entry = locate({repo, job})
    if (!menuState) return
    $('actions-title').textContent = '#' + job.split('-')[0] + '  ' + entry.job.title
    list.replaceChildren()
    query.value = ''
    function add(mark, label, run, keepOpen = false) {
      const button = document.createElement('button')
      button.type = 'button'
      button.innerHTML = mark + '<span>' + esc(label) + '</span>'
      button.onclick = () => {
        if (!card.isConnected || state(card) !== menuState) return dialog.close()
        if (!keepOpen) dialog.close()
        run(button)
      }
      list.append(button)
      return button
    }
    const primary = card.querySelector('.rv-btn,a.pill')
    if (primary) add(primary.querySelector('svg')?.outerHTML || '', primary.textContent.trim(), () => card.querySelector('.rv-btn,a.pill')?.click())
    add(actionIcon('details'), 'Open card', () => card.querySelector('.open-btn').click())
    if (!primary?.hasAttribute('data-review') && hasChange(entry.job))
      add(icon('diff'), 'Review the change', () => openReview(repo, job, opener))
    add(actionIcon('conversation'), 'Open conversation', () => openDrawer(repo, job, opener, null, 'conversation'))
    if (!DEMO_MODE && entry.job.actions?.some(a => a.id === 'consult'))
      add(actionIcon('advice'), 'Ask an expert', () => {
        if (openReply(repo, job, opener)) R('reply-ask').open = true
      })
    add(icon('observability'), 'View timeline', () => openDrawer(repo, job, opener, null, 'timeline'))
    const focused = card.classList.contains('lit')
    add(actionIcon(focused ? 'shrink' : 'expand'), focused ? 'Show all cards' : 'Focus on this card', () => {
      boardFocus = focused ? null : {repo, job}
      render()
      card.scrollIntoView({block:'nearest',inline:'nearest'})
    })
    add(actionIcon('copy'), 'Copy card link', button => {
      const url = new URL(location.pathname, location.origin)
      if (activeWorkspace) url.searchParams.set('workspace', activeWorkspace)
      if (DEMO_MODE) url.pathname = '/demo'
      url.hash = 'view-boards?' + new URLSearchParams({repo, job})
      button.dataset.label = 'Copy card link'
      once(button, () => copyToClipboard(url.href, button))
    }, true)
    const stop = card.querySelector('.c-stop')
    if (stop && !stop.disabled) add(actionIcon('stop'), stop.textContent, () => card.querySelector('.c-stop')?.click()).className = 'stop-action'
    const empty = document.createElement('p')
    empty.textContent = 'No matching actions'
    empty.hidden = true
    list.append(empty)
    opener.focus({preventScroll:true})
    const box = opener.getBoundingClientRect()
    anchor = point ? { ...point, right:point.x, top:point.y }
      : {x:box.left, right:box.right, y:box.bottom + 5, top:box.top - 5}
    // Keep the on-screen keyboard out of the way until a touch user chooses Search.
    query.autofocus = !matchMedia('(pointer: coarse)').matches
    dialog.showModal()
    positionMenu()
    dialog.scrollTop = 0
  }
  const waiting = () => !!pendingLink && !locate(pendingLink)

  return {navigate, filter, refresh, sync, show, showAll, waiting}
})()
