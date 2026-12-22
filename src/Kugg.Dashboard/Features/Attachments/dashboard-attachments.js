'use strict'

// Files for a new job. Each one uploads when it is added, so a file Kugg cannot take is refused while the
// request is still being written. The job takes the uploads when it is created.
const Attachments = (() => {
  const MAX_FILES = 10, MAX_BYTES = 8 * 1024 * 1024
  const IMAGE = /\.(png|jpe?g|gif|webp)$/i
  let files = [], next = 0
  const host = () => $('composer').querySelector('[data-files]')
  const say = text => { $('composer').querySelector('[role=status]').textContent = text }
  const size = bytes => bytes < 1024 ? bytes + ' B' : bytes < 1024 * 1024 ? Math.round(bytes / 1024) + ' KB' : (bytes / 1024 / 1024).toFixed(1) + ' MB'
  const send = (path, body) => fetch('/api/workspace/attachment' + path, {method: 'POST', headers: {'X-Kugg-Dashboard': 'workspace'}, body})

  function draw() {
    host().hidden = !files.length
    host().querySelector('ul').innerHTML = files.map(f => '<li data-file="' + f.key + '"' + (f.id ? '' : ' aria-busy="true"') + '>' +
      (f.preview ? '<img src="' + f.preview + '" alt="">' : '<span class="file-mark">' + actionIcon('details') + '</span>') +
      '<span class="file-name" title="' + esc(f.name) + '">' + esc(f.name) + '<small>' + (f.id ? size(f.size) : 'Uploading…') + '</small></span>' +
      '<button type="button" class="icon-btn" data-remove-file aria-label="Remove ' + esc(f.name) + '" title="Remove">' + actionIcon('close') + '</button></li>').join('')
  }

  function forget(file) {
    if (file.preview) URL.revokeObjectURL(file.preview)
    files = files.filter(f => f !== file)
    draw()
  }

  async function upload(source) {
    // A pasted screenshot has no name of its own worth keeping.
    const file = {key: ++next, name: source.name || 'pasted-image.png', size: source.size, preview: source.type.startsWith('image/') ? URL.createObjectURL(source) : null}
    files.push(file)
    draw()
    try {
      const response = await send('?name=' + encodeURIComponent(file.name), source)
      if (!response.ok) throw Error(response.status < 500 ? (await response.text()).trim() : '')
      const saved = await response.json()
      // Removed while it was on its way: the server's copy has no use.
      if (!files.includes(file)) return void send('/delete?id=' + saved.id).catch(() => {})
      Object.assign(file, saved)
      draw()
    } catch (error) {
      if (!files.includes(file)) return
      forget(file)
      say(error.message && !(error instanceof TypeError) ? error.message : 'Could not upload ' + file.name + '. Try again.')
    }
  }

  function add(list) {
    if (DEMO_MODE) return
    say('')
    for (const file of list) {
      if (files.length === MAX_FILES) { say('A job takes at most ' + MAX_FILES + ' files.'); break }
      if (!file.size) say((file.name || 'The file') + ' is empty.')
      else if (file.size > MAX_BYTES) say((file.name || 'The file') + ' is larger than 8 MB.')
      else upload(file)
    }
  }

  function init() {
    const form = $('composer'), box = form.querySelector('.composer-box'), input = form.querySelector('[data-file-input]'), button = $('job-attach')
    button.disabled = DEMO_MODE
    form.querySelector('[data-files] p').insertAdjacentHTML('beforeend', ' ' + handbookHelp('attachments'))
    button.onclick = () => input.click()
    input.onchange = () => { add([...input.files]); input.value = '' }
    form.elements.request.addEventListener('paste', event => {
      const pasted = [...event.clipboardData.files]
      // Text copied from an office program carries a picture of itself. Keep the text.
      if (!pasted.length || event.clipboardData.types.includes('text/plain')) return
      event.preventDefault()
      add(pasted)
    })
    const carriesFiles = event => !DEMO_MODE && event.dataTransfer?.types.includes('Files')
    box.addEventListener('dragover', event => { if (carriesFiles(event)) { event.preventDefault(); box.classList.add('dropping') } })
    box.addEventListener('dragleave', event => { if (!box.contains(event.relatedTarget)) box.classList.remove('dropping') })
    box.addEventListener('drop', event => {
      box.classList.remove('dropping')
      if (!carriesFiles(event)) return
      event.preventDefault()
      add([...event.dataTransfer.files])
    })
    host().onclick = event => {
      const row = event.target.closest('[data-remove-file]')?.closest('[data-file]')
      if (!row) return
      const file = files.find(f => f.key === Number(row.dataset.file))
      forget(file)
      if (file.id) send('/delete?id=' + file.id).catch(() => {})
      ;(host().querySelector('[data-remove-file]') || button).focus()
    }
  }

  // A job's own files, under its request in Details.
  function shown(repo, job, list) {
    if (!list?.length) return ''
    return '<h4 class="rv-h">Attachments</h4><ul class="job-files">' + list.map(f => {
      const url = '/api/attachment?' + new URLSearchParams({repo, job, file: f.name})
      return '<li><a href="' + esc(url) + '" target="_blank" rel="noopener" title="Open ' + esc(f.name) + '">' +
        (IMAGE.test(f.name) ? '<img src="' + esc(url) + '" alt="" loading="lazy">' : '<span class="file-mark">' + actionIcon('details') + '</span>') +
        '<span class="file-name">' + esc(f.name) + '<small>' + size(f.size) + '</small></span></a></li>'
    }).join('') + '</ul>'
  }

  return {
    init, shown,
    get uploading() { return files.some(f => !f.id) },
    get ids() { return files.map(f => f.id) },
    clear() { for (const file of [...files]) forget(file) },
  }
})()
