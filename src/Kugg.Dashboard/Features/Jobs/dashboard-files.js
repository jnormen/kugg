'use strict'

// Every file a job's agents touched, one row per file and one dot per use. All runs gives each run an
// equal column with its own clock, so a short run in a long job stays readable.
// Attempt logs are immutable once published. Keep them only for the open drawer.
const CardFiles = (() => {
  const KINDS = [['prompt','In prompt'],['read','Read'],['write','Changed'],['search','Searched']]
  const ROWS = 40
  const kindOf = op => ['read','view'].includes(op) ? 'read' : ['write','edit','file change'].includes(op) ? 'write'
    : ['search','grep','glob'].includes(op) ? 'search' : op === 'prompt' ? 'prompt' : null
  const member = run => run.workspaceRun?.stepName || run.step
  // Older cards and live signals can hold absolute or escaping paths. Show only paths inside the checkout.
  const relative = path => {
    const clean = path.replaceAll('\\','/').replace(/^\.\//,'')
    return /^(?:\/|[a-z]:|~\/)/i.test(clean) || clean.split('/').includes('..') ? null : clean
  }

  async function load(entry, run) {
    if (!run.context?.saved || !run.context.events || !run.log?.endsWith('.log')) return null
    try {
      const result = JSON.parse(await readJobFile(entry.repo.id, entry.job.id, run.log.slice(0,-4)+'.context.log'))
      if (Array.isArray(result) && result.every(e => e && typeof e.operation === 'string' && Number.isFinite(Date.parse(e.at))
          && (e.path == null || typeof e.path === 'string'))) return result
    } catch { /* The log may be unavailable on this runner. Keep recent signals. */ }
    return null
  }

  function uses(runs, logs, filter) {
    const list = []
    let withheld = 0
    runs.forEach((run, index) => {
      if (filter !== '' && filter !== String(index)) return
      const trace = logs.get(run.log) || (run.signals || []).map(s => ({at:s.at, path:s.path, operation:String(s.tool).toLowerCase()}))
      const events = [...(run.promptFiles || []).map(path => ({at:run.started, path, operation:'prompt'})), ...trace]
      const seen = new Set()
      let changed = false
      for (const e of events.map(e => ({...e, at:Date.parse(e.at)})).sort((a,b) => a.at-b.at)) {
        const kind = kindOf(e.operation)
        if (!kind || !e.path || !Number.isFinite(e.at) || e.failed) continue
        const path = relative(e.path)
        if (!path) { withheld++; continue }
        if (kind === 'write') changed = true
        const again = kind === 'read' && !changed && seen.has(path)
        if (kind === 'read') seen.add(path)
        list.push({path, at:e.at, kind, again, run:index, member:member(run)})
      }
    })
    return {list, withheld}
  }

  function render(state, entry, runs) {
    const {list, withheld} = uses(runs, state.logs, state.filter)
    const chips = '<div class="cf-runs" role="group" aria-label="Runs">' +
      [['', 'All runs'], ...runs.map((run, i) => [String(i), (i+1)+' · '+member(run)])].map(([value, label]) =>
        '<button type="button" data-cf-run="'+value+'" aria-pressed="'+(state.filter === value)+'">'+esc(label)+'</button>').join('') + '</div>'
    if (!list.length) return '<section class="cf">'+chips+'<p class="note">No file use recorded for '+(state.filter === '' ? 'this job' : 'this run')+'.</p></section>'
    const files = new Map()
    for (const use of list) files.set(use.path, [...(files.get(use.path) || []), use])
    const rows = [...files].sort((a,b) => a[1][0].at-b[1][0].at || a[0].localeCompare(b[0]))
    const shown = state.all ? rows : rows.slice(0, ROWS)
    const selected = state.filter === '' ? runs : [runs[Number(state.filter)]]
    const start = Math.min(list[0].at, ...selected.map(r => Date.parse(r.started)).filter(Number.isFinite))
    const end = Math.max(...list.map(u => u.at), ...selected.map(r => Date.parse(r.ended)).filter(Number.isFinite), start + 1000)
    const clock = at => at <= start ? 'start' : '+' + span(at - start)
    const columns = state.filter !== '' ? null : runs.map((run, i) => {
      const own = list.filter(u => u.run === i).map(u => u.at)
      const from = Math.min(...own, ...[Date.parse(run.started)].filter(Number.isFinite))
      return {from, to:Math.max(...own, ...[Date.parse(run.ended)].filter(Number.isFinite), from + 1000)}
    })
    const x = use => {
      if (!columns) return (100 * (use.at - start) / (end - start)).toFixed(2)
      const {from, to} = columns[use.run]
      return (100 * (use.run + .1 + .8 * (use.at - from) / (to - from)) / columns.length).toFixed(2)
    }
    const axis = columns
      ? columns.map(({from, to}, i) => '<i class="cf-mark" style="left:'+100*i/columns.length+'%;width:'+100/columns.length+'%" title="'+esc(member(runs[i]))+'"><b>'+esc((i+1)+' · '+member(runs[i]))+'</b>'
        +(Number.isFinite(to - from) ? '<small>'+span(to - from)+'</small>' : '')+'</i>').join('')
      : [0, .25, .5, .75, 1].map(f => '<span style="left:'+f*100+'%">'+clock(start + f*(end-start))+'</span>').join('')
    const again = list.filter(u => u.again).length
    const name = path => { const cut = path.lastIndexOf('/') + 1; return '<span class="cf-dir">'+esc(path.slice(0, cut))+'</span>'+esc(path.slice(cut)) }
    const dot = use => '<i class="cf-dot '+use.kind+(use.again ? ' again' : '')+'" style="left:'+x(use)+'%" title="'+
      esc((use.again ? 'Read again before a change' : KINDS.find(([k]) => k === use.kind)[1])+' · '+use.path+' · '+clock(use.at)+' · '+use.member)+'"></i>'
    const summary = [files.size+(files.size === 1 ? ' file' : ' files'), list.length+(list.length === 1 ? ' use' : ' uses'),
      again ? again+' read'+(again === 1 ? '' : 's')+' again before a change' : '', withheld ? withheld+' outside the repository withheld' : ''].filter(Boolean).join(' · ')
    return '<section class="cf">'+chips+'<p class="cf-sum">'+summary+'</p>'+
      '<div class="cf-legend">'+KINDS.map(([k, label]) => '<span class="'+k+'">'+label+'</span>').join('')+(again ? '<span class="again">Read again before a change</span>' : '')+'</div>'+
      '<div class="cf-trace"'+(columns ? ' style="--runs:'+columns.length+'"' : '')+'><div class="cf-row cf-axis"><span></span><div class="cf-track">'+axis+'</div></div>'+
      shown.map(([path, all]) => '<div class="cf-row"><span class="cf-path" title="'+esc(path)+'">'+name(path)+'</span><div class="cf-track">'+all.map(dot).join('')+'</div></div>').join('')+
      '</div>'+(rows.length > shown.length ? '<button type="button" class="btn" data-cf-more>Show all '+rows.length+' files</button>' : '')+'</section>'
  }

  async function show(selection, entry) {
    const runs = (entry.job.steps || []).filter(r => r.tool !== 'tool')
    const state = selection.files ??= {filter:'', all:false, logs:new Map(), pending:new Map()}
    const pending = runs.filter(r => r.context?.saved && r.context.events && r.log && !state.logs.has(r.log))
    const current = () => open === selection && open.tab === 'files' && findOpen()?.job === entry.job
    if (pending.length) {
      if (!$('d-doc').querySelector('.cf')) showTab('files', '<p class="note">Loading files…</p>')
      for (const r of pending) {
        if (!state.pending.has(r.log)) state.pending.set(r.log, load(entry, r))
        const data = await state.pending.get(r.log)
        state.pending.delete(r.log)
        if (data || entry.job.ended) state.logs.set(r.log, data)
        if (open !== selection || open.tab !== 'files') return
      }
    }
    if (current()) showTab('files', render(state, entry, runs))
  }

  document.addEventListener('click', event => {
    const run = event.target.closest('[data-cf-run]'), more = event.target.closest('[data-cf-more]')
    if ((!run && !more) || !open?.files || open.tab !== 'files') return
    if (run) { open.files.filter = run.dataset.cfRun; open.files.all = false }
    else open.files.all = true
    refreshDrawer()
  })
  return {show}
})()
