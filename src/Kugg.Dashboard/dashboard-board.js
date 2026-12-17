// The board keeps its filters and card actions separate from Jobs and the card drawer.
const BoardControls = (() => {
  const area = document.querySelector('.board-area')
  const search = document.getElementById('board-search')
  const dialog = document.getElementById('card-actions')
  const current = document.getElementById('board-current')
  const actions = document.getElementById('board-actions')
  const controls = [document.getElementById('card-repo').parentElement, document.getElementById('card-density').parentElement, document.getElementById('new-card')]
  let selected, pendingLink, menuCard, menuState

  function navigate(board, params) {
    dialog.close()
    if (board) {
      search.closest('.board-tools').append(...controls)
      if (params.get('repo') && params.get('job')) {
        pendingLink = {repo:params.get('repo'), job:params.get('job')}
        if (loaded) followLink()
      }
    } else {
      document.querySelector('header .spacer').before(...controls)
      pendingLink = null
      if (search.value) {
        search.value = ''
        render()
      }
    }
  }

  function followLink() {
    const target = pendingLink
    pendingLink = null
    if (locate(target)) openDrawer(target.repo, target.job, actions)
    else $('board-total').textContent = 'Card no longer available'
  }

  search.oninput = () => {
    boardFocus = null
    lastBoard = null
    render()
    if (search.value.trim()) selected?.scrollIntoView({block:'nearest', inline:'nearest'})
  }
  function filter(jobs) {
    const query = search.value.trim().toLowerCase()
    return query ? jobs.filter(({job}) => [job.title, '#' + job.id, job.reference]
      .some(value => value?.toLowerCase().includes(query))) : jobs
  }

  function refresh(boards, jobs) {
    const total = jobs.length
    const count = total + (total === 1 ? ' card' : ' cards')
    const label = search.value.trim() ? (total ? count + ' found' : 'No matching cards')
      : (boards.length > 1 ? boards.length + ' boards · ' : '') + count
    if ($('board-total').textContent !== label) $('board-total').textContent = label
    if (pendingLink) followLink()
    sync()
  }

  function select(card) {
    selected = card
    current.hidden = actions.hidden = !card
    if (!card) { current.textContent = ''; return }
    const title = '#' + card.dataset.job.split('-')[0] + '  ' + card.querySelector('.open-btn').textContent
    if (current.textContent !== title) current.textContent = title
    current.title = 'Open ' + title
  }

  // A live update can replace a control, move the card or withdraw the action.
  // Never send a choice made against one card to the next selected card.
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
    select(area.querySelector('article.lit') || (selected?.isConnected && selected)
      || area.querySelector('article.asks') || area.querySelector('article.card'))
  }

  current.onclick = () => selected?.querySelector('.open-btn').click()
  actions.onclick = () => show(selected, actions)
  document.addEventListener('focusin', e => {
    const card = e.target.closest('.board-area article.card')
    if (card && !dialog.open) select(card)
  })
  const list = document.getElementById('actions-list')
  const query = document.getElementById('actions-search')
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

  function show(card, opener) {
    if (!card?.isConnected) return
    select(card)
    menuCard = card
    menuState = state(card)
    const {repo, job} = card.dataset
    const entry = locate({repo, job})
    if (!menuState) return
    $('actions-title').textContent = current.textContent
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
      copyToClipboard(url.href, button)
    }, true)
    const stop = card.querySelector('.c-stop')
    if (stop && !stop.disabled) add(actionIcon('stop'), stop.textContent, () => card.querySelector('.c-stop')?.click()).className = 'stop-action'
    const empty = document.createElement('p')
    empty.textContent = 'No matching actions'
    empty.hidden = true
    list.append(empty)
    opener.focus({preventScroll:true})
    dialog.showModal()
  }
  return {navigate, filter, refresh, sync, show}
})()
