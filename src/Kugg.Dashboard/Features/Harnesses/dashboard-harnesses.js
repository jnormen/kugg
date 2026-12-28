'use strict'

// The agent CLIs this server works with, the same in every workspace: where each runs, how its latest
// run went and how to sign in. The shared catalog supplies model choices to New job and the editor.
const FactoryHarnesses = (() => {
  const VENDOR = {claude:'Anthropic', codex:'OpenAI', copilot:'GitHub'}
  const DEMO = {harnesses:[
    {id:'claude', label:'Claude Code', added:true, login:'claude auth login', models:['automatic','claude-fable-5-2','claude-opus-5-5','claude-sonnet-5-5','claude-haiku-5-5']},
    {id:'codex', label:'Codex', added:true, login:'codex login', models:['automatic','gpt-6.3-astra','gpt-6.2-astra','gpt-6.2-sol','gpt-6.1-sol'],
      usedBy:[{workspace:'Orders', board:'Delivery', step:'Review', member:'security'}]},
    {id:'copilot', label:'GitHub Copilot', added:false, login:'copilot login', models:['automatic','claude-sonnet-5.5','claude-opus-5.5','gpt-6.3-astra','gemini-4-neon']}]}
  const DEMO_RUNNERS = {runners:[{name:'This computer', online:true, clis:['claude','codex'], signedIn:{claude:true, codex:true}}]}
  let settings = null, status = null, failure = '', generation = 0

  // The added harnesses and their models, as New job offers them. Null when the server could not say.
  async function list() {
    // The first poll can arrive before a runner has finished listing its models.
    try {
      const loaded = DEMO_MODE ? settings ?? DEMO : await request('/api/harnesses')
      return loaded.harnesses.filter(h => h.added)
    } catch { return null }
  }

  async function request(url, body) {
    const response = await fetch(url, body ? {method:'POST', cache:'no-store',
      headers:{'Content-Type':'application/json','X-Kugg-Dashboard':'workspace'}, body:JSON.stringify(body)} : {cache:'no-store'})
    if (!response.ok) throw Error(await response.text() || 'Could not reach the server.')
    return response.json()
  }

  async function change(action, body) {
    if (DEMO_MODE) { settings = demoChange(action, body); return }
    settings = await request('/api/harnesses/' + action, body)
  }

  function demoChange(action, {harness}) {
    const next = structuredClone(settings)
    next.harnesses.find(x => x.id === harness).added = action === 'add'
    return next
  }

  const runs = id => allJobs().flatMap(e => e.job.steps || []).filter(s => s.tool === id)
    .sort((a, b) => Date.parse(b.started || 0) - Date.parse(a.started || 0))

  // Whether a job can start on this harness now, where it runs, and what to do when it cannot.
  function health(h) {
    const latest = runs(h.id)[0], none = '<span class="mut">No runs yet</span>'
    const last = latest?.connectionFailed ? ['stop', 'Could not connect · ' + ago(latest.started) + ' ago']
      : latest?.modelRejected ? ['warn', 'Could not use ' + (latest.requestedModel || 'the requested model') + ' · ' + ago(latest.started) + ' ago']
      : latest ? ['', ago(latest.started) + ' ago'] : null
    const lastRun = last ? '<span class="' + last[0] + '">' + esc(last[1]) + '</span>' : none
    if (!status) return {tone:'', state:failure ? 'Unknown' : 'Checking…', on:esc(failure || 'Checking runners…'), lastRun}
    const online = (status.runners || []).filter(r => r.online && r.clis.includes(h.id))
    if (!online.length) return {tone:'warn', state:'Not installed', on:'No online runner has it', lastRun}
    const out = online.filter(r => r.signedIn?.[h.id] === false).map(r => r.name)
    const fix = out.length ? 'Run <code>' + esc(h.login) + '</code> on ' + esc(out.join(', ')) : ''
    const on = esc(online.map(r => r.name).join(', '))
    if (out.length === online.length) return {tone:'stop', state:'Not signed in', on, lastRun, fix}
    if (latest?.connectionFailed) return {tone:'stop', state:'Could not connect', on, lastRun, fix}
    return {tone:'ok', state:'Ready', on, lastRun, fix}
  }

  function card(h) {
    const {tone, state, on, lastRun, fix} = health(h), id = esc(h.id)
    return '<article class="unit hn-card' + (tone === 'stop' ? ' bad' : '') + '" data-harness="' + id + '" aria-labelledby="hn-' + id + '">' +
      '<div class="unit-top"><span class="unit-av">' + harnessLogo(h.id) + '</span><div><h2 id="hn-' + id + '">' + esc(h.label) + '</h2>' +
      (VENDOR[h.id] ? '<p>' + VENDOR[h.id] + '</p>' : '') + '</div>' + statePill(tone, state) + '</div>' +
      '<dl class="unit-facts">' + unitFact(actionIcon('laptop'), 'Runs on', on) + unitFact(actionIcon('retry'), 'Latest run', lastRun) +
      (fix ? unitFact(actionIcon('advice'), 'Sign in', fix) : '') +
      (h.usedBy?.length ? unitFact(icon('board'), 'Pinned on', steps(h.usedBy.length)) : '') + '</dl>' +
      '<div class="unit-foot"><button type="button" class="btn danger quiet" data-hn-remove>' + buttonLabel('trash', 'Remove') + '</button></div></article>'
  }

  function page() {
    const added = settings.harnesses.filter(h => h.added), available = settings.harnesses.filter(h => !h.added)
    return (added.length ? '<div class="unit-grid hn-grid">' + added.map(card).join('') + '</div><p class="hn-caption">Each harness uses its own login on the machine where it runs. Kugg never stores it.</p>'
        : '<p class="lane-empty">No harness added. Jobs cannot start an agent until you add one.</p>') +
      (available.length ? '<section class="hn-available" aria-labelledby="hn-available"><h2 id="hn-available">Available to add</h2><ul>' +
        available.map(h => '<li data-harness="' + esc(h.id) + '">' + harnessLogo(h.id) +
          '<span>' + esc(h.label) + '</span><button type="button" class="btn" data-hn-add>' + buttonLabel('plus', 'Add') + '</button></li>').join('') +
        '</ul></section>' : '')
  }

  function paint() {
    const host = $('monitor-body')
    if (monitorView !== 'harnesses' || !host) return
    setHtml(host, settings ? page() : failure ? '<p role="alert">' + esc(failure) + '</p>' : '<p role="status">Loading harnesses…</p>')
  }

  const steps = n => n === 1 ? '1 step' : n + ' steps'
  const pinName = pin => pin.workspace + ' › ' + pin.board + ' › ' + pin.step + (pin.member ? ' (' + pin.member + ')' : '')

  // Pins stay on the boards: until the harness is added again they run on the job's harness with Automatic.
  function pinNote(h) {
    if (!h.usedBy?.length) return ''
    return '<p>Pinned on ' + steps(h.usedBy.length) + '. They run on the job’s harness with Automatic until you add it again:</p>' +
      '<ul class="hn-pins" data-hn-pins>' + h.usedBy.map(pin => '<li>' + esc(pinName(pin)) + '</li>').join('') + '</ul>'
  }

  async function confirmRemove(h) {
    if (await confirmAction({title:'Remove ' + h.label + '?', icon:'trash', action:'Remove harness',
      html:'<p>New jobs no longer offer ' + esc(h.label) + '. Runs already saved keep their history. You can add it again later.</p>' + pinNote(h),
      run:() => change('remove', {harness:h.id})})) paint()
  }

  async function add(h) {
    try { await change('add', {harness:h.id}) }
    catch (error) { return confirmAction({title:'Could not add ' + h.label, html:'<p>' + esc(error.message) + '</p>'}) }
    paint()
  }

  document.addEventListener('click', event => {
    const host = event.target.closest('#monitor-body [data-harness]')
    if (!host || monitorView !== 'harnesses') return
    const h = settings.harnesses.find(x => x.id === host.dataset.harness)
    const button = event.target.closest('button')
    if (button?.matches('[data-hn-remove]')) confirmRemove(h)
    if (button?.matches('[data-hn-add]')) once(button, () => add(h))
  })

  async function render() {
    $('monitor-scope').textContent = 'Every workspace'
    $('monitor-controls').replaceChildren()
    const ticket = ++generation
    if (DEMO_MODE) { settings ??= structuredClone(DEMO); status = DEMO_RUNNERS; paint(); return }
    paint()
    const [loaded, runners] = await Promise.allSettled([request('/api/harnesses'), request('/api/runners')])
    if (ticket !== generation) return
    if (loaded.status === 'fulfilled') settings = loaded.value
    else failure = loaded.reason.message
    status = runners.status === 'fulfilled' ? runners.value : null
    if (runners.status === 'rejected') failure = 'Runner status unavailable'
    paint()
  }

  const known = id => id in VENDOR

  return {render, list, known}
})()
