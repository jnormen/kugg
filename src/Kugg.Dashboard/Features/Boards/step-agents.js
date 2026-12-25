'use strict'

// The agent form edits a copy. Only Save or confirmed removal mutates the board draft.
const StepAgents = (() => {
  let draft, origin, parent
  const active = () => !!draft
  function reset() { draft = origin = parent = null }
  function editing(step) {
    if (parent !== step || (origin && !step?.agents.includes(origin))) reset()
    return active()
  }

  const nameOf = agent => agent.name || skillDetail(agent)?.title || memberId(agent)
  const harnesses = () => editor.harnesses || []
  const harness = id => harnesses().find(h => h.id === id)
  const pin = target => target.harness === 'inherit' ? '' : target.harness || ''
  const model = target => {
    const value = target.models?.[0]
    return !value || value === 'inherit' ? '' : /^(automatic|auto)$/i.test(value) ? 'automatic' : value
  }
  const efforts = [['','Inherit'],['low','Low'],['medium','Medium'],['high','High'],['max','Max']]
  const offered = id => [...new Set((id ? [harness(id)] : harnesses()).flatMap(h => h?.models || []))]
    .filter(m => !/^(automatic|auto|inherit)$/i.test(m))
  const icon = key => configuredIcon(key)
  const mark = key => `<span class="mark">${icon(key)}</span>`
  const chevron = direction => `<svg class="i" aria-hidden="true" viewBox="0 0 24 24"><path d="${direction === 'right' ? 'm9 6 6 6-6 6' : 'm6 9 6 6 6-6'}"/></svg>`
  const select = (key, label, value, options, missing = value) => {
    const found = options.some(([id]) => id === value)
    const stale = found ? '' : `<option selected disabled value="${esc(value)}">${esc(missing)}</option>`
    return `<label>${label}<select aria-label="${label}" data-choice="${key}">${optionMarkup(options,value)}${stale}</select></label>`
  }

  function defaults(step, target) {
    const isStep = step === target, id = pin(target) || pin(step)
    const choices = offered(id), selected = model(target)
    const first = isStep ? 'job' : 'step'
    const inherited = selected || (!isStep && model(step))
    const missing = id && !harness(id)
    const unavailable = choices.length && inherited && inherited !== 'automatic' &&
      !choices.some(m => m.toLowerCase() === inherited.toLowerCase())
    const hint = missing ? 'This harness is unavailable. The job’s harness will run with Automatic.'
      : unavailable ? 'This model is unavailable. The harness will choose a model.'
      : selected === 'automatic' && isStep && !id ? 'Uses the job’s harness. Automatic lets the harness choose the model.'
      : selected === 'automatic' ? 'The harness chooses the model.'
      : !isStep && !id && !selected && inherited === 'automatic' ? 'Uses the job’s harness and Automatic from the step.'
      : !selected && !pin(target) ? `Inherit uses the ${first}’s harness and model.`
      : !selected ? 'Uses the inherited model if available, otherwise Automatic.'
      : isStep ? 'Agents inherit these settings unless they choose their own.' : 'These settings apply only to this agent.'
    return `<h3>${isStep ? 'Step defaults' : 'Harness, model and reasoning'}${handbookHelp('stepHarness')}</h3>
      <div class="grid">
        ${select('harness','Harness',pin(target),[['','Inherit'],...harnesses().map(h => [h.id,h.label])],pin(target)+' (not set up in Harnesses)')}
        ${select('model','Model',selected,[['','Inherit'],['automatic','Automatic'],...choices.map(m => [m,m])])}
        ${select('effort','Reasoning',target.effort || '',efforts)}
      </div>
      <p class="hint">${esc(hint)}</p>`
  }

  const catalog = () => editor.choices.skillDetails || []
  const skillName = id => skillDetail({skill:id})?.title || id
  function skills(step, target) {
    const shared = step === target
    return `<div class="line"><h3>${shared ? 'Shared skills' : 'Supporting skills'}${handbookHelp('skills')}</h3>
      <p>${shared ? 'Available to every agent in this step.' : 'Available only to this agent.'}</p>
      ${(target.skills || []).map((id,i) => `<div class="flex skillrow">${actionIcon('details')}
        <a class="be-skill-link" aria-label="Open skill ${esc(id)}" title="${esc(id)}" href="#view-skills?${esc(new URLSearchParams({board:editor.board.split('/')[1],skill:id,step:step.id}).toString())}">${esc(skillName(id))}</a>
        <button type="button" class="square" data-unassign="${i}" aria-label="Remove ${esc(skillName(id))}">${actionIcon('close')}</button></div>`).join('')}
      <button type="button" class="btn addskill" data-do="pick">${buttonLabel('plus','Add skill')}</button>
      <div class="pick" hidden><div class="flex"><input type="search" aria-label="Search skills" placeholder="Search skills">
        <button type="button" class="btn" data-do="close">${buttonLabel('close','Close')}</button></div><div class="results"></div></div></div>`
  }

  function overview(step) {
    const rows = step.agents.map((agent,i) => {
      const h = pin(agent), m = model(agent)
      const level = efforts.find(([key]) => key === agent.effort)?.[1]
      const label = !h && !m ? (level ? 'Step defaults' : 'Uses step defaults') :
        (harness(h)?.label || h || 'Inherit') + ' · ' + (m === 'automatic' ? 'Automatic' : m || 'Inherit')
      return `<button type="button" class="agentrow" data-edit="${i}">${mark(memberIcon(agent))}
        <span><strong>${esc(nameOf(agent))}</strong><small>${esc(level ? label + ' · ' + level + ' reasoning' : label)}</small></span>${chevron('right')}</button>`
    })
    return `<section class="be-agents">${defaults(step,step)}${skills(step,step)}
      <div class="line"><div class="title"><h3>Agents ${handbookHelp('stepAgents')}</h3>
        <button type="button" class="btn primary" data-do="add">${buttonLabel('plus','Add agent')}</button></div>
        <label class="run"><input type="checkbox" data-choice="parallel" ${step.execution === 'parallel' ? 'checked' : ''}>Run in parallel</label>
        ${rows.join('')}</div></section>`
  }

  function form(step) {
    const label = origin ? 'Edit agent' : 'Add agent'
    const ico = draft.icon || skillDetail(draft)?.icon || (origin ? 'reviewer' : 'bot')
    const list = ['bot','code','security','test','observability','health','ui','ux','review','diff','spec','build']
    const options = catalog().filter(s => !step.skills?.includes(s.id) && !draft.skills.includes(s.id))
      .map(s => [s.id,s.title || s.id])
    if (draft.skill && !options.some(([id]) => id === draft.skill))
      options.push([draft.skill,skillDetail(draft)?.title || draft.skill])
    return `<section class="be-agents">
      <button type="button" class="back" data-do="cancel">${actionIcon('left')}${esc(step.name)}</button>
      <h2>${label}</h2>
      <div class="grid name"><div class="icon-field">Icon<button type="button" class="field" data-do="icons" data-icon="${esc(ico)}" aria-label="Choose icon" aria-expanded="false">${icon(ico)}${chevron('down')}</button></div>
        <label>Agent name<input data-name placeholder="${esc(skillDetail(draft)?.title || 'Agent name')}" value="${esc(draft.name || '')}"></label></div>
      <div class="iconlist" hidden>${[...new Set([...list,...Object.keys(ICON)])].map(k =>
        `<button type="button" aria-label="${esc(k)}" data-icon-value="${k}" aria-pressed="${ico === k}">${icon(k)}</button>`).join('')}
        <button type="button" data-icon-value="" aria-label="Use default icon">${actionIcon('retry')}</button></div>
      ${select('skill','Primary skill',draft.skill || '',[['','Choose a skill'],...options])}
      <div class="line">${defaults(step,draft)}</div>${skills(step,draft)}
      ${step.skills?.length ? `<p class="sub">Shared by ${esc(step.name)} · ${step.skills.map(id=>esc(skillName(id))).join(', ')}</p>` : ''}
      <div class="controls">
        ${origin ? `<button type="button" class="btn danger" data-do="remove">${buttonLabel('trash','Remove agent')}</button>` : ''}
        <button type="button" class="btn" data-do="cancel">${buttonLabel('close','Cancel')}</button>
        <button type="button" class="btn primary" data-do="save">${origin ? buttonLabel('save','Save changes') : buttonLabel('plus','Add agent')}</button>
      </div></section>`
  }

  function updateWriter(step, oldId, newId) {
    if (oldId === newId) return
    for (const type of Object.values(editor.model.cardTypes || {}))
      for (const f of type.fields) if (f.fillAt === step.id && f.writer === oldId) {
        f.writer = newId
        if (!newId) f.fillAt = null
      }
  }

  function bind(host, step) {
    const panel = host.querySelector('.be-agents')
    if (!panel) return
    const target = draft || step
    // A runner can publish its model list after the board has opened. Refresh only
    // the two selects so text entry and skill searches keep their focus.
    async function refresh() {
      if (!panel.isConnected) return
      const available = await FactoryHarnesses.list()
      if (!panel.isConnected) return
      if (available && JSON.stringify(available) !== JSON.stringify(harnesses())) {
        editor.harnesses = available
        const update = document.createElement('template')
        update.innerHTML = defaults(step, target)
        for (const selector of ['[data-choice=harness]', '[data-choice=model]', '.hint'])
          panel.querySelector(selector).innerHTML = update.content.querySelector(selector).innerHTML
      }
      if (!available || available.some(h => h.models.length <= 1)) setTimeout(refresh, 3000)
    }
    refresh()
    const find = selector => panel.querySelector(selector)
    const search = find('input[type=search]')
    const redraw = (focus, save = !draft) => {
      if (save) changed({inspector:true})
      else drawInspector()
      if (focus) host.querySelector('.be-agents ' + focus)?.focus({preventScroll:true})
    }
    function open(agent) {
      parent = step
      origin = agent
      draft = agent ? structuredClone(agent) : {id:'', instructions:'', skills:[], models:[]}
      redraw(agent ? '.back' : '[data-name]')
      showEditorStatus()
      $('be-inspector').scrollTop = 0
      if (innerWidth <= 1100) host.scrollIntoView({block:'start'})
    }
    function finish(action) {
      const index = step.agents.indexOf(origin)
      if (action !== 'cancel') {
        if (origin) updateWriter(step, memberId(origin), action === 'remove' ? null : memberId(draft))
        if (action === 'remove') step.agents.splice(index,1)
        else if (origin) step.agents[index] = draft
        else step.agents.push(draft)
      }
      reset()
      redraw(index < 0 || action === 'remove' ? '[data-do=add]' : `[data-edit="${index}"]`, action !== 'cancel')
      showEditorStatus()
    }
    function check() {
      if (draft && find('[data-do=save]')) find('[data-do=save]').disabled = !origin && (!draft.name || !draft.skill)
    }
    check()
    if (draft) find('[data-name]').oninput = e => {
      draft.name = orNull(e.target.value.trim())
      check()
    }
    function availableSkills() {
      const taken = new Set(step.skills || [])
      for (const agent of draft ? [draft] : step.agents) {
        taken.add(skillDetail(agent)?.id || agent.skill)
        for (const id of agent.skills) taken.add(skillDetail({skill:id})?.id || id)
      }
      return catalog().filter(s => !taken.has(s.id))
    }
    search.oninput = () => {
      const q = search.value.trim().toLowerCase()
      const matches = availableSkills().filter(s => (s.id+' '+s.title).toLowerCase().includes(q))
      find('.results').innerHTML = matches.map(s =>
        `<button type="button" class="opt" data-assign="${esc(s.id)}">${actionIcon('details')}<span>${esc(s.title || s.id)}<small>${esc(s.id)}</small></span>${actionIcon('plus')}</button>`
      ).join('') || '<p role="status">No matching skills.</p>'
    }
    function picker(show) {
      find('.pick').hidden = !show
      find('.addskill').hidden = show
      if (show) { search.value = ''; search.oninput(); search.focus() }
      else find('.addskill').focus()
    }
    panel.onkeydown = e => {
      if (e.key !== 'Escape') return
      if (!find('.pick').hidden) picker(false)
      else if (draft) redraw('.back')
      else return
      e.stopPropagation()
      e.preventDefault()
    }
    panel.onchange = e => {
      const {value, dataset:{choice}} = e.target
      if (!choice) return
      if (choice === 'parallel') step.execution = e.target.checked ? 'parallel' : 'sequential'
      if (choice === 'skill') draft.skill = orNull(value)
      if (choice === 'effort') target.effort = orNull(value)
      if (choice === 'model') {
        const fallbacks = (target.models || []).slice(1).filter(id => id !== value)
        target.models = !value ? [] : value === 'automatic' ? [value] : [value, ...fallbacks]
      }
      if (choice === 'harness') {
        target.harness = orNull(value)
        const list = offered(value || pin(step))
        if (list.length && target.models.length === 1 && model(target) && model(target) !== 'automatic' &&
          !list.some(m => m.toLowerCase() === model(target).toLowerCase())) target.models = ['automatic']
      }
      redraw(`[data-choice="${choice}"]`)
    }
    panel.onclick = e => {
      const button = e.target.closest('button')
      if (!button) return
      e.stopPropagation()
      const {edit, iconValue, assign, unassign, do:action} = button.dataset
      if (edit !== undefined) return open(step.agents[Number(edit)])
      if (iconValue !== undefined) {
        draft.icon = orNull(iconValue)
        return redraw('[data-do=icons]')
      }
      if (assign || unassign !== undefined) {
        if (assign) (target.skills ??= []).push(assign)
        else target.skills.splice(Number(unassign),1)
        return redraw('.addskill')
      }
      switch (action) {
        case 'pick': return picker(true)
        case 'close': return picker(false)
        case 'icons':
          find('.iconlist').hidden = !find('.iconlist').hidden
          button.setAttribute('aria-expanded', String(!find('.iconlist').hidden))
          return
        case 'add': return open(null)
        case 'cancel': return finish('cancel')
        case 'save': {
          const used = step.agents.filter(a => a !== origin).map(memberId)
          if (used.includes(memberId(draft))) draft.id = uniqueId(memberId(draft),used)
          return finish('save')
        }
        case 'remove':
          return confirmAction({title:'Remove agent?', icon:'trash', action:'Remove agent',
            html:`<p><b>${esc(nameOf(draft))}</b> will no longer run in ${esc(step.name)}. Its skills stay in the library.</p>`})
            .then(sure => { if (sure && panel.isConnected) finish('remove') })
      }
    }
  }

  return {overview, form, bind, editing, reset, active, nameOf, updateWriter}
})()
