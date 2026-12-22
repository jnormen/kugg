// ---- Markdown: just enough for the factory's files ------------------------------------------
function inline(s) {
  const codes = []
  s = esc(s).replace(/`([^`]+)`/g, (_, c) => `\u0000${codes.push(c) - 1}\u0000`)
  s = s.replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>')
       .replace(/(^|[^*\w])\*([^*\s][^*]*)\*/g, '$1<em>$2</em>')
       .replace(/\[([^\]]+)\]\((https?:\/\/[^)\s]+)\)/g, '<a href="$2" target="_blank" rel="noopener noreferrer">$1</a>')
  return s.replace(/\u0000(\d+)\u0000/g, (_, i) => `<code>${codes[i]}</code>`)
}
const acPrefix = /^(?:\*\*)?(AC-\d+)\b(?:\*\*)?[ \t]*[:.)–—-]?[ \t]*/i
function criterionPanel({ id, title, paragraphs = '', result, pending = false }) {
  const state = !result ? '' : result.covered ? 'verified' : 'gap'
  const label = result ? (result.covered ? 'Verified' : 'Not covered') : pending ? 'Not verified' : ''
  const status = label ? `<span class="ac-status">${icon(result ? result.covered ? 'test' : 'failed' : 'acceptance')}${label}</span>` : ''
  const reason = result?.covered === false ? `<p class="ac-reason">${esc(result.evidence)}</p>` : ''
  return `<div class="ac-item ${state}"><div class="ac-meta"><span class="doc-ref">${id ? `<span class="sr">Acceptance criterion </span>${esc(id)}` : 'Acceptance criterion'}</span>${status}</div>
    ${title ? `<h4 class="ac-title">${inline(title)}</h4>` : ''}${paragraphs}${reason}</div>`
}
function criterionHtml(text, inCriteria, job) {
  const id = text.match(acPrefix)
  if (!id && !inCriteria) return null
  const body = text.slice(id?.[0].length || 0).trim()
  // Keep source offsets, but never interpret words inside code or links as clause markers.
  const masked = body.replace(/`[^`\n]+`|\[[^\]]+\]\([^)]+\)/g, (s) => '_'.repeat(s.length))
  const markers = [...masked.matchAll(/(?<!\S)(?:\*\*)?(Given|Givet|When|När|Then|Då|And|Och|But|Men)(?:\*\*)?(?=[:\s])/gi)]
  const first = markers.find((m) => /^(given|givet)$/i.test(m[1]) && (!m.index || /[:—–\n]\s*$/.test(masked.slice(0, m.index))))
  let title = '', paragraphs
  if (first) {
    title = body.slice(0, first.index).trim().replace(/[:—–]$/, '').trim()
    const clauses = markers.filter((m) => m.index >= first.index && (m === first ||
      /\n[ \t]*$/.test(masked.slice(0, m.index)) ||
      (/^(When|När|Then|Då)$/i.test(m[1]) && /^[A-ZÅÄÖ]/.test(m[1]))))
    paragraphs = clauses.map((m, n) => {
      const rest = body.slice(m.index + m[0].length, clauses[n + 1]?.index).trimEnd()
      return `<p class="criterion-line"><strong>${esc(m[1])}</strong>${inline(rest)}</p>`
    }).join('')
  } else {
    if (!id) return null
    paragraphs = `<p>${inline(body)}</p>`
  }
  const result = id && job?.coverage?.criteria?.[id[1].toUpperCase()]
  if (!first && result) { title = body; paragraphs = '' }
  return criterionPanel({ id: id?.[1], title, paragraphs:paragraphs+(id && job?.coverage?.builds ? evidenceLines(job.coverage,id[1].toUpperCase()) : ''), result, pending: !!job?.coverage })
}
function tone(first) {
  if (/^(VERDICT:\s*PASS|GATE:\s*PASS|APPROVE|HEALTH:\s*OK)\b/i.test(first)) return 'good'
  if (/^(VERDICT:\s*CHANGES|HEALTH:\s*WARN)\b/i.test(first)) return 'warn'
  if (/^(ESCALATE|GATE:\s*FAIL|HEALTH:\s*ALERT)\b/i.test(first)) return 'stop'
  return null
}
function splitSummary(lines) {
  const start = lines.findIndex((l) => /^##\s+Summary\s*$/i.test(l))
  if (start === -1) return { lines, summary: null }
  let end = start + 1
  while (end < lines.length && !/^#{1,2}\s/.test(lines[end])) end++
  return { lines: [...lines.slice(0, start), ...lines.slice(end)], summary: lines.slice(start + 1, end).join('\n') }
}
function headingIcon(title) {
  const key = title.toLowerCase()
  if (key.includes('summary')) return 'spec'
  if (key.includes('acceptance')) return 'acceptance'
  if (key.includes('user story') || key.includes('stories')) return 'user_story'
  if (key.includes('decision') || key.includes('adr')) return 'decision'
  if (key.includes('finding') || key.includes('blocking')) return 'failed'
  if (key.includes('suggestion')) return 'diff'
  if (key.includes('question')) return 'human'
  if (key.includes('assumption') || key.includes('out of scope') || key.includes('limit')) return 'limits'
  if (key.includes('scope') || key.includes('context')) return 'context'
  if (key.includes('what changed') || key.includes('changed')) return 'diff'
  if (key.includes('test run') || key.includes('checked') || key.includes('proof')) return 'test'
  if (key.includes('output') || key.includes('log')) return 'spec'
  if (key.includes('why') || key.includes('for the human')) return 'human'
  return null
}
function markdown(src, nested, { inCriteria = false, specJob = null, question = false } = {}) {
  const raw = src.replace(/\r/g, '').split('\n')
  const split = nested ? { lines: raw, summary: null } : splitSummary(raw)
  const lines = split.lines
  let i = 0, html = ''
  if (!nested) {
    const firstIndex = lines.findIndex((l) => l.trim())
    const first = (lines[firstIndex] || '').trim().replace(/^[#*>\s]+|\*+$/g, '')
    const t = tone(first)
    if (t) { html += `<div class="verdict ${t}">${icon(t === 'good' ? 'test' : t === 'warn' ? 'issue' : 'failed')} ${esc(first)}</div>`; i = firstIndex + 1 }
    if (split.summary !== null) html += `<section class="summary"><h2>${icon('spec')}<span>Summary</span></h2>${markdown(split.summary, true)}</section>`
  }
  const listPrefix = /^\s*([-*+]|\d+[.)])\s+/
  const isList = (l) => listPrefix.test(l)
  const isCriterion = l => !question && acPrefix.test(l.trimStart())
  const isBlock = (l) => /^(#{1,6}\s|```|\s*>|\s*\|)/.test(l) || isList(l) || isCriterion(l)
  while (i < lines.length) {
    const line = lines[i]
    if (!line.trim()) { i++; continue }
    if (line.startsWith('```')) {
      const lang = line.slice(3).trim().toLowerCase(), body = []; i++
      while (i < lines.length && !lines[i].startsWith('```')) body.push(lines[i++])
      i++
      html += lang === 'diff'
        ? `<pre><code>${body.map((l) => `<span class="dl ${l[0] === '+' ? 'add' : l[0] === '-' ? 'del' : ''}">${esc(l) || ' '}</span>`).join('')}</code></pre>`
        : `<pre><code>${esc(body.join('\n'))}</code></pre>`
      continue
    }
    const h = line.match(/^(#{1,6})\s+(.*)$/)
    if (h) {
      const n = Math.min(h[1].length, 4)
      const name = h[2].replace(/[*_`]/g, '').trim()
      inCriteria = /^Acceptance criteria:?$/i.test(name)
      const story = n === 3 && h[2].match(/^(US-\d+)\b\s*[:–—-]?\s*(.+)$/i)
      if (story) {
        html += `<h3 class="story-title"><span class="doc-ref">${esc(story[1])}</span>${inline(story[2])}</h3>`
        i++; continue
      }
      const headingIconName = n === 2 || n === 3 ? headingIcon(name) : null
      const headingClass = headingIconName ? ' class="md-section"' : ''
      html += `<h${n}${headingClass}>${headingIconName ? icon(headingIconName) : ''}<span>${inline(h[2])}</span></h${n}>`
      i++
      continue
    }
    if (/^\s*>/.test(line)) {
      const body = []
      while (i < lines.length && /^\s*>/.test(lines[i])) body.push(lines[i++].replace(/^\s*>\s?/, ''))
      html += `<blockquote>${markdown(body.join('\n'), true, {question})}</blockquote>`; continue
    }
    if (/^\s*\|/.test(line)) {
      const rows = []
      while (i < lines.length && /^\s*\|/.test(lines[i])) rows.push(lines[i++].trim())
      const cells = (r) => r.replace(/^\||\|$/g, '').split('|').map((c) => inline(c.trim()))
      const body = rows.filter((r) => !/^\|[\s:|-]+\|$/.test(r))
      html += '<table>' + body.map((r, n) => `<tr>${cells(r).map((c) => n ? `<td>${c}</td>` : `<th>${c}</th>`).join('')}</tr>`).join('') + '</table>'
      continue
    }
    if (isList(line) || isCriterion(line)) {
      const ordered = /^\s*\d+[.)]/.test(line), items = []
      while (i < lines.length && (isList(lines[i]) || isCriterion(lines[i]))) {
        const l = lines[i++], indent = l.match(/^\s*/)[0].length
        const parts = [l.replace(listPrefix, '').trim()]
        while (i < lines.length && lines[i].trim() && !isBlock(lines[i])) parts.push(lines[i++].trim())
        items.push({ indent, text: parts.join('\n') })
      }
      const lis = items.map(({ indent, text }) => {
        const task = text.match(/^\[([ xX])\]\s+([\s\S]*)$/)
        const style = indent ? ` style="margin-left:${indent * 0.6}em"` : ''
        const criterion = !question && criterionHtml(text, inCriteria, specJob)
        if (criterion) return `<li class="criterion"${style}>${criterion}</li>`
        return task ? `<li class="task ${task[1] === ' ' ? '' : 'checked'}"${style}>${inline(task[2])}</li>` : `<li${style}>${inline(text)}</li>`
      }).join('')
      html += ordered ? `<ol>${lis}</ol>` : `<ul>${lis}</ul>`
      continue
    }
    const para = []
    while (i < lines.length && lines[i].trim() && !isBlock(lines[i])) para.push(lines[i++])
    html += `<p>${inline(para.join(' '))}</p>`
  }
  return html
}
