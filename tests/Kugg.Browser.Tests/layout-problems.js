// Measure the dashboard in the browser. BrowserLayout reports any returned violations.
(() => {
  const boxes = '.job-row, .card, .repo-select, .btn, .composer, .jobs-filter button, .metric, .panel, .seg button, .d-tab, .monitor-heading, .rp-entry, .rp-row, .card-fields'
  // The folded part of a closed <details> keeps its boxes but is not drawn: checkVisibility() leaves it out.
  const visible = el => { const r = el.getBoundingClientRect(); return r.width > 0 && r.height > 0 && el.checkVisibility({visibilityProperty: true}) }
  const name = el => el.tagName.toLowerCase() + (el.id ? '#' + el.id : '') + (typeof el.className === 'string' && el.className.trim() ? '.' + el.className.trim().split(/\s+/).join('.') : '')
  const problems = []
  const game = document.querySelector('#star-shift[open]')
  if (game) {
    // While the player chooses, the covers stand where the playfield will be.
    const field = game.querySelector(game.dataset.mode === 'choose' ? '.star-covers' : '.star-field canvas').getBoundingClientRect()
    if (field.width < game.clientWidth * .5 || field.height < game.clientHeight * .42)
      problems.push('Game field is squeezed by jobs or controls')
    for (const part of game.querySelectorAll('.star-panel, .star-stats, .star-bar')) {
      const box = part.getBoundingClientRect()
      if (part.scrollWidth > part.clientWidth + 1 || Math.min(box.right, field.right) > Math.max(box.left, field.left) + 1 &&
          Math.min(box.bottom, field.bottom) > Math.max(box.top, field.top) + 1)
        problems.push('Game controls or jobs overflow or cover the playfield')
    }
    if (game.scrollWidth > game.clientWidth + 1 || game.scrollHeight > game.clientHeight + 1)
      problems.push('Game dialog scrolls')
  }
  for (const diagram of document.querySelectorAll('.diagram svg')) {
    if (!visible(diagram) || !diagram.viewBox.baseVal.width) continue
    if (diagram.getBoundingClientRect().width / diagram.viewBox.baseVal.width < .95)
      problems.push('Documentation diagram text is scaled down; scroll the diagram instead')
  }
  for (const row of document.querySelectorAll('.job-row:not(.sk-row)')) {
    if (!visible(row)) continue
    // The heading above the row names its status. A chip appears when the row's state says something else.
    const chip = row.querySelector('.jr-status .c-state'), heading = row.closest('.job-group')?.querySelector('.job-group-head')
    if (chip ? !visible(chip) || !chip.textContent.trim() || !parseFloat(getComputedStyle(chip).borderTopWidth)
        || !chip.querySelector('i')?.getBoundingClientRect().width || chip.scrollWidth > chip.clientWidth + 1
      : !heading || !visible(heading) || !heading.textContent.trim())
      problems.push('Job status needs a visible heading, or an outlined chip with a dot and its full label')
  }
  const rgb = s => {
    const m = /^rgba?\(\s*([\d.]+)[,\s]+([\d.]+)[,\s]+([\d.]+)(?:[\s,/]+([\d.]+))?/.exec(s || '')
    if (m) return [+m[1], +m[2], +m[3], m[4] === undefined ? 1 : +m[4]]
    const c = /^color\(srgb\s+([\d.]+)\s+([\d.]+)\s+([\d.]+)(?:\s*\/\s*([\d.]+))?\)/.exec(s || '')
    return c ? [+c[1] * 255, +c[2] * 255, +c[3] * 255, c[4] === undefined ? 1 : +c[4]] : null
  }
  const lum = ([r, g, b]) => [r, g, b].map(v => { v /= 255; return v <= .03928 ? v / 12.92 : Math.pow((v + .055) / 1.055, 2.4) }).reduce((a, v, i) => a + v * [.2126, .7152, .0722][i], 0)
  const over = (fg, bg) => [0, 1, 2].map(i => fg[i] * fg[3] + bg[i] * (1 - fg[3]))
  for (const card of document.querySelectorAll('.lane-body .card')) {
    if (!visible(card)) continue
    const title = card.querySelector('.open-btn')
    if (card.scrollWidth > card.clientWidth + 1 || (title && title.scrollWidth > title.clientWidth + 1))
      problems.push('Board card content overflows horizontally: ' + card.dataset.job)
    const badge = card.querySelector('.c-type')
    if (badge && visible(badge)) {
      const fg = rgb(getComputedStyle(badge).color), bg = rgb(getComputedStyle(badge).backgroundColor), surface = rgb(getComputedStyle(card).backgroundColor)
      if (fg && bg && surface) {
        const l1 = lum(fg), l2 = lum(over(bg, surface)), ratio = (Math.max(l1, l2) + .05) / (Math.min(l1, l2) + .05)
        if (ratio < 2.4) problems.push('Card type badge has low contrast (' + ratio.toFixed(2) + ':1): ' + card.dataset.job)
      }
    }
  }
  for (const body of document.querySelectorAll('#board .lane-body')) {
    const card = body.lastElementChild
    if (!card?.matches('.card') || !visible(card) || body.scrollHeight > body.clientHeight + 1) continue
    const box = body.getBoundingClientRect(), last = card.getBoundingClientRect()
    if (box.bottom - last.bottom < 20)
      problems.push('The lane clips the shadow below its last card')
  }
  for (const roster of document.querySelectorAll('.signal-roster, .signal-alerts')) {
    if (!visible(roster)) continue
    for (const card of roster.children) {
      if(card.scrollWidth>card.clientWidth+1 || card.getBoundingClientRect().right>roster.getBoundingClientRect().right+1)
        problems.push('Signal card overflows its roster')
    }
    if(roster.clientWidth>600 && roster.children.length>1) {
      const [a,b]=roster.children
      if(a.offsetTop!==b.offsetTop || Math.abs(a.offsetWidth-b.offsetWidth)>2)
        problems.push('Signal cards do not share the available row')
    }
  }
  const graph = document.querySelector('.signal-stage')
  if(graph && visible(graph)) {
    const key=document.querySelector('.signal-key')
    if(!key || !['Board','Column','Step','Agent','File','Other'].every(label=>[...key.children].some(el=>el.textContent===label && visible(el) && el.querySelector('i')?.getBoundingClientRect().width>=8))
      || key.getBoundingClientRect().bottom>graph.getBoundingClientRect().top+1 || key.scrollWidth>key.clientWidth+1)
      problems.push('Node colours and labels must be visible together above the map')
    const doc=graph.parentElement, css=getComputedStyle(doc)
    const available=doc.clientWidth-parseFloat(css.paddingLeft)-parseFloat(css.paddingRight)
    if(Math.abs(graph.getBoundingClientRect().width-available)>2 || graph.clientHeight<innerHeight*.63)problems.push('Signal network does not fill the viewport')
    const selection=doc.querySelector('.signal-selection')
    if(visible(selection)){
      for(const ref of selection.querySelectorAll('.signal-refs button')){
        const style=getComputedStyle(ref)
        if(parseFloat(style.borderTopWidth)>0 || parseFloat(style.paddingLeft)>0)problems.push('Reference names should fit inline with the arrow')
      }
      const box=selection.getBoundingClientRect(),camera=doc.querySelector('.signal-camera').getBoundingClientRect()
      if(selection.scrollWidth>selection.clientWidth+1)problems.push('Selected references overflow their card')
      if(box.right>camera.left && box.bottom>camera.top && box.left<camera.right && box.top<camera.bottom)problems.push('Selected references cover the zoom controls')
      if(innerWidth<=390 && box.width<available-24)problems.push('Selected references are squeezed beside the zoom controls')
    }
  }
  for (const card of document.querySelectorAll('#be-cards .card')) {
    if (visible(card) && card.scrollWidth > card.clientWidth + 1) problems.push('a card type overflows its button')
  }
  for (const field of document.querySelectorAll('.card-fields h4')) {
    if (visible(field) && field.scrollWidth > field.clientWidth + 1) problems.push('a card field label overflows its heading')
  }
  for (const box of document.querySelectorAll(boxes)) {
    if (!visible(box)) continue
    const outer = box.getBoundingClientRect()
    for (const el of box.querySelectorAll('*')) {
      if (el.parentElement.closest(boxes) !== box || !visible(el)) continue
      // An open list lies over the page. It is measured against the window instead of the box that opens it.
      const popup = el.closest('.repo-list')
      if (popup && box.contains(popup)) {
        const r = el.getBoundingClientRect(), edge = popup.getBoundingClientRect()
        if (edge.left < 0 || edge.right > innerWidth + 1 || r.right > edge.right + 1 || r.left < edge.left - 1) problems.push(name(el) + ' does not fit the open list or the window')
        continue
      }
      let clipped = false
      for (let a = el.parentElement; a && a !== box; a = a.parentElement) { const s = getComputedStyle(a); if (s.overflowX !== 'visible' || s.overflowY !== 'visible') { clipped = true; break } }
      if (clipped) continue
      const r = el.getBoundingClientRect()
      if (r.right > outer.right + 1 || r.left < outer.left - 1 || r.bottom > outer.bottom + 1 || r.top < outer.top - 1)
        problems.push(name(el) + ' "' + (el.textContent || '').trim().replace(/\s+/g, ' ').slice(0, 40) + '" sticks out of ' + name(box))
    }
  }
  for (const select of document.querySelectorAll('.repo-select select')) {
    if (!visible(select)) continue
    const gap = select.closest('.repo-select').getBoundingClientRect().right - select.getBoundingClientRect().right
    if (gap > 16) problems.push(name(select) + ' ends ' + Math.round(gap) + 'px before the end of its box, so its arrow sits in the middle')
  }
  // A tab strip scrolls on a phone; a tab that shrinks instead breaks its label over several lines.
  for (const tab of document.querySelectorAll('.d-tab')) {
    if (!visible(tab)) continue
    const texts = document.createTreeWalker(tab, NodeFilter.SHOW_TEXT)
    for (let text; (text = texts.nextNode());) {
      if (!text.textContent.trim()) continue
      const range = document.createRange()
      range.selectNodeContents(text)
      if (new Set([...range.getClientRects()].map(r => Math.round(r.top))).size > 1) problems.push(name(tab) + ' "' + tab.textContent.trim().replace(/\s+/g, ' ') + '" breaks over several lines')
    }
  }
  // The board editor's board and its panel never cover each other: on a narrow window the panel goes under the board.
  const boardList = document.querySelector('.be-board-list')
  if (boardList && visible(boardList) && innerWidth > 750) {
    const list = boardList.getBoundingClientRect(), main = document.querySelector('.be-main').getBoundingClientRect()
    if (list.right > main.left + 1 || Math.abs(list.bottom - main.bottom) > 1)
      problems.push('Board list must fit beside the editor')
  }
  const editorBoard = document.querySelector('.be-board'), editorPanel = document.querySelector('.be-inspector')
  if (editorBoard && editorPanel && visible(editorBoard) && visible(editorPanel)) {
    const a = editorBoard.getBoundingClientRect(), b = editorPanel.getBoundingClientRect()
    const across = Math.min(a.right, b.right) - Math.max(a.left, b.left), down = Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top)
    if (across > 4 && down > 4) problems.push('the panel of the board editor covers ' + Math.round(down) + 'px of its board')
  }
  for (const list of document.querySelectorAll('.a-list, .tl')) {
    if (visible(list) && list.scrollWidth > list.clientWidth + 1)
      problems.push(name(list) + ' scrolls sideways: ' + list.scrollWidth + 'px wide in ' + list.clientWidth + 'px')
  }
  if (document.documentElement.scrollWidth > innerWidth + 1) problems.push('the page scrolls sideways: ' + document.documentElement.scrollWidth + 'px wide in a ' + innerWidth + 'px window')
  return [...new Set(problems)].slice(0, 8)
})()
