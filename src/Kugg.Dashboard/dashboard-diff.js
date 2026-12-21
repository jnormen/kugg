'use strict'

// git's unified diff into files and hunks, each line with its old and new line number.
function parseDiff(patch) {
  const files = []
  let file = null, hunk = null, oldNo = 0, newNo = 0
  for (const line of patch.replace(/\r/g, '').split('\n')) {
    if (line.startsWith('diff --git ')) {
      const m = /^diff --git a\/(.*) b\/(.*)$/.exec(line)
      file = { from: m?.[1] ?? line.slice(11), to: m?.[2] ?? line.slice(11), status: 'M', add: 0, del: 0, hunks: [], binary: false }
      files.push(file); hunk = null
      continue
    }
    if (!file) continue
    const h = /^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@/.exec(line)
    if (h) { hunk = { head: line, lines: [] }; file.hunks.push(hunk); oldNo = Number(h[1]); newNo = Number(h[2]); continue }
    if (!hunk) {
      if (line.startsWith('new file mode')) file.status = 'A'
      else if (line.startsWith('deleted file mode')) file.status = 'D'
      else if (line.startsWith('rename from ')) { file.status = 'R'; file.from = line.slice(12) }
      else if (line.startsWith('rename to ')) file.to = line.slice(10)
      else if (line.startsWith('Binary files')) file.binary = true
      continue
    }
    if (line[0] === '+') { hunk.lines.push({ k: 'add', n: newNo++, t: line.slice(1) }); file.add++ }
    else if (line[0] === '-') { hunk.lines.push({ k: 'del', o: oldNo++, t: line.slice(1) }); file.del++ }
    else if (line[0] === ' ') hunk.lines.push({ k: 'ctx', o: oldNo++, n: newNo++, t: line.slice(1) })
  }
  return files
}

const FILE_STATUS = { A: 'added', M: 'modified', D: 'deleted', R: 'renamed' }
const LARGE_FILE = 600   // changed lines past which a file's diff starts folded
const filePath = (f) => f.status === 'D' ? f.from : f.to
// Path hints direct the reviewer to likely verification changes. Only the board sets policy.
function verificationPath(path) {
  return /(^|\/)(\.github\/(workflows|actions)\/|\.circleci\/|tests?\/|__tests__\/|specs?\/|Jenkinsfile$|(?:\.gitlab-ci|azure-pipelines)\.ya?ml$|test_[^/]+$)|[._-](?:test|spec)s?\.\w+$/i.test(path) ||
    /Tests?\.\w+$/.test(path)
}
function pathHtml(f) {
  const show = (p) => { const cut = p.lastIndexOf('/') + 1; return `${esc(p.slice(0, cut))}<b>${esc(p.slice(cut))}</b>` }
  return `<span class="fpath" title="${esc(f.status === 'R' ? `${f.from} → ${f.to}` : filePath(f))}">${f.status === 'R' ? `${show(f.from)} → ${show(f.to)}` : show(filePath(f))}</span>`
}
// Private drafts belong to one browser tab, job and revision. No approval is implied.
const reviewKey = (repo,job) => JSON.stringify([repo.id,job.id,job.created,job.base,job.publishedHead,job.mergeCommit,job.workflow?.visit])
const fileNotes = new Map()
const draftStore='kugg.review.v1'
try {
  for(const [key,value] of JSON.parse(sessionStorage.getItem(draftStore)||'[]')){
    if(typeof key==='string' && Array.isArray(JSON.parse(key)) && typeof value?.note==='string' && value.lines && typeof value.lines==='object' && Object.values(value.lines).every(t=>typeof t==='string'))
      fileNotes.set(key,value)
  }
} catch { /* Storage may be disabled. Keep in-memory drafts. */ }

function highlightCode(text,path) {
  if(text.length>4000) return esc(text)
  if(/\.ya?ml$/i.test(path) && window.Prism?.languages.yaml) return Prism.highlight(text,Prism.languages.yaml,'yaml')
  if(!/\.(cs|jsx?|tsx?|mjs|json|java|fs|go|rs|py|rb|sh|css|html?|xml|sql|ps1)$/i.test(path)) return esc(text)
  const tokens=/(\/\/.*|#[^\n]*$)|("(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|`[^`]*`)|(\b\d+(?:\.\d+)?\b)|\b(?:if|else|const|let|var|function|return|class|static|public|private|internal|async|await|new|true|false|null|using|import|from|export|void|bool|string|int|throw|def|for|in|of|while|is|as|try|catch|switch|case|break|continue)\b|(\b[A-Za-z_]\w*(?=\s*\())/g
  let html='',end=0
  for(const m of text.matchAll(tokens)){
    const kind=m[1]?'comment':m[2]?'string':m[3]?'number':m[4]?'call':'keyword'
    html+=esc(text.slice(end,m.index))+'<span class="token '+kind+'">'+esc(m[0])+'</span>'
    end=m.index+m[0].length
  }
  return html+esc(text.slice(end))
}

// Highlight only the changed span of a replacement. Escape untrusted patch text before insertion.
function codeCell(line,other,path) {
  const text=line.t
  if(!other || !text.length) return highlightCode(text,path)
  let a=0,b=0
  const max=Math.min(text.length,other.t.length)
  while(a<max && text[a]===other.t[a]) a++
  while(b<max-a && text[text.length-b-1]===other.t[other.t.length-b-1]) b++
  if(a+b===text.length || !a&&!b) return highlightCode(text,path)
  return highlightCode(text.slice(0,a),path)+'<mark>'+esc(text.slice(a,text.length-b))+'</mark>'+highlightCode(text.slice(text.length-b),path)
}
const numCell=(l,n,side)=>'<td class="ln '+l.k+'">'+(n==null?'':'<button type="button" data-review-line="'+side+' line '+n+'" aria-label="Note on '+side+' line '+n+'">'+n+'</button>')+'</td>'
const lineDraft = (line,text='')=>'<tr class="line-draft"><td colspan="'+(diffMode==='split'?4:3)+'"><label>'+esc(line)+' · Private draft<textarea rows="2" data-line-draft="'+esc(line)+'" maxlength="1000" placeholder="Add a review comment">'+esc(text)+'</textarea></label><button class="btn quiet" type="button" data-note-delete>Remove</button></td></tr>'

function hunkRows(h,path,notes) {
  const split=diffMode==='split', pairs=new Map(), rows=[]
  for(let i=0;i<h.lines.length;){
    const l=h.lines[i]
    if(l.k==='ctx'){ rows.push([l,l]); i++; continue }
    const removed=[],added=[]
    while(h.lines[i]?.k==='del') removed.push(h.lines[i++])
    while(h.lines[i]?.k==='add') added.push(h.lines[i++])
    for(let n=0;n<Math.max(removed.length,added.length);n++){
      const left=removed[n],right=added[n]
      if(left && right){pairs.set(left,right);pairs.set(right,left)}
      rows.push([left,right])
    }
  }
  const cell=(l,prefix='')=>l?'<td class="c '+l.k+'">'+prefix+codeCell(l,pairs.get(l),path)+'</td>':'<td class="c empty"></td>'
  const drafts=(left,right)=>['Old line '+left?.o,'New line '+right?.n].map(k=>notes[k]?lineDraft(k,notes[k]):'').join('')
  const header='<tr class="hunk"><td colspan="'+(split?4:3)+'">'+esc(h.head)+'</td></tr>'
  if(!split) return header+h.lines.map(l=>'<tr>'+numCell(l,l.o,'Old')+numCell(l,l.n,'New')+cell(l,{ctx:' ',add:'+',del:'-'}[l.k])+'</tr>'+drafts(l,l)).join('')
  const side=(l,n,label)=>l?numCell(l,n,label)+cell(l):'<td class="ln empty"></td><td class="c empty"></td>'
  return header+rows.map(([a,b])=>'<tr>'+side(a,a?.o,'Old')+side(b,b?.n,'New')+'</tr>'+drafts(a,b)).join('')
}

const counts=f=>'<span class="fnum"><span>+'+f.add+'</span> <span>−'+f.del+'</span></span>'
function reviewComments(revision) {
  const comments=[]
  for(const [key,{note,lines}] of fileNotes) {
    const [scope,path]=JSON.parse(key)
    if(scope!==revision) continue
    if(note.trim()) comments.push(path+' — '+note.trim())
    for(const [line,text] of Object.entries(lines)) if(text.trim()) comments.push(path+' · '+line+' — '+text.trim())
  }
  return comments
}
function showReviewDrafts(root,show) {
  const preview=root.querySelector('[data-review-preview]')
  preview.hidden=!show
  root.querySelector('[data-drafts]').setAttribute('aria-expanded',String(show))
  const notes=preview.querySelector('pre')
  notes.textContent=show?reviewComments(JSON.parse(root.querySelector('[data-review-file]').dataset.reviewFile)[0]).join('\n'):''
  if(show) root.scrollIntoView({block:'start'})
}
function reviewProgress(root) {
  const total=root.querySelectorAll('[data-viewed]').length, seen=root.querySelectorAll('[data-viewed]:checked').length
  root.querySelector('[data-progress]').textContent=seen+' of '+total+' viewed'
  root.querySelector('progress').value=seen
  root.querySelector('[data-next-unviewed]').disabled=seen===total
  if(!root.querySelector('[data-review-preview]').hidden) showReviewDrafts(root,false)
  const drafts=[...root.querySelectorAll('[data-line-draft],[data-review-note]')].filter(n=>n.value.trim()).length
  root.querySelector('[data-drafts]').textContent=drafts?drafts+' private draft'+(drafts===1?'':'s'):''
}
document.addEventListener('input',e=>{
  const file=e.target.closest('[data-review-file]')
  if(!file) return
  const root=file.closest('.changes'), key=file.dataset.reviewFile
  const viewed=file.querySelector('[data-viewed]').checked
  const note=file.querySelector('[data-review-note]').value
  const lines=Object.fromEntries([...file.querySelectorAll('[data-line-draft]')].filter(n=>n.value).map(n=>[n.dataset.lineDraft,n.value]))
  if(note || viewed || Object.keys(lines).length) fileNotes.set(key,{note,viewed,lines})
  else fileNotes.delete(key)
  try {sessionStorage.setItem(draftStore,JSON.stringify([...fileNotes]))}
  catch {root.querySelector('[data-storage]').hidden=false}
  root.querySelector('[data-jump="'+file.id+'"]').classList.toggle('viewed',viewed)
  reviewProgress(root)
})
function pickFile(root,id) {
  const target=document.getElementById(id)
  if(!target || !root.contains(target)) return
  root.classList.remove('show-files')
  for(const link of root.querySelectorAll('[data-jump]')) link.setAttribute('aria-current',String(link.dataset.jump===id))
  target.open=true
  target.querySelector('summary').focus({preventScroll:true})
  target.scrollIntoView({block:'start'})
}
document.addEventListener('click',event=>{
  const root=event.target.closest('.changes')
  if(!root) return
  if(event.target.closest('[data-drafts]')) return showReviewDrafts(root,root.querySelector('[data-review-preview]').hidden)
  if(event.target.closest('[data-copy-review]')) return copyToClipboard(root.querySelector('[data-review-preview] pre').textContent,root.querySelector('[data-copy-review]'))
  if(event.target.closest('[data-next-unviewed]')) {
    const links=[...root.querySelectorAll('[data-jump]')]
    const start=links.findIndex(link=>link.getAttribute('aria-current')==='true')+1
    const next=[...links.slice(start),...links.slice(0,start)].find(link=>!link.classList.contains('viewed'))
    if(next) pickFile(root,next.dataset.jump)
    return
  }
  const jump=event.target.closest('[data-jump],[data-verification]')
  if(jump) return pickFile(root,jump.dataset.jump || jump.dataset.verification)
  if(event.target.closest('[data-files-toggle]')){
    root.classList.toggle(root.clientWidth<900?'show-files':'hide-files')
    return
  }
  const file=event.target.closest('.dfile')
  if(!file) return
  const line=event.target.closest('[data-review-line]')
  if(line){
    const label=line.dataset.reviewLine, row=line.closest('tr')
    const find=()=>file.querySelector('[data-line-draft="'+label+'"]')
    if(!find()) row.insertAdjacentHTML('afterend',lineDraft(label))
    find().focus()
  }
  if(event.target.closest('[data-note-delete]')){
    const draft=event.target.closest('tr').querySelector('[data-line-draft]')
    file.querySelector('[data-review-line="'+draft.dataset.lineDraft+'"]').focus()
    draft.closest('tr').remove()
    file.querySelector('[data-viewed]').dispatchEvent(new Event('input',{bubbles:true}))
  }
})
function reviewShortcut(e) {
  const root=(reviewing?$('rv-chg'):open?.tab==='changes'?$('drawer'):null)?.querySelector('.changes')
  if(!root || e.ctrlKey || e.metaKey || e.altKey || e.isComposing) return false
  if(e.key==='Escape' && root.classList.contains('show-files')){
    root.classList.remove('show-files')
    root.querySelector('[data-files-toggle]').focus()
    return true
  }
  if(e.target.closest('input,textarea,select,[contenteditable=true]')) return false
  const key=e.key.toLowerCase(), files=[...root.querySelectorAll('.dfile')]
  const file=e.target.closest('.dfile') || root.querySelector('[aria-current=true]') && document.getElementById(root.querySelector('[aria-current=true]').dataset.jump) || files[0]
  if(key==='j'||key==='k') pickFile(root,files[(files.indexOf(file)+(key==='j'?1:-1)+files.length)%files.length].id)
  else if(key==='v') file.querySelector('[data-viewed]').click()
  else if(key==='s') root.querySelector('[data-diff-mode][aria-pressed=false]').click()
  else if(key==='c' && e.target.matches('[data-review-line]')) e.target.click()
  else if(key==='n'){
    const drafts=[...root.querySelectorAll('[data-line-draft],[data-review-note]')].filter(d=>d.value.trim())
    const anchor=e.target.closest('tr,.dfile') ? e.target : file.querySelector('summary')
    const next=drafts.find(d=>anchor.compareDocumentPosition(d)&Node.DOCUMENT_POSITION_FOLLOWING)||drafts[0]
    if(next){
      pickFile(root,next.closest('.dfile').id)
      const note=next.closest('.file-review')
      if(note) note.open=true
      next.focus()
    }
  } else if(key==='r' && !reviewing) $('drawer').querySelector('[data-review]')?.click()
  else return false
  e.preventDefault()
  return true
}
function changesHtml(diff,scope,revision) {
  if(diff.error) return '<p class="note">'+esc(diff.error)+'</p>'
  if(!diff.files.length) return '<p class="note">This job changes no file.</p>'
  const folders=new Map(), files=diff.files, verification=[]
  let add=0,del=0,viewed=0,drafts=0
  const blocks=files.map((f,i)=>{
    const path=filePath(f), cut=path.lastIndexOf('/')+1, folder=path.slice(0,cut-1)||'.'
    const id=scope+'-f'+i, key=JSON.stringify([revision,path])
    const check=[f.to,f.from].find(verificationPath)
    if(check) verification.push('<button type="button" class="verification-link" data-verification="'+id+'">'+esc(check)+'</button>')
    const saved=fileNotes.get(key) || {note:'',viewed:false,lines:{}}
    add+=f.add;del+=f.del;viewed+=Number(saved.viewed)
    drafts+=Number(!!saved.note.trim())+Object.values(saved.lines).filter(text=>text.trim()).length
    const status='<span class="fst '+f.status+'" title="'+FILE_STATUS[f.status]+'">'+f.status+'</span>'
    const group=cut?folder:'.'
    if(!folders.has(group)) folders.set(group,[])
    folders.get(group).push('<button type="button" class="'+(saved.viewed?'viewed':'')+'" data-jump="'+id+'" aria-current="'+(i===0)+'" title="'+esc(path)+'">'+status+
      '<span class="fpath">'+esc(path.slice(cut))+'</span>'+counts(f)+'</button>')
    const body=f.binary?'<p class="dnote">Binary file: not shown.</p>':!f.hunks.length?'<p class="dnote">'+(f.status==='R'?'Renamed, content unchanged.':'No change to the content.')+'</p>':
      '<div class="dwrap"><table class="diff '+diffMode+'">'+f.hunks.map(h=>hunkRows(h,path,saved.lines)).join('')+'</table></div>'
    return `<details class="dfile" data-review-file="${esc(key)}" id="${id}" ${f.add+f.del>LARGE_FILE?'':'open'}>
      <summary>${status}${pathHtml(f)}${counts(f)}<label><input type="checkbox" data-viewed ${saved.viewed?'checked':''}> Viewed</label></summary>
      ${body}<details class="file-review" ${saved.note?'open':''}><summary>File note</summary>
      <input type="text" data-review-note maxlength="1000" aria-label="Private note for ${esc(path)}" placeholder="Private note · this tab only" value="${esc(saved.note)}"></details></details>`
  }).join('')
  const tree=[...folders].map(([path,buttons])=>'<details open><summary>'+actionIcon('folder')+esc(path)+'</summary>'+buttons.join('')+'</details>').join('')
  return `${pullRequestLink(diff.url)}<section class="changes" aria-label="Code changes">
    <div class="chg-bar">
      <button class="btn quiet" type="button" data-files-toggle>${actionIcon('folder')} ${files.length} ${files.length===1?'file':'files'}</button>${counts({add,del})}
      <span data-progress aria-live="polite">${viewed} of ${files.length} viewed</span>
      <progress value="${viewed}" max="${files.length}" aria-label="Files viewed"></progress>
      <button class="btn quiet" type="button" data-next-unviewed ${viewed===files.length?'disabled':''}>Next unviewed</button>
      <button class="btn quiet" type="button" aria-expanded="false" data-drafts>${drafts?drafts+' private draft'+(drafts===1?'':'s'):''}</button>
      ${diff.range?'<code title="'+esc(diff.range)+'">'+esc(diff.range)+'</code>':''}
      <button class="btn quiet" type="button" data-reload-diff>Refresh</button>
      <span class="seg" role="group" aria-label="Diff layout">${[['unified','Unified'],['split','Side by side']].map(([mode,label])=>
        '<button type="button" data-diff-mode="'+mode+'" aria-pressed="'+(mode===diffMode)+'">'+label+'</button>').join('')}</span>
    </div>
    <div data-review-preview hidden><strong>Private review notes</strong> · Nothing is sent to the PR.
      <pre></pre><button type="button" class="btn" data-copy-review data-label="Copy notes">${buttonLabel('copy','Copy notes')}</button></div>
    ${verification.length?'<div class="verification-paths">Review possible changes to tests or CI · '+verification.join(' · ')+'</div>':''}
    <p class="note" role="status" data-storage hidden>Drafts only last until you reload this page.</p>
    <div class="chg-layout"><nav class="chg-files" aria-label="Changed files">${tree}
      <p class="note">J / K Files · V Viewed · S Split<br>C Comment · N Next draft · R Review</p></nav>
      <div class="chg-content">${blocks}</div>
    </div>${diff.truncated?'<p class="note">The diff is truncated. Check the branch for the remaining changes.</p>':''}</section>`
}
