// Settings > Overview: one workspace, its boards and repositories in a list, and what is chosen beside it.
const WorkspacePage = (() => {
  // One tone per column, as the Route view draws its columns.
  const tones = ['#a9b6d3', '#6f9cff', '#7fd1ae', '#e39a5c', '#c79bf2']
  // The text a person has typed stays here, so choosing something else and coming back never loses it.
  const files = new Map()
  let ws, boards = [], pick = {}, resized, mapped = '', paused = null, fromList = false

  const link = (kind, id) => '#view-workspaces' + (kind ? '?' + kind + '=' + encodeURIComponent(id) : '')
  const same = (kind, id) => pick.kind === kind && pick.id === id
  const steps = board => Object.keys(board.stepDefinitions || {}).length
  const repoItem = repo => `<a class="wp-chip" href="${link('repo', repo.identity)}">${actionIcon('repo')}<span>${esc(repo.name)}</span></a>`
  const boardItem = board => `<a class="wp-chip" href="${link('board', board.workspaceId)}">${icon('board')}<span>${esc(board.workspaceName)}</span></a>`
  const noRepositories = '<p class="wp-note">No repository yet. A job that needs one waits until one is chosen.</p>'

  function choose(params) {
    const kind = params.has('board') ? 'board' : params.has('repo') ? 'repo' : ''
    pick = {kind, id: kind && params.get(kind)}
    const item = kind === 'board' ? boards.find(board => board.workspaceId === pick.id)
      : kind === 'repo' ? ws.repositories.find(repo => repo.identity === pick.id) : ws
    if (item) return item
    // A board can still be loading. Otherwise it is gone, and the workspace itself takes the page.
    if (kind === 'board' && !loaded) return null
    pick = {kind: ''}
    return ws
  }

  function list() {
    const item = (kind, id, glyph, name) => `<a class="wp-item" data-pick="${esc(kind + ':' + (id || ''))}" href="${link(kind, id)}"><span class="wp-glyph">${glyph}</span><span>${esc(name)}</span></a>`
    return item('', '', actionIcon('workspace'), ws.name)
      + `<section><h3>Boards <small>${loaded ? boards.length : 'Loading…'}</small><button type="button" class="btn" data-ws-board>${buttonLabel('plus', 'New board')}</button></h3>
        ${boards.map(board => item('board', board.workspaceId, icon('board'), board.workspaceName)).join('')}</section>
      <section><h3>Repositories <small>${ws.repositories.length}</small><button type="button" class="btn" ${ws.repositoryRoot ? 'hidden' : ''} data-repo-add="${esc(ws.id)}" data-name="${esc(ws.name)}">${buttonLabel('plus', 'Add repository')}</button></h3>
        ${ws.repositories.map(repo => item('repo', repo.identity, actionIcon('repo'), repo.name)).join('')}</section>`
  }

  const top = (glyph, name, note, actions) => `<div class="wp-top"><span class="wp-glyph">${glyph}</span><div><h2 tabindex="-1">${name}</h2>${note}</div><div class="wp-actions">${actions}</div></div>`

  function workspace() {
    return top(actionIcon('workspace'), esc(ws.name) + ' ' + workspaceOrigin(ws),
      `<p class="wp-note">${esc(workspaceUpdateLabel(ws))}. ${ws.inheritedBoards?.length ? 'Only inherited boards receive future template updates.' : 'Your boards stay as you edit them.'}</p>
      ${ws.workspaceFolder ? '<p class="wp-note mono ws-path">' + esc(ws.workspaceFolder) + '</p>' : ''}`,
      `<button type="button" class="btn" data-ws-guide>${buttonLabel('advice','Guide me')}</button>
      <button type="button" class="btn" data-ws-rename="${esc(ws.id)}" data-name="${esc(ws.name)}">${buttonLabel('edit', 'Edit workspace')}</button>${workspaceRemoveButton(ws, true)}`)
      + workspaceProblem(ws)
      + '<section class="wp-section" data-boards></section>'
      + '<section class="wp-section"><h3>Every board can work in</h3>' + (ws.repositories.length ? '<div class="wp-chips">' + ws.repositories.map(repoItem).join('') + '</div>' : noRepositories) + '</section>'
  }

  function board(item) {
    const inherited = ws.inheritedBoards?.includes(item.workspaceId)
    const from = boards.filter(other => other !== item && other.handoffs?.includes(item.workspaceId))
    const to = boards.filter(other => other !== item && item.handoffs?.includes(other.workspaceId))
    const row = (name, items, none) => `<dt>${name}</dt><dd>${items.length ? '<div class="wp-chips">' + items.join('') + '</div>' : none}</dd>`
    return top(icon('board'), esc(item.workspaceName),
      '<p class="wp-note">' + (inherited ? 'Inherited. Receives template updates.' : 'Independent. Stays as you edit it.') + '</p>',
      `<a class="btn" data-edit-board="${esc(item.id)}" href="#view-editor?board=${encodeURIComponent(item.workspaceId)}">${buttonLabel('edit', 'Edit board')}</a>
      <button type="button" class="btn danger" data-delete-board="${esc(item.id)}" aria-label="Delete board ${esc(item.workspaceName)}">${buttonLabel('trash', 'Delete')}</button>`)
      + '<section class="wp-section"><h3>Connections</h3><dl class="wp-links">'
      + row('Gets jobs from', from.map(boardItem), '<p class="wp-note">No other board</p>')
      + row('Hands over to', to.map(boardItem), '<p class="wp-note">No other board. Jobs finish here.</p>')
      + row('Can work in', ws.repositories.map(repoItem), noRepositories) + '</dl></section>'
  }

  function repository(item) {
    const place = item.path ? item.path + (item.present ? '' : ' · not on this machine') : item.identity + ' · runner'
    return top(actionIcon('repo'), esc(item.name), '<p class="wp-note">' + esc(place) + '. Every board can work here.</p>',
      `<button type="button" class="btn danger" ${ws.repositoryRoot ? 'hidden' : ''} data-repo-remove="${esc(ws.id)}" data-path="${esc(item.path)}" data-identity="${esc(item.identity)}" data-name="${esc(item.name)}" aria-label="Remove ${esc(item.name)}">${buttonLabel('trash', 'Remove')}</button>`)
      + `<section class="wp-section"><h3>Ignore file ${handbookHelp('ignoreFile')}</h3><div class="wp-columns"><div data-ignore></div>
        <ul><li><b>Secrets.</b> Name files with passwords, tokens or keys. Kugg always stops .env and key files.</li>
        <li><b>Examples.</b> Share .env.example without values.</li>
        <li><b>Already pushed.</b> A rule does not remove a secret from the history. Replace the key.</li></ul></div></section>`
  }

  // The ignore file is read through a connected computer, since the server has no sign-in to Git.
  async function askComputer(body) {
    const result = await fetch('/api/workspaces/ignore-file', {method: 'POST', headers: {'Content-Type': 'application/json', 'X-Kugg-Dashboard': 'workspace'}, body: JSON.stringify(body)})
    if (result.status === 412) throw Object.assign(Error('changed'), {current: await result.json()})
    if (!result.ok) throw Error(await result.text())
    return result.json()
  }

  async function openFile(identity) {
    const file = {loading: true}
    files.set(identity, file)
    drawFile(identity)
    try { Object.assign(file, await askComputer({workspace: ws.id, repository: identity}), {loading: false}); file.draft = file.text }
    catch (error) { Object.assign(file, {loading: false, problem: error.message}) }
    if (files.get(identity) === file) drawFile(identity)
  }

  function drawFile(identity) {
    const host = $('monitor-body').querySelector('[data-ignore]'), file = files.get(identity)
    if (!host || !same('repo', identity)) return
    if (file.loading) { host.innerHTML = '<p class="wp-note" role="status">Reading .gitignore from a connected computer…</p>'; return }
    if (file.problem) {
      host.innerHTML = '<p role="alert">' + esc(file.problem) + '</p><button type="button" class="btn" data-ignore-retry>' + buttonLabel('retry', 'Try again') + '</button>'
      host.querySelector('button').onclick = () => openFile(identity)
      return
    }
    host.innerHTML = `<textarea aria-label=".gitignore" spellcheck="false" autocapitalize="off" wrap="off"></textarea>
      <div class="wp-save"><p class="wp-note" role="status"></p><button type="button" class="btn primary" data-ignore-save>${buttonLabel('save', 'Save to a branch')}</button></div>`
    const text = host.querySelector('textarea'), save = host.querySelector('button'), status = host.querySelector('[role=status]')
    // The save can end after the person has looked at something else, so the state is kept with the file.
    const refresh = file.refresh = () => {
      text.readOnly = !!file.saving
      save.disabled = file.saving || !unsaved(file)
      status.innerHTML = file.saving ? 'Saving through a connected computer…'
        : file.changed ? esc(file.changed) + ' <button type="button" class="btn" data-ignore-new>' + buttonLabel('retry', 'Open the new version') + '</button>'
        : file.failed ? esc(file.failed)
        : !file.branch ? 'Counts when it is merged to ' + esc(file.base) + '.'
        : 'Saved to <code>' + esc(file.branch) + '</code>. It counts when it is merged to ' + esc(file.base) + '.'
          + (file.link ? ' <a href="' + esc(file.link) + '" target="_blank" rel="noopener noreferrer">Create the pull request</a>' : ' Create the pull request where the repository is.')
      const again = status.querySelector('[data-ignore-new]')
      if (again) again.onclick = () => openFile(identity)
    }
    text.value = file.draft
    refresh()
    text.oninput = () => { file.draft = text.value; if (file.failed) file.failed = ''; refresh() }
    save.onclick = () => saveFile(identity, file)
  }

  const plain = text => text.replaceAll('\r\n', '\n').trimEnd()
  const unsaved = file => file.draft !== undefined && plain(file.draft) !== plain(file.text)

  async function saveFile(identity, file) {
    const text = file.draft
    const send = () => askComputer({workspace: ws.id, repository: identity, text, version: file.version})
    Object.assign(file, {saving: true, failed: '', changed: ''})
    file.refresh()
    try {
      const saved = await send().catch(error => {
        // What was saved or opened here is what the branch has now, so nobody else's change is in the way.
        if (!error.current || plain(error.current.text) !== plain(file.text)) throw error
        file.version = error.current.version
        return send()
      })
      Object.assign(file, {branch: saved.branch, link: saved.link, text})
    } catch (error) {
      if (error.current) file.changed = error.current.problem + ' Copy your lines before you open it.'
      else file.failed = error.message
    }
    file.saving = false
    file.refresh()
  }

  // Boards from left to right in the order a job can take. Links that lead back are drawn below the boards.
  function plan(width) {
    const ids = boards.map(board => board.workspaceId)
    const links = boards.flatMap(board => (board.handoffs || []).filter(to => to !== board.workspaceId && ids.includes(to)).map(to => ({from: board.workspaceId, to})))
    const out = id => links.filter(item => item.from === id), state = new Map(), order = []
    const visit = id => {
      state.set(id, 'open')
      for (const item of out(id)) {
        if (state.get(item.to) === 'open') item.back = true
        else if (!state.has(item.to)) visit(item.to)
      }
      state.set(id, 'done'); order.unshift(id)
    }
    const starts = ids.filter(id => !links.some(item => item.to === id))
    for (const id of [...starts, ...ids]) if (!state.has(id)) visit(id)
    const ahead = links.filter(item => !item.back), depth = new Map()
    for (const id of order) depth.set(id, Math.max(0, ...ahead.filter(item => item.to === id).map(item => depth.get(item.from) + 1)))
    // A board that only sends stands right before the first one it sends to.
    for (const id of order) if (out(id).some(item => !item.back) && !ahead.some(item => item.to === id))
      depth.set(id, Math.min(...ahead.filter(item => item.from === id).map(item => depth.get(item.to))) - 1)
    const linked = ids.filter(id => links.some(item => item.from === id || item.to === id)), alone = ids.filter(id => !linked.includes(id))
    const columns = linked.length ? Math.max(...linked.map(id => depth.get(id))) + 1 : 0
    const size = [152, 136].find(w => columns * w + (columns - 1) * 44 + 52 <= width)
    return size ? wide(width, size, linked, alone, links, depth, columns) : tall(width, [...order.filter(id => linked.includes(id)), ...alone], links)
  }

  function wide(width, w, linked, alone, links, depth, columns) {
    const pad = 26, h = 66, gap = linked.length > 6 ? 16 : 30, pass = 10
    const lanes = Array.from({length: columns}, () => [])
    for (const id of linked) lanes[depth.get(id)].push({id, size: h})
    // A link that skips a column passes through a slot of its own, so it never crosses a board.
    const chains = links.map((item, i) => {
      if (item.back) return null
      const chain = [item.from]
      for (let k = depth.get(item.from) + 1; k < depth.get(item.to); k++) {
        lanes[k].splice(Math.floor(lanes[k].length / 2), 0, {id: i + '/' + k, size: pass})
        chain.push(i + '/' + k)
      }
      return [...chain, item.to]
    })
    const tallness = lane => lane.reduce((sum, item) => sum + item.size + gap, -gap)
    const high = Math.max(0, ...lanes.map(tallness)), step = columns > 1 ? (width - 2 * pad - w) / (columns - 1) : 0, at = new Map()
    lanes.forEach((lane, k) => {
      let y = pad + (high - tallness(lane)) / 2
      for (const item of lane) { at.set(item.id, {x: pad + k * step, y: y + item.size / 2, k}); y += item.size + gap }
    })
    const backs = links.filter(item => item.back)
    const below = backs.length ? 14 + backs.length * 10 : 0
    const perRow = Math.max(1, Math.floor((width - 2 * pad + 20) / (w + 20))), first = linked.length ? pad + high + below + gap : pad
    alone.forEach((id, i) => at.set(id, {x: pad + (i % perRow) * (w + 20), y: first + h / 2 + Math.floor(i / perRow) * (h + 20), k: 0}))
    const senders = [...new Set(links.map(item => item.from))]
    const wires = links.map((item, i) => {
      const a = at.get(item.from), b = at.get(item.to), peers = senders.filter(id => at.get(id).k === a.k), slot = peers.indexOf(item.from) - (peers.length - 1) / 2
      const points = [[a.x + w + 4, a.y]]
      if (item.back) {
        const y = pad + high + 14 + backs.indexOf(item) * 10
        points.push([a.x + w + 16, a.y], [a.x + w + 16, y], [b.x - 16, y], [b.x - 16, b.y])
      } else {
        let y = a.y
        for (const id of chains[i].slice(1)) {
          const next = at.get(id), x = next.x - (step - w) / 2 + slot * 5
          if (Math.abs(next.y - y) > 1) points.push([x, y], [x, next.y])
          y = next.y
        }
      }
      points.push([b.x - 6, b.y])
      return {points, tone: a.k % tones.length, back: item.back}
    })
    const height = alone.length ? first + Math.ceil(alone.length / perRow) * (h + 20) - 20 + pad : pad + high + below + pad
    return {height, w, h, at, wires}
  }

  // On a narrow page the boards stand under each other, with the links in a margin to the right.
  function tall(width, order, links) {
    const pad = 14, h = 58, gap = 16, senders = order.filter(id => links.some(item => item.from === id))
    const margin = senders.length ? 20 + senders.length * 9 : 0, w = width - 2 * pad - margin, at = new Map()
    order.forEach((id, i) => at.set(id, {x: pad, y: pad + h / 2 + i * (h + gap), k: i}))
    const wires = links.map(item => {
      const a = at.get(item.from), b = at.get(item.to), x = pad + w + 16 + senders.indexOf(item.from) * 9
      return {points: [[pad + w + 4, a.y - 7], [x, a.y - 7], [x, b.y + 7], [pad + w + 6, b.y + 7]], tone: a.k % tones.length, back: b.k < a.k}
    })
    return {height: 2 * pad + order.length * (h + gap) - gap, w, h, at, wires, narrow: true}
  }

  function rounded(points) {
    let d = 'M' + points[0].join(' ')
    for (let i = 1; i < points.length - 1; i++) {
      const [x, y] = points[i], [px, py] = points[i - 1], [nx, ny] = points[i + 1]
      const r = Math.min(8, (Math.abs(x - px) + Math.abs(y - py)) / 2, (Math.abs(nx - x) + Math.abs(ny - y)) / 2)
      d += ' L' + (x + Math.sign(px - x) * r) + ' ' + (y + Math.sign(py - y) * r) + ' Q' + x + ' ' + y + ' ' + (x + Math.sign(nx - x) * r) + ' ' + (y + Math.sign(ny - y) * r)
    }
    return d + ' L' + points.at(-1).join(' ')
  }

  function drawMap() {
    const host = $('monitor-body').querySelector('[data-map]')
    if (!host?.clientWidth) return
    const {height, w, h, at, wires, narrow} = plan(host.clientWidth)
    const wire = ({points, tone, back}) => {
      const d = rounded(points), length = points.slice(1).reduce((sum, p, i) => sum + Math.hypot(p[0] - points[i][0], p[1] - points[i][1]), 0)
      return `<path class="wp-wire${back ? ' back' : ''}" style="stroke:${tones[tone]}" d="${d}" marker-end="url(#wp-arrow-${tone})"/><circle r="3.5" fill="${tones[tone]}"><animateMotion path="${d}" dur="${Math.max(1.6, length / 110).toFixed(1)}s" repeatCount="indefinite"/></circle>`
    }
    const focused = host.contains(document.activeElement) && document.activeElement.getAttribute('href')
    host.style.height = height + 'px'
    host.classList.toggle('narrow', !!narrow)
    // An arrowhead for each tone: WebKit cannot take the colour from the line.
    host.innerHTML = `<svg aria-hidden="true"><defs>${tones.map((tone, i) => `<marker id="wp-arrow-${i}" viewBox="0 0 8 8" refX="7" refY="4" markerWidth="5" markerHeight="5" orient="auto"><path d="M1 1 L7 4 L1 7" fill="none" stroke="${tone}" stroke-width="1.5"/></marker>`).join('')}</defs>${wires.map(wire).join('')}</svg>`
      + boards.map(board => {
        const p = at.get(board.workspaceId), n = steps(board), to = boards.filter(other => other !== board && board.handoffs?.includes(other.workspaceId)).map(other => other.workspaceName)
        return `<a class="wp-node" href="${link('board', board.workspaceId)}" style="--tone:${tones[p.k % tones.length]};left:${p.x}px;top:${p.y - h / 2}px;width:${w}px;height:${h}px" ${to.length ? 'aria-label="' + esc(board.workspaceName + ', hands over to ' + to.join(', ')) + '"' : ''}><strong>${esc(board.workspaceName)}</strong><small>${n} ${n === 1 ? 'step' : 'steps'}</small></a>`
      }).join('')
      + (wires.length ? '<button type="button" class="wp-pause"></button>' : '')
    const svg = host.querySelector('svg'), button = host.querySelector('.wp-pause')
    const motion = () => {
      const still = paused ?? reducedMotion()
      if (still) svg.pauseAnimations(); else svg.unpauseAnimations()
      if (!button) return
      button.innerHTML = actionIcon(still ? 'resume' : 'pause')
      button.title = still ? 'Play animation' : 'Pause animation'
      button.setAttribute('aria-label', button.title)
    }
    motion()
    if (button) button.onclick = () => { paused = !(paused ?? reducedMotion()); motion() }
    if (focused) host.querySelector('[href="' + CSS.escape(focused) + '"]')?.focus({preventScroll: true})
  }

  function show(host, workspaceInfo, force) {
    ws = workspaceInfo
    boards = data.repos.filter(board => board.teamId === ws.id)
    const before = pick, returning = !!host.querySelector('.wp'), item = choose(new URLSearchParams(location.hash.split('?')[1]))
    if (!host.querySelector('.wp')) {
      setHtml(host, '<div class="wp" data-workspace="' + esc(ws.id) + '"><nav class="wp-list" aria-label="Workspace, boards and repositories"></nav><div class="wp-main"><a class="wp-back" href="#view-workspaces"></a><div data-main></div></div></div>')
      // Read the files again, but keep what is not saved yet.
      for (const [identity, file] of files) if (!file.saving && !unsaved(file)) files.delete(identity)
      host.querySelector('.wp').addEventListener('click', event => { fromList = !!event.target.closest('.wp-list a') })
      resized?.disconnect()
      let width = 0
      resized = new ResizeObserver(([entry]) => { if (entry.contentRect.width !== width) { width = entry.contentRect.width; drawMap() } })
      resized.observe(host)
    }
    const frame = host.querySelector('.wp'), side = frame.querySelector('.wp-list'), main = frame.querySelector('[data-main]')
    if (force) { shown.delete(side); if (pick.kind !== 'repo') shown.delete(main) }
    const moved = before.kind !== pick.kind || before.id !== pick.id
    setHtml(side, list())
    for (const entry of side.querySelectorAll('[data-pick]')) {
      if (entry.dataset.pick === pick.kind + ':' + (pick.id || '')) entry.setAttribute('aria-current', 'page')
      else entry.removeAttribute('aria-current')
    }
    frame.classList.toggle('reading', !!pick.kind)
    setHtml(frame.querySelector('.wp-back'), actionIcon('left') + ' ' + esc(ws.name))
    const drawn = !item ? '<p class="wp-note">Loading…</p>' : pick.kind === 'board' ? board(item) : pick.kind === 'repo' ? repository(item) : workspace()
    const redraw = shown.get(main) !== drawn
    setHtml(main, drawn)
    if (redraw && pick.kind === 'repo') {
      const file = files.get(pick.id)
      if (file?.loading || file?.draft !== undefined) drawFile(pick.id)
      else openFile(pick.id)
    }
    if (!pick.kind) {
      // Board data can arrive during an Edit workspace click. Keep the workspace's own controls attached then.
      const place = main.querySelector('[data-boards]'), map = JSON.stringify(boards.map(b => [b.workspaceId, b.workspaceName, b.handoffs, steps(b)]))
      setHtml(place, boards.length ? '<h3>How jobs move</h3><div class="wp-map" data-map></div>'
        : loaded ? '<p class="wp-note">No board yet. Add one to start jobs in this workspace.</p>' : '')
      if (redraw || map !== mapped) drawMap()
      mapped = map
    }
    // Stay in the list when it was used. A link in the other part is gone now, so continue from the new heading.
    if (moved && returning) {
      const entry = fromList && side.querySelector('[aria-current]')
      ;(entry?.offsetParent ? entry : main.querySelector('h2'))?.focus({preventScroll: !!entry?.offsetParent})
      fromList = false
    }
    return {side, main}
  }

  return {show}
})()
