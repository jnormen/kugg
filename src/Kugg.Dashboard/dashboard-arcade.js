// Star Shift. Positions are fractions of the playfield, so a resize never resets a wave.
const colors = ['#ff98ba', '#c4a0ff', '#79bcff', '#54f1d0']
const shipY = .91

// Create audio only from a play or unmute gesture. Closing it also drops queued notes.
function gameSound(button) {
  const preference = 'factory.starShift.sound'
  let enabled = localStorage.getItem(preference) !== 'off'
  let audio
  function show() {
    button.setAttribute('aria-pressed', enabled)
    button.innerHTML = actionIcon(enabled ? 'sound' : 'muted')
    button.title = button.disabled ? 'Game sound unavailable' : enabled ? 'Mute game (M)' : 'Unmute game (M)'
  }
  function stop() {
    if (audio && audio.state !== 'closed') audio.close()
    audio = null
  }
  function unavailable() {
    stop()
    button.disabled = true
    enabled = false
    show()
  }
  function tone(from, to, duration, volume, delay = 0, type = 'triangle') {
    if (!audio) return
    const at = audio.currentTime + delay
    const voice = audio.createOscillator(), envelope = audio.createGain()
    voice.type = type
    voice.frequency.setValueAtTime(from, at)
    voice.frequency.exponentialRampToValueAtTime(to, at + duration)
    envelope.gain.setValueAtTime(0, at)
    envelope.gain.linearRampToValueAtTime(volume, at + .005)
    envelope.gain.exponentialRampToValueAtTime(volume * .01, at + duration - .01)
    envelope.gain.linearRampToValueAtTime(0, at + duration)
    voice.connect(envelope).connect(audio.destination)
    voice.start(at)
    voice.stop(at + duration)
  }
  function melody(notes, spacing) {
    notes.forEach((hz, i) => tone(hz, hz, spacing * 2.5, .12, i * spacing))
  }
  function start() {
    if (!enabled) return
    try {
      const current = audio ??= new AudioContext()
      if (current.state === 'suspended') current.resume().catch(() => {
        if (audio === current) unavailable()
      })
      melody([392, 523, 784], .065)
    } catch { unavailable() }
  }
  if (!window.AudioContext) unavailable()
  else show()
  return {
    start, stop,
    toggle(running) {
      enabled = !enabled
      localStorage.setItem(preference, enabled ? 'on' : 'off')
      show()
      if (!enabled) stop()
      else if (running) start()
    },
    fire: () => tone(980, 175, .115, .065),
    hit(row) {
      const pitch = [1047, 880, 784, 659][row]
      tone(180, 60, .12, .09)
      tone(pitch, pitch * 1.5, .14, .045, .018, 'square')
    },
    damage: () => tone(220, 48, .34, .065, 0, 'sawtooth'),
    wave: () => melody([523, 659, 784, 1047, 1319], .09),
    gameOver: () => melody([392, 330, 262, 196, 131], .14)
  }
}

function nextWave(game) {
  game.wave++
  game.drones = Array.from({length: 28}, (_, i) => ({
    row: Math.floor(i / 7), x: .2 + (i % 7) * .1, y: .09 + Math.floor(i / 7) * .09
  }))
  game.direction = 1
  game.incoming = 1
  game.shots = []
}

function newGame() {
  const game = {wave: 0, score: 0, lives: 3, x: .5, shield: 0, cooldown: 0, sparks: []}
  nextWave(game)
  return game
}

function burst(game, {x, y}, color) {
  if (reducedMotion()) return
  for (let i = 0; i < 12; i++) {
    const angle = i * Math.PI / 6, speed = .05 + Math.random() * .12
    game.sparks.push({x, y, color, dx: Math.cos(angle) * speed, dy: Math.sin(angle) * speed, life: .35})
  }
}

function advance(game, dt, keys, sound) {
  game.shield -= dt
  game.cooldown -= dt
  game.x = Math.max(.04, Math.min(.96, game.x + (keys.has('right') - keys.has('left')) * dt * .64))
  if ((keys.has('fire') || keys.has('tap')) && game.cooldown <= 0) {
    keys.delete('tap')
    game.shots.push({x: game.x, y: shipY - .03, speed: -1.45})
    sound.fire()
    game.cooldown = .17
  }

  const drones = game.drones, level = Math.min(10, game.wave - 1)
  const dx = game.direction * (.045 + .012 * level + (28 - drones.length) * .003) * dt
  if (drones.some(d => d.x + dx < .04 || d.x + dx > .96)) {
    game.direction *= -1
    for (const d of drones) d.y += .045
  } else {
    for (const d of drones) d.x += dx
  }
  if (drones.some(d => d.y >= shipY - .055)) {
    game.lives = 0
    return
  }

  game.incoming -= dt
  if (game.incoming <= 0) {
    const drone = drones[Math.floor(Math.random() * drones.length)]
    game.shots.push({x: drone.x, y: drone.y, speed: .38 + level * .025})
    game.incoming = .92 - level * .055
  }
  game.shots = game.shots.filter(shot => {
    shot.y += shot.speed * dt
    const hits = (x, y) => Math.abs(x - shot.x) < .024 && Math.abs(y - shot.y) < .032
    if (shot.speed < 0) {
      const index = drones.findIndex(d => hits(d.x, d.y))
      if (index >= 0) {
        const [drone] = drones.splice(index, 1)
        game.score += (4 - drone.row) * 10
        sound.hit(drone.row)
        burst(game, drone, colors[drone.row])
        return false
      }
    } else if (game.shield <= 0 && hits(game.x, shipY)) {
      game.lives--
      if (game.lives) sound.damage()
      game.shield = 1.6
      burst(game, shot, '#ff9977')
      return false
    }
    return shot.y > 0 && shot.y < 1
  })
  game.sparks = game.sparks.filter(s => {
    s.x += s.dx * dt
    s.y += s.dy * dt
    s.life -= dt
    return s.life > 0
  })
  if (!drones.length && game.lives) {
    nextWave(game)
    sound.wave()
  }
}

// Original pixel silhouettes. Each character paints one square in the sprite's palette.
const sprites = [
  ['..+...+...+..','..####+####..','...#######...','.##++###++##.','###..###..###','.#.#######.#.','...##...##...','..##.....##..'],
  ['.....+++.....','....#####....','..#########..','.##..+++..##.','##...###...##','..#########..','...##...##...','....#...#....'],
  ['.#.........#.','.##.......##.','.###..+..###.','..#########..','...#+###+#...','..##..#..##..','.##..###..##.','.....###.....'],
  ['.....###.....','...##+++##...','..#########..','###..+++..###','..#########..','....#####....','...##...##...','..#.......#..'],
  ['......+......','.....+++.....','.....+++.....','....++#++....','.#..+###+..#.','.+.++###++.+.','+++++++++++++','++##+++++##++','+#..#####..#+','....*...*....','....*...*....']
].map((rows, index) => {
  const image = document.createElement('canvas')
  image.width = rows[0].length
  image.height = rows.length
  const ctx = image.getContext('2d')
  rows.forEach((row, y) => {
    for (let x = 0; x < row.length; x++) {
      const c = row[x]
      if (c === '.') continue
      ctx.fillStyle = c === '+' ? '#efffff' : c === '*' ? '#ffb275' : colors[index] || '#54cfff'
      ctx.fillRect(x, y, 1, 1)
    }
  })
  return image
})

function paint(canvas, game, stars) {
  const ctx = canvas.getContext('2d'), w = canvas.width, h = canvas.height
  const unit = Math.min(w / 202, h / 125)
  ctx.imageSmoothingEnabled = false
  ctx.clearRect(0, 0, w, h)
  for (const [x, y, size] of stars) {
    ctx.fillStyle = size > .5 ? '#b7dafa' : '#879dde99'
    const r = Math.max(1, unit * size)
    ctx.fillRect(x * w, y * h, r, r)
  }
  function sprite(index, x, y) {
    const image = sprites[index], scale = unit * (index === 4 ? 1.18 : 1)
    const width = Math.round(image.width * scale), height = Math.round(image.height * scale)
    ctx.drawImage(image, Math.round(x * w - width / 2), Math.round(y * h - height / 2), width, height)
  }
  for (const d of game.drones) sprite(d.row, d.x, d.y)
  if (game.lives) {
    sprite(4, game.x, shipY)
    if (game.shield > 0) {
      ctx.strokeStyle = '#7cecff'
      ctx.lineWidth = unit / 2
      ctx.beginPath()
      ctx.arc(game.x * w, shipY * h, 9 * unit, 0, 2 * Math.PI)
      ctx.stroke()
    }
  }
  for (const shot of game.shots) {
    ctx.fillStyle = shot.speed < 0 ? '#81ffff' : '#ff8169'
    ctx.fillRect(shot.x * w - unit / 2, shot.y * h - unit * 2, unit, unit * 4)
  }
  for (const s of game.sparks) {
    ctx.fillStyle = s.color
    ctx.fillRect(s.x * w, s.y * h, unit * s.life * 4, unit * s.life * 4)
  }
}

// Use the same board selection and states as Jobs. Keep a result in the list if the
// job finished while the player was watching it, until the dialog closes.
function jobMonitor(dialog) {
  const watched = new Set()
  const list = $('star-jobs')
  list.onclick = event => {
    const button = event.target.closest('button')
    if (!button) return
    dialog.close()
    openDrawer(button.dataset.repo, button.dataset.job, $('arcade'))
  }
  return jobs => {
    const rows = []
    for (const {job, repo, live} of jobs) {
      const [state, tone] = cardStatus(job, live)
      const key = JSON.stringify([repo.id, job.id])
      // A failed card waits in the owner's column until it is resumed or cancelled: it is not over.
      if (tone === 'run' || tone === 'warn' || (tone === 'stop' && !job.ended)) watched.add(key)
      if (watched.has(key)) rows.push({job, repo, state, tone, key})
    }
    rows.sort((a, b) => (b.tone === 'warn' || b.tone === 'stop') - (a.tone === 'warn' || a.tone === 'stop') || ms(b.job.created) - ms(a.job.created))
    $('star-count').textContent = rows.length
    const focus = list.contains(document.activeElement) && document.activeElement.dataset.key
    setHtml(list, rows.map(({job, repo, state, tone, key}) =>
      `<button class="jr-status" data-key="${esc(key)}" data-repo="${esc(repo.id)}" data-job="${esc(job.id)}"
        title="${esc(cardPlace(repo, job))} · ${esc(job.title)}">
        ${icon(job.type || 'job')}<span>#${esc(job.id.split('-')[0])} ${esc(job.title)}</span>
        <span class="job-chip c-state tone-${tone}"><i></i>${esc(state[0].toUpperCase()+state.slice(1))}</span>
      </button>`).join('') || '<span>No active jobs</span>')
    if (focus) [...list.children].find(el => el.dataset.key === focus)?.focus({preventScroll:true})
  }
}

let saved
export function play(onClose) {
  const dialog = document.createElement('dialog')
  dialog.id = 'star-shift'
  dialog.className = 'skill-editor'
  dialog.setAttribute('aria-labelledby', 'star-title')
  dialog.innerHTML = `
    <div class="star-bar">
      ${$('arcade').querySelector('svg').outerHTML}<h2 id="star-title">Star Shift</h2>
      <button class="btn" id="star-pause" hidden>Pause</button>
      <button class="icon-btn" id="star-sound" aria-label="Game sound" aria-keyshortcuts="M"></button>
      <button class="icon-btn close" aria-label="Close game">✕</button>
    </div>
    <div class="star-space">
      <section aria-label="Jobs" class="star-panel">
        <div class="jobs-head"><strong>Jobs</strong><span class="count" id="star-count"></span></div>
        <div id="star-jobs" aria-live="polite"></div>
      </section>
      <div class="star-stats">
        <div>Score<b id="star-score"></b></div><div>Best<b id="star-best"></b></div>
        <div>Wave<b id="star-wave"></b></div><div>Lives<b id="star-lives"></b></div>
      </div>
      <div class="star-field">
        <canvas tabindex="0" aria-label="Star Shift" aria-describedby="star-keys"></canvas>
        <div id="star-prompt">
          <strong role="status"></strong>
          <button class="btn primary" id="star-play"></button>
        </div>
      </div>
    </div>
    <div class="star-bar" id="star-keys">
      <button class="btn" data-key="left" aria-label="Move left">${actionIcon('left')}</button>
      <button class="btn" data-key="right" aria-label="Move right">${actionIcon('right')}</button>
      <span>← → Move　 Space Fire　 P Pause　 M Sound</span>
      <button class="btn primary" data-key="fire">Fire</button>
    </div>`
  document.body.append(dialog)
  const canvas = dialog.querySelector('canvas'), start = $('star-play'), pause = $('star-pause')
  const speaker = $('star-sound'), sound = gameSound(speaker)
  const prompt = $('star-prompt'), keys = new Set()
  const stars = Array.from({length: 190}, () => [Math.random(), Math.random(), Math.random() ** 3 * .7])
  let game = saved || newGame(), running = false, frame, last
  let best = Number(localStorage.getItem('factory.starShift.best')) || 0
  const digits = n => String(n).padStart(6, '0')
  function draw() {
    paint(canvas, game, stars)
    if (game.score > best) {
      best = game.score
      localStorage.setItem('factory.starShift.best', best)
    }
    $('star-score').textContent = digits(game.score)
    $('star-best').textContent = digits(best)
    $('star-wave').textContent = game.wave
    $('star-lives').textContent = game.lives
  }
  function stop(ready = false) {
    running = false
    keys.clear()
    cancelAnimationFrame(frame)
    pause.hidden = true
    prompt.hidden = false
    prompt.firstElementChild.textContent = ready ? '' : game.lives ? 'Paused' : 'Game over · ' + game.score
    start.textContent = ready ? 'Start game' : game.lives ? 'Resume' : 'Play again'
    start.focus()
  }
  function step(time) {
    if (!running || !dialog.open) return
    const dt = Math.max(0, Math.min((time - last) / 1000, .033))
    last = time
    const {score, lives} = game
    advance(game, dt, keys, sound)
    if (game.score !== score || game.lives !== lives) draw()
    else paint(canvas, game, stars)
    if (!game.lives) {
      stop()
      sound.gameOver()
    } else frame = requestAnimationFrame(step)
  }
  function run() {
    if (running) return
    if (!game.lives) {
      sound.stop()
      game = newGame()
    }
    sound.start()
    saved = game
    running = true
    prompt.hidden = true
    pause.hidden = false
    canvas.focus()
    draw()
    last = performance.now()
    frame = requestAnimationFrame(step)
  }
  function suspend() {
    sound.stop()
    if (running) stop()
  }
  start.onclick = run
  pause.onclick = suspend
  speaker.onclick = () => {
    sound.toggle(running)
    if (running) canvas.focus()
    else start.focus()
  }
  dialog.querySelector('.close').onclick = () => dialog.close()
  const controls = {ArrowLeft:'left', ArrowRight:'right', ' ':'fire'}
  function press(key) {
    keys.add(key)
    // A quick tap can begin and end between animation frames.
    if (key === 'fire') keys.add('tap')
  }
  dialog.onkeydown = event => {
    if (event.ctrlKey || event.metaKey || event.altKey) return
    if (event.key.toLowerCase() === 'p') {
      if (!event.repeat) running ? suspend() : run()
      return
    }
    if (event.key.toLowerCase() === 'm') {
      if (!event.repeat) speaker.click()
      return
    }
    const key = ['Enter', ' '].includes(event.key) && event.target.closest('button')
      ? event.target.dataset.key : controls[event.key]
    if (!key) return
    event.preventDefault()
    if (!running && key === 'fire' && !event.repeat) run()
    if (running) press(key)
  }
  dialog.onkeyup = event => {
    if (event.key === 'Enter' || event.key === ' ') keys.delete(event.target.dataset.key)
    keys.delete(controls[event.key])
  }
  for (const button of dialog.querySelectorAll('[data-key]')) {
    const key = button.dataset.key
    button.onpointerdown = event => {
      event.preventDefault()
      if (!running) run()
      button.setPointerCapture(event.pointerId)
      press(key)
    }
    button.onlostpointercapture = () => keys.delete(key)
  }
  const resize = new ResizeObserver(() => {
    if (!dialog.open) return
    const scale = Math.min(devicePixelRatio, 2)
    canvas.width = canvas.clientWidth * scale
    canvas.height = canvas.clientHeight * scale
    draw()
  })
  resize.observe(canvas)
  window.addEventListener('blur', suspend)
  document.addEventListener('visibilitychange', suspend)
  dialog.onclose = () => {
    sound.stop()
    if (!game.lives) saved = null
    cancelAnimationFrame(frame)
    resize.disconnect()
    window.removeEventListener('blur', suspend)
    document.removeEventListener('visibilitychange', suspend)
    dialog.remove()
    onClose()
  }
  const update = jobMonitor(dialog)
  update(visible())
  dialog.showModal()
  stop(!saved)
  return update
}
