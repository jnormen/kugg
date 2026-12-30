'use strict'

// Problems that came back in finished jobs, what could fix them, and whether an applied change helped.
const Improvements = (() => {
  let state = null, epoch = 0, timer
  const chosen = new Set(), opened = new Set()
  const active = () => state?.data?.run && !state.data.run.ended
  const redraw = () => { if (monitorView === 'insights' && insightsTab === 'improvements') renderMonitor(visible()) }
  const plural = (n, one, many = one + 's') => n + ' ' + (n === 1 ? one : many)
  const day = stamp => new Date(stamp).toLocaleDateString(undefined, {day: 'numeric', month: 'long'})
  const skillName = id => { const name = id.split('/').pop().replaceAll('-', ' '); return name[0].toUpperCase() + name.slice(1) }
  const button = (action, label, glyph, style = '', id = '') => '<button type="button" class="btn ' + style + '" data-improve="' + action + '"'
    + (id ? ' data-improve-id="' + esc(id) + '"' : '') + '>' + (glyph ? buttonLabel(glyph, label) : esc(label)) + '</button>'
  const PERIODS = [['last-7-days', 'The last 7 days'], ['last-14-days', 'The last 14 days'], ['last-30-days', 'The last 30 days'], ['', 'The last year']]

  function leave() { clearTimeout(timer); epoch++; state = null; chosen.clear(); opened.clear() }

  async function load() {
    clearTimeout(timer)
    const ticket = ++epoch, workspace = activeWorkspace
    let next
    try {
      const response = await fetch('/api/improvements?workspace=' + encodeURIComponent(workspace), {cache: 'no-store'})
      if (!response.ok) throw Error(await response.text() || 'Improvements could not be read.')
      next = {workspace, data: await response.json()}
    } catch (error) { next = {workspace, data: state?.data, error: error.message} }
    if (ticket !== epoch) return
    state = next
    const pending = new Set(state.data?.pending.map(item => item.id))
    for (const id of chosen) if (!pending.has(id)) chosen.delete(id)
    if (active()) timer = setTimeout(load, 2000)
    redraw()
  }

  async function send(action, ids) {
    const response = await fetch('/api/improvements/' + action, {method: 'POST',
      headers: {'Content-Type': 'application/json', 'X-Kugg-Dashboard': 'workspace'},
      body: JSON.stringify({workspace: activeWorkspace, ids, confirm: true})})
    if (!response.ok) throw Error(await response.text() || 'Request failed')
  }

  const change = item => '<div class="im-diff">' + item.edits.map(edit => '<div class="d"><b>Before</b><span>' + esc(edit.find) + '</span></div>'
    + '<div class="a"><b>After</b><span>' + esc(edit.replace) + '</span></div>').join('') + '</div>'
  const seen = item => 'Seen in ' + item.seen.length + ' of ' + plural(item.of, 'examined job') + ': ' + item.seen.map(job => '<button class="monitor-open-job" data-repo="' + esc(job.board)
    + '" data-job="' + esc(job.job) + '">#' + esc(job.number) + '</button>').join(', ')
  const PLACES = {repository: 'Belongs in AGENTS.md in the repository', kugg: 'Looks like a fault in Kugg', task: 'About how the job was described'}
  const COPY = {repository: 'Copy rule', kugg: 'Copy report'}

  function suggestion(item) {
    const edit = item.cause === 'instruction', open = opened.has(item.id)
    return '<div class="im-row">' + (edit ? '<input type="checkbox" data-improve-pick="' + esc(item.id) + '" aria-label="Select ' + esc(item.title) + '"' + (chosen.has(item.id) ? ' checked' : '') + '>' : '<span></span>')
      + '<div><h3>' + esc(item.title) + '</h3><p>' + esc(item.why) + '</p>' + (item.advice && !edit ? '<p>' + esc(item.advice) + '</p>' : '')
      + (item.weakens ? '<p class="im-warn">This takes away text about tests, security or review. Read the change before you apply it.</p>' : '')
      + '<small class="im-where">' + (edit ? 'Changes the skill <span title="' + esc(item.skill) + '">' + esc(skillName(item.skill)) + '</span>' : PLACES[item.cause]) + ' · ' + seen(item) + '</small></div>'
      + '<div class="im-end">' + (edit ? button('change', open ? 'Hide change' : 'See change', '', '', item.id)
        : (COPY[item.cause] ? button('copy', COPY[item.cause], 'copy', '', item.id) : '') + button('dismiss-one', 'Dismiss', 'close', '', item.id)) + '</div>'
      + (edit && open ? '<div class="im-body">' + change(item) + '</div>' : '') + '</div>'
  }

  const VERDICT = {better: ['Better', 'g'], worse: ['Worse', 'b'], same: ['No clear difference', ''], early: ['Too early to tell', '']}
  function effect(item) {
    const e = item.effect
    if (item.changed) return 'This text has been edited or removed in the skill since, so Kugg cannot tell whether the change helped.'
    if (e.verdict === 'early') return e.after < item.fewest ? e.after + ' of ' + item.fewest + ' similar jobs have finished since.' : 'There are too few earlier jobs to compare with.'
    return 'Problems in ' + e.troubleBefore + ' of ' + e.before + ' similar jobs before, ' + e.troubleAfter + ' of ' + e.after + ' after.'
      + (e.verdict === 'worse' ? ' Consider undoing it.' : e.verdict === 'same' && Math.min(e.before, e.after) >= 10 ? ' No proven benefit. Consider undoing it.' : '')
  }
  const verdict = item => item.changed ? ['Changed since', ''] : VERDICT[item.effect.verdict]
  const applied = item => '<div class="im-row"><span></span><div><h3>' + esc(item.title) + '</h3><p>' + esc(effect(item)) + '</p>'
    + '<small class="im-where">Changed the skill <span title="' + esc(item.skill) + '">' + esc(skillName(item.skill)) + '</span> · Applied ' + esc(day(item.decided)) + '</small></div>'
    + '<div class="im-end"><span class="im-res ' + verdict(item)[1] + '">' + verdict(item)[0] + '</span>' + (item.changed ? button('forget', 'Remove from list', 'close', '', item.id) : button('undo', 'Undo', 'rework', '', item.id)) + '</div></div>'

  function lastRun(run) {
    if (!run) return ''
    if (!run.ended) return '<p class="im-run" role="status"><span class="wk-ring" aria-hidden="true"></span>Looking through finished jobs. This can take a few minutes.</p>'
    const failed = run.status !== 'completed'
    return '<details class="im-run"' + (failed || !state.data.pending.length ? ' open' : '') + '><summary>' + (failed ? 'The last search did not finish' : 'Last looked ' + esc(day(run.ended))) + '</summary><p>' + esc(run.report || '') + '</p>'
      + '<p><a href="#view-agents">Set a schedule in Agents</a></p></details>'
  }

  function page() {
    if (DEMO_MODE) return '<p class="lane-empty">Open a local workspace to look for improvements.</p>'
    if (!activeWorkspace) return '<p class="lane-empty">Choose a workspace to look for improvements.</p>'
    if (state?.workspace !== activeWorkspace) {
      leave()
      state = {workspace: activeWorkspace}
      load()
    }
    const data = state.data
    let html = '<div class="im-top"><p>Problems that came back in several jobs, and what could fix them. Nothing changes until you apply it.</p>'
      + (data && !active() ? button('look', 'Look for improvements', 'search') : '') + '</div>'
      + (state.error ? '<p class="im-warn" role="alert">' + esc(state.error) + '</p>' : '')
    if (!data) return html + (state.error ? button('retry', 'Try again', 'retry') : '<p class="note" role="status">Loading…</p>')
    html += lastRun(data.run)
    if (data.pending.length) html += '<div class="im-list">' + data.pending.map(suggestion).join('')
      + (chosen.size ? '<div class="im-act"><span role="status">' + chosen.size + ' selected</span>' + button('dismiss', 'Dismiss', 'close') + button('apply', 'Apply selected', 'save', 'primary') + '</div>' : '') + '</div>'
    if (data.applied.length) html += '<h2 class="im-h">Applied</h2><div class="im-list">' + data.applied.map(applied).join('') + '</div>'
    return html
  }

  async function apply() {
    const items = state.data.pending.filter(item => chosen.has(item.id))
    const skills = [...new Set(items.map(item => item.skill))]
    const shared = skills.filter(id => items.filter(item => item.skill === id).length > 1)
    if (await confirmAction({title: 'Apply ' + plural(items.length, 'change') + '?', action: 'Apply', icon: 'save', tone: 'primary',
      html: '<ul>' + items.map(item => '<li>' + esc(item.title) + '</li>').join('') + '</ul><p>Kugg changes this workspace’s own copy of ' + skills.map(id => '<strong>' + esc(skillName(id)) + '</strong>').join(' and ')
        + '. New jobs on every board that uses it get the change. You can undo it here.</p>'
        + (shared.length ? '<p class="im-warn">Several changes touch ' + shared.map(id => esc(skillName(id))).join(' and ') + '. Read them together first.</p>' : '')
        + (items.some(item => item.weakens) ? '<p class="im-warn">A change takes away text about tests, security or review.</p>' : '')
        + (state.data.warning ? '<p class="im-warn">' + esc(state.data.warning) + '</p>' : ''),
      run: () => send('apply', items.map(item => item.id))})) await load()
  }

  async function dismiss(ids) {
    if (await confirmAction({title: 'Dismiss ' + plural(ids.length, 'suggestion') + '?', html: '<p>Kugg tells the next search not to suggest the same thing again.</p>', action: 'Dismiss', icon: 'close', tone: 'primary',
      run: () => send('dismiss', ids)})) await load()
  }

  async function undo(item) {
    if (await confirmAction({title: 'Undo this change?', html: '<p>New jobs use the earlier text in <strong>' + esc(skillName(item.skill)) + '</strong> again. Other changes to the skill stay.</p>' + change(item),
      action: 'Undo change', icon: 'rework', tone: 'primary', run: () => send('undo', [item.id])})) await load()
  }

  async function forget(item) {
    if (await confirmAction({title: 'Remove from the list?', html: '<p>The skill <strong>' + esc(skillName(item.skill)) + '</strong> stays as it is now.</p>', action: 'Remove from list', icon: 'close', tone: 'primary',
      run: () => send('forget', [item.id])})) await load()
  }

  const report = item => item.cause === 'repository' ? item.advice || item.title
    : item.title + '\n\n' + item.why + (item.advice ? '\n\n' + item.advice : '') + '\n\nSeen in ' + item.seen.map(job => '#' + job.number).join(', ')

  // The search is an ordinary agent, so its schedule, history and Stop are in Agents.
  async function look() {
    const agents = await FactoryAgents.get(false), id = 'find-improvements'
    const saved = agents.agents.find(agent => agent.id === id), before = saved?.spec
    if (saved?.error) throw Error(saved.error)
    const places = [...(agents.local ? agents.localClis.map(cli => ({execution: 'local', cli, name: 'this server'})) : []),
      ...(agents.personal || []).flatMap(machine => machine.clis.map(cli => ({execution: 'personal', cli, runner: machine.id, name: machine.name}))),
      ...(agents.teamClis || []).map(cli => ({execution: 'team', cli, name: 'a team runner'}))]
    if (!places.length) throw Error('No runner is online. Start one from Runners and try again.')
    const same = place => place.execution === before?.execution && place.cli === before.cli && (!before.runner || place.runner === before.runner)
    const first = Math.max(0, places.findIndex(same)), label = place => harnessName(place.cli) + ' on ' + place.name
    const period = before ? before.input || '' : 'last-30-days'
    if (await confirmAction({title: 'Look for improvements?', action: 'Look for improvements', icon: 'search', tone: 'primary',
      html: '<p>An agent reads finished jobs from every board in this workspace and suggests changes. You decide what to apply. The run costs money, like a step in a job.</p>'
        + '<label>Jobs that finished in<select name="period">' + PERIODS.map(([key, label]) => '<option value="' + key + '"' + (key === period ? ' selected' : '') + '>' + label + '</option>').join('') + '</select></label>'
        + (places.length > 1 ? '<label>Run with<select name="place">' + places.map((place, i) => '<option value="' + i + '"' + (i === first ? ' selected' : '') + '>' + esc(label(place)) + '</option>').join('') + '</select></label>' : '<p>It runs with ' + esc(label(places[0])) + '.</p>')
        + '<p class="metric-note">The model provider receives parts of job reports, your answers about the jobs and the text of the skills they used. These can contain sensitive information.</p>'
        + (before?.schedule?.enabled ? '<p class="metric-note">The schedule for this agent uses the same choices.</p>' : ''),
      run: async () => {
        const input = document.querySelector('dialog.confirm [name=period]').value
        const place = places[document.querySelector('dialog.confirm [name=place]')?.value ?? 0]
        const spec = {name: before?.name || 'Find improvements', execution: place.execution, cli: place.cli, model: before?.cli === place.cli ? before.model : 'automatic', task: 'improve'}
        if (place.runner) spec.runner = place.runner
        if (input) spec.input = input
        if (before?.schedule) spec.schedule = before.schedule
        const confirmed = {id, confirm: true, expectedRunner: place.runner}
        const {revision} = await FactoryAgents.post('save', {...confirmed, definition: {kind: 'Agent', id, spec}, markdown: '', revision: saved?.revision})
        await FactoryAgents.post('run', {...confirmed, revision})
      }})) await load()
  }

  document.addEventListener('change', event => {
    const pick = event.target.closest?.('[data-improve-pick]')
    if (!pick) return
    if (pick.checked) chosen.add(pick.dataset.improvePick); else chosen.delete(pick.dataset.improvePick)
    redraw()
  })
  document.addEventListener('click', event => {
    const b = event.target.closest('[data-improve]')
    if (!b || !state) return
    const id = b.dataset.improveId, item = [...state.data?.pending || [], ...state.data?.applied || []].find(entry => entry.id === id)
    const work = {look, apply, retry: load, dismiss: () => dismiss([...chosen]), 'dismiss-one': () => dismiss([id]), undo: () => undo(item), forget: () => forget(item), copy: () => copyToClipboard(report(item), b),
      change: () => { if (!opened.delete(id)) opened.add(id); redraw() }}[b.dataset.improve]
    once(b, async () => work()).catch(error => { state = {...state, error: error.message}; redraw() })
  })
  return {page, leave}
})()
