'use strict'

// The agent CLIs this server works with, the same in every workspace: where each runs, how its latest
// run went and which models it offers. Boards choose a model per step. Sign-in stays with each CLI.
const FactoryHarnesses = (() => {
  const MARK = {claude:'Cl', codex:'Cx', copilot:'Co'}
  const DEMO = {harnesses:[
    {id:'claude', label:'Claude Code', added:true, login:'claude auth login', models:['automatic','fable','opus','sonnet','haiku']},
    {id:'codex', label:'Codex', added:true, login:'codex login', models:['automatic','gpt-6.3-astra','gpt-6.2-astra','gpt-6.2-sol','gpt-6.1-sol'],
      usedBy:[{workspace:'Orders', board:'Delivery', step:'Review', member:'security'}]},
    {id:'copilot', label:'GitHub Copilot', added:false, login:'copilot login', models:['automatic','claude-sonnet-5.5','claude-opus-5.5','gpt-6.3-astra','gemini-4-neon']}]}
  const DEMO_RUNNERS = {runners:[{name:'This computer', online:true, clis:['claude','codex'], signedIn:{claude:true, codex:true}}]}
  let settings = null, status = null, failure = '', generation = 0

  // The added harnesses and their models, as Home offers them. Null when the server could not say.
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

  function health(h) {
    const latest = runs(h.id)[0]
    const online = (status?.runners || []).filter(r => r.online && r.clis.includes(h.id)), machines = online.map(r => r.name)
    if (latest?.connectionFailed) return ['stop', 'Latest run could not connect · ' + ago(latest.started) + ' ago']
    if (latest?.modelRejected) return ['warn', 'Latest run could not use ' + (latest.requestedModel || 'the requested model')]
    if (!status) return ['idle', failure || 'Checking runners…']
    if (!machines.length) return ['warn', 'Not installed on any online runner']
    const out = online.filter(r => r.signedIn?.[h.id] === false).map(r => r.name)
    const ready = machines.filter(name => !out.includes(name))
    const signIn = 'Not signed in on ' + out.join(', ') + ' · run ' + h.login + ' there'
    if (!ready.length) return ['stop', signIn]
    return out.length ? ['warn', 'Ready on ' + ready.join(', ') + ' · ' + signIn] : ['ok', 'Ready on ' + ready.join(', ')]
  }

  function modelChips(h) {
    const seen = [...new Set(runs(h.id).flatMap(s => s.models || []))].filter(m => !h.models.includes(m))
    const offered = m => '<li class="hn-model">' + esc(m === 'automatic' ? 'Automatic' : m) + '</li>'
    const used = m => '<li class="hn-model seen" title="Reported by a run">' + esc(m) + '</li>'
    return '<ul class="hn-models" aria-label="Models for ' + esc(h.label) + '">' +
      h.models.map(offered).join('') + seen.map(used).join('') + '</ul>'
  }

  function card(h) {
    const [tone, text] = health(h)
    return '<article class="hn-card" data-harness="' + esc(h.id) + '" aria-labelledby="hn-' + esc(h.id) + '">' +
      '<header><span class="hn-mark" aria-hidden="true">' + esc(MARK[h.id] || h.id.slice(0, 2)) + '</span>' +
      '<div><h2 id="hn-' + esc(h.id) + '">' + esc(h.label) + '</h2><p class="hn-status"><span class="health-dot ' + tone + '" aria-hidden="true"></span>' + esc(text) + '</p></div></header>' +
      '<dl><dt>Sign-in</dt><dd>The CLI’s own login on each runner</dd>' +
      (h.usedBy?.length ? '<dt>Pinned on</dt><dd>' + steps(h.usedBy.length) + '</dd>' : '') + '</dl>' +
      '<h3>Models</h3>' + modelChips(h) +
      '<footer><button type="button" class="btn quiet hn-remove" data-hn-remove>' + buttonLabel('trash', 'Remove') + '</button></footer></article>'
  }

  function page() {
    const added = settings.harnesses.filter(h => h.added), available = settings.harnesses.filter(h => !h.added)
    return (added.length ? '<div class="hn-grid">' + added.map(card).join('') + '</div>'
        : '<p class="lane-empty">No harness added. Jobs cannot start an agent until you add one.</p>') +
      (available.length ? '<section class="hn-available" aria-labelledby="hn-available"><h2 id="hn-available">Available to add</h2><ul>' +
        available.map(h => '<li data-harness="' + esc(h.id) + '"><span class="hn-mark" aria-hidden="true">' + esc(MARK[h.id] || '') + '</span>' +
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

  function confirmRemove(h) {
    const d = document.createElement('dialog')
    d.className = 'skill-editor ag-dialog hn-dialog'
    d.setAttribute('aria-label', 'Remove ' + h.label)
    d.innerHTML = '<form method="dialog">' + dialogHeading('Remove ' + h.label + '?', 'harnesses') +
      '<p>New jobs no longer offer ' + esc(h.label) + '. Runs already saved keep their history. You can add it again later.</p>' +
      pinNote(h) +
      '<p class="ag-error" role="alert"></p><footer><button class="btn danger" type="submit" value="remove">' + buttonLabel('trash', 'Remove') + '</button>' +
      '<button class="btn quiet apart" type="submit" value="">' + buttonLabel('close', 'Cancel') + '</button></footer></form>'
    d.onclose = async () => {
      const confirmed = d.returnValue === 'remove'
      d.remove()
      if (!confirmed) return
      try { await change('remove', {harness:h.id}) } catch (error) { failure = error.message }
      paint()
    }
    document.body.append(d)
    d.showModal()
  }

  document.addEventListener('click', event => {
    const host = event.target.closest('#monitor-body [data-harness]')
    if (!host || monitorView !== 'harnesses') return
    const h = settings.harnesses.find(x => x.id === host.dataset.harness)
    const button = event.target.closest('button')
    if (button?.matches('[data-hn-remove]')) confirmRemove(h)
    if (button?.matches('[data-hn-add]')) once(button, async () => { await change('add', {harness:h.id}); paint() })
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

  const known = id => id in MARK

  return {render, list, known}
})()
