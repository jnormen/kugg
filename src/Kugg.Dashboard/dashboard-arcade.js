// The arcade: three small games in one dialog, beside the list of jobs. They share the controls,
// the sound and the loop. Positions are fractions of the playfield, so a resize never resets a game.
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
    start, stop, tone, melody,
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

function fade(game, dt) {
  game.sparks = game.sparks.filter(s => {
    s.x += s.dx * dt
    s.y += s.dy * dt
    s.life -= dt
    return s.life > 0
  })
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
  fade(game, dt)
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

function paintStarShift(ctx, w, h, unit, game) {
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
}

// Prism Break: keep the ball in play and clear the wall of prisms.
const prismColors = ['#ff98ba', '#ffb86b', '#ffe66d', '#54f1d0', '#79bcff', '#c4a0ff']
const paddleY = .93, paddleHalf = .075, ballSize = .011, prismHalf = [.044, .02]

function nextWall(game) {
  game.level++
  game.prisms = Array.from({length: 54}, (_, i) => ({
    row: Math.floor(i / 9), x: .1 + (i % 9) * .1, y: .1 + Math.floor(i / 9) * .052
  }))
  game.ball = null
  game.serve = 1
}

function newPrismBreak() {
  const game = {level: 0, score: 0, lives: 3, x: .5, sparks: []}
  nextWall(game)
  return game
}

function advancePrismBreak(game, dt, keys, sound) {
  game.x = Math.max(paddleHalf, Math.min(1 - paddleHalf, game.x + (keys.has('right') - keys.has('left')) * dt * .9))
  fade(game, dt)
  if (!game.ball) {
    // The ball waits on the paddle, then leaves by itself so two buttons are enough to play.
    game.serve -= dt
    if (!keys.has('fire') && !keys.has('tap') && game.serve > 0) return
    keys.delete('tap')
    const speed = Math.min(1.15, .62 + game.level * .05), angle = (Math.random() - .5) * .9
    game.ball = {x: game.x, y: paddleY - .035, dx: Math.sin(angle) * speed * .75, dy: -Math.cos(angle) * speed, speed}
    sound.tone(523, 784, .09, .06)
    return
  }
  const ball = game.ball, [wide, tall] = [prismHalf[0] + ballSize, prismHalf[1] + ballSize * 1.6]
  // Three short moves a frame: a fast ball never passes through a prism between two frames.
  for (let part = 0; part < 3; part++) {
    ball.x += ball.dx * dt / 3
    ball.y += ball.dy * dt / 3
    if (ball.x < ballSize || ball.x > 1 - ballSize) {
      ball.dx = Math.abs(ball.dx) * (ball.x < .5 ? 1 : -1)
      ball.x = Math.max(ballSize, Math.min(1 - ballSize, ball.x))
    }
    if (ball.y < .03) {
      ball.y = .03
      ball.dy = Math.abs(ball.dy)
    }
    if (ball.dy > 0 && ball.y > paddleY - .03 && ball.y < paddleY + .015 && Math.abs(ball.x - game.x) < paddleHalf + ballSize) {
      // Where the ball lands on the paddle aims it: the edges send it wide.
      const angle = (ball.x - game.x) / (paddleHalf + ballSize) * 1.05
      ball.dx = Math.sin(angle) * ball.speed * .75
      ball.dy = -Math.cos(angle) * ball.speed
      ball.y = paddleY - .03
      sound.tone(330, 440, .06, .05)
    }
    const index = game.prisms.findIndex(p => Math.abs(p.x - ball.x) < wide && Math.abs(p.y - ball.y) < tall)
    if (index >= 0) {
      const [prism] = game.prisms.splice(index, 1)
      const fromSide = (wide - Math.abs(prism.x - ball.x)) / prismHalf[0] < (tall - Math.abs(prism.y - ball.y)) / prismHalf[1]
      if (fromSide) ball.dx = Math.abs(ball.dx) * (ball.x < prism.x ? -1 : 1)
      else ball.dy = Math.abs(ball.dy) * (ball.y < prism.y ? -1 : 1)
      game.score += (6 - prism.row) * 5
      const pitch = [1175, 1047, 880, 784, 659, 587][prism.row]
      sound.tone(pitch, pitch * 1.25, .09, .05, 0, 'square')
      burst(game, prism, prismColors[prism.row])
    }
    if (ball.y > 1.03) {
      game.lives--
      game.ball = null
      game.serve = 1.1
      if (game.lives) sound.damage()
      return
    }
  }
  if (!game.prisms.length) {
    nextWall(game)
    sound.wave()
  }
}

function paintPrismBreak(ctx, w, h, unit, game) {
  const [halfW, halfH] = [prismHalf[0] * w, prismHalf[1] * h]
  for (const p of game.prisms) {
    ctx.fillStyle = prismColors[p.row]
    ctx.fillRect(Math.round(p.x * w - halfW), Math.round(p.y * h - halfH), Math.round(halfW * 2), Math.round(halfH * 2))
    ctx.fillStyle = '#ffffff59'
    ctx.fillRect(Math.round(p.x * w - halfW), Math.round(p.y * h - halfH), Math.round(halfW * 2), Math.max(1, Math.round(halfH * .4)))
  }
  if (!game.lives) return
  const thick = Math.max(4, unit * 3)
  ctx.fillStyle = '#74f6e5'
  ctx.fillRect(Math.round((game.x - paddleHalf) * w), Math.round(paddleY * h - thick / 2), Math.round(paddleHalf * 2 * w), Math.round(thick))
  ctx.fillStyle = '#efffff'
  ctx.fillRect(Math.round((game.x - paddleHalf) * w), Math.round(paddleY * h - thick / 2), Math.round(paddleHalf * 2 * w), Math.max(1, Math.round(thick / 3)))
  const ball = game.ball || {x: game.x, y: paddleY - .035}, size = Math.max(4, unit * 2.6)
  ctx.fillRect(Math.round(ball.x * w - size / 2), Math.round(ball.y * h - size / 2), Math.round(size), Math.round(size))
}

// Comet Trail: steer the comet onto each star. Every star makes its tail longer.
const headings = [[1, 0], [0, 1], [-1, 0], [0, -1]]
const cometPace = game => Math.max(.065, .17 - game.trail.length * .0035)
const cometSpeed = game => 1 + Math.floor((game.trail.length - 4) / 4)

function placeStar(game) {
  const free = []
  for (let x = 0; x < game.cols; x++)
    for (let y = 0; y < game.rows; y++)
      if (!game.trail.some(c => c[0] === x && c[1] === y)) free.push([x, y])
  game.star = free[Math.floor(Math.random() * free.length)] || null
}

// The grid follows the shape of the playfield, so its cells are square on a phone and on a desk.
function newCometTrail({aspect = 1.6} = {}) {
  const cols = aspect >= 1 ? 26 : 15, rows = Math.max(9, Math.min(28, Math.round(cols / aspect)))
  const y = Math.floor(rows / 2)
  const game = {cols, rows, score: 0, lives: 1, heading: 0, turns: [], wait: .6, glow: 0, sparks: [],
    trail: Array.from({length: 4}, (_, i) => [5 - i, y])}
  placeStar(game)
  return game
}

function advanceCometTrail(game, dt, keys, sound) {
  // Left and right turn the comet from where it is heading. Two turns can wait for the next moves.
  for (const [tap, turn] of [['tap:left', 3], ['tap:right', 1]])
    if (keys.delete(tap) && game.turns.length < 2) game.turns.push(turn)
  fade(game, dt)
  game.glow += dt
  game.wait -= dt
  if (game.wait > 0) return
  game.wait += cometPace(game)
  if (game.turns.length) {
    game.heading = (game.heading + game.turns.shift()) % 4
    sound.tone(660, 740, .03, .025)
  }
  const [dx, dy] = headings[game.heading], head = [game.trail[0][0] + dx, game.trail[0][1] + dy]
  const place = ([x, y]) => ({x: (x + .5) / game.cols, y: (y + .5) / game.rows})
  const grows = game.star && head[0] === game.star[0] && head[1] === game.star[1]
  const tail = grows ? game.trail : game.trail.slice(0, -1)
  if (head[0] < 0 || head[1] < 0 || head[0] >= game.cols || head[1] >= game.rows || tail.some(c => c[0] === head[0] && c[1] === head[1])) {
    game.lives = 0
    burst(game, place(game.trail[0]), '#ff9977')
    return
  }
  game.trail = [head, ...tail]
  if (!grows) return
  game.score += 10 * cometSpeed(game)
  sound.tone(784, 1568, .12, .06, 0, 'square')
  burst(game, place(head), '#ffe66d')
  placeStar(game)
}

const cometColors = ['#efffff', '#ffe66d', '#ffb86b', '#ff98ba', '#c4a0ff', '#79bcff']
function paintCometTrail(ctx, w, h, unit, game) {
  const cw = w / game.cols, ch = h / game.rows, edge = Math.max(1, Math.round(unit / 2))
  ctx.strokeStyle = '#79bcff8c'
  ctx.lineWidth = edge
  ctx.strokeRect(edge / 2, edge / 2, w - edge, h - edge)
  if (game.star) {
    const [x, y] = game.star, pulse = reducedMotion() ? 1 : .8 + Math.sin(game.glow * 6) * .2
    const cx = (x + .5) * cw, cy = (y + .5) * ch, arm = Math.min(cw, ch) * .42 * pulse, core = arm * .38
    ctx.fillStyle = '#ffe66d'
    ctx.fillRect(Math.round(cx - arm), Math.round(cy - core / 2), Math.round(arm * 2), Math.round(core))
    ctx.fillRect(Math.round(cx - core / 2), Math.round(cy - arm), Math.round(core), Math.round(arm * 2))
    ctx.fillStyle = '#efffff'
    ctx.fillRect(Math.round(cx - core / 2), Math.round(cy - core / 2), Math.round(core), Math.round(core))
  }
  if (!game.lives) return
  const length = game.trail.length
  for (let i = length - 1; i >= 0; i--) {
    const [x, y] = game.trail[i], along = length > 1 ? i / (length - 1) : 0
    const size = 1 - along * .45
    ctx.fillStyle = cometColors[Math.min(cometColors.length - 1, Math.ceil(along * (cometColors.length - 1)))]
    ctx.fillRect(Math.round((x + (1 - size) / 2) * cw + 1), Math.round((y + (1 - size) / 2) * ch + 1),
      Math.max(2, Math.round(cw * size - 2)), Math.max(2, Math.round(ch * size - 2)))
  }
}

// One frame of any game: the shared sky, the game's own picture, then its sparks.
function paint(canvas, def, game, stars) {
  const ctx = canvas.getContext('2d'), w = canvas.width, h = canvas.height
  const unit = Math.min(w / 202, h / 125)
  ctx.imageSmoothingEnabled = false
  ctx.clearRect(0, 0, w, h)
  for (const [x, y, size] of stars) {
    ctx.fillStyle = size > .5 ? '#b7dafa' : '#879dde99'
    const r = Math.max(1, unit * size)
    ctx.fillRect(x * w, y * h, r, r)
  }
  def.paint(ctx, w, h, unit, game)
  for (const s of game.sparks) {
    ctx.fillStyle = s.color
    ctx.fillRect(s.x * w, s.y * h, unit * s.life * 4, unit * s.life * 4)
  }
}

// What the dialog needs of a game. `pose` is a moment of play for the cover, at time t.
const games = [
  {
    id: 'star-shift', name: 'Star Shift', tagline: 'Hold the line against the drone waves', tint: '#74f6e5',
    best: 'factory.starShift.best', hint: '← → Move　 Space Fire　 P Pause　 M Sound', move: 'Move', fire: 'Fire',
    stats: [['Wave', g => g.wave], ['Lives', g => g.lives]],
    create: newGame, advance, paint: paintStarShift,
    pose(t) {
      const game = newGame()
      for (const d of game.drones) d.x += Math.sin(t * .8) * .06
      game.x = .5 + Math.sin(t * .6) * .25
      game.shots = [{x: game.x, y: .82 - (t * .9 % 1) * .4, speed: -1}]
      return game
    }
  },
  {
    id: 'prism-break', name: 'Prism Break', tagline: 'Bounce the spark and clear the wall', tint: '#ffe66d',
    best: 'factory.arcade.prismBreak.best', hint: '← → Move　 Space Launch　 P Pause　 M Sound', move: 'Move', fire: 'Launch',
    stats: [['Level', g => g.level], ['Lives', g => g.lives]],
    create: newPrismBreak, advance: advancePrismBreak, paint: paintPrismBreak,
    pose(t) {
      const game = newPrismBreak()
      game.prisms = game.prisms.filter((p, i) => p.row < 4 || (i * 7) % 5 > 1)
      const x = .5 + Math.sin(t * 1.1) * .32
      game.ball = {x, y: .66 + Math.cos(t * 1.7) * .14}
      game.x = Math.max(paddleHalf, Math.min(1 - paddleHalf, x))
      return game
    }
  },
  {
    id: 'comet-trail', name: 'Comet Trail', tagline: 'Catch every star without crossing your tail', tint: '#ff98ba',
    best: 'factory.arcade.cometTrail.best', hint: '← → Turn　 P Pause　 M Sound', move: 'Turn', fire: null,
    stats: [['Length', g => g.trail.length], ['Speed', cometSpeed]],
    create: newCometTrail, advance: advanceCometTrail, paint: paintCometTrail,
    pose(t) {
      const path = [[11, 3], [10, 3], [9, 3], [8, 3], [8, 4], [8, 5], [7, 5], [6, 5], [5, 5], [4, 5], [4, 6], [4, 7], [5, 7], [6, 7]]
      return {cols: 16, rows: 10, lives: 1, trail: path, star: [13, 3], glow: t, sparks: []}
    }
  }
]

// Use the same board selection and states as Jobs. Keep a result in the list if the
// job finished while the player was watching it, until the dialog closes.
function jobMonitor(dialog) {
  const watched = new Set()
  const pulsedRejections = new Set()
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
      if (!watched.has(key)) continue
      const priority = state === 'needs you' || tone === 'stop' ? 2 : state === 'rejected' || tone === 'warn' ? 1 : 0
      rows.push({job, repo, state, tone, key, priority})
    }
    rows.sort((a, b) => b.priority - a.priority || ms(b.job.created) - ms(a.job.created))
    $('star-count').textContent = rows.length
    const focus = list.contains(document.activeElement) && document.activeElement.dataset.key
    setHtml(list, rows.map(({job, repo, state, tone, key}) =>
      `<button class="jr-status" data-state="${esc(state)}" data-key="${esc(key)}" data-repo="${esc(repo.id)}" data-job="${esc(job.id)}"
        title="${esc(cardPlace(repo, job))} · ${esc(job.title)}">
        ${icon(job.type || 'job')}<span>#${esc(job.id.split('-')[0])} ${esc(job.title)}</span>
        <span class="job-chip c-state tone-${tone}"><i></i>${esc(state[0].toUpperCase()+state.slice(1))}</span>
      </button>`).join('') || '<span>No active jobs</span>')
    // A change to another job can rebuild the list. Only pulse a rejection once per game dialog.
    for (const row of list.querySelectorAll('[data-state="rejected"]')) {
      if (pulsedRejections.has(row.dataset.key)) continue
      pulsedRejections.add(row.dataset.key)
      row.classList.add('just-rejected')
    }
    if (focus) [...list.children].find(el => el.dataset.key === focus)?.focus({preventScroll:true})
  }
}

const saved = {}
let lastPlayed
// What a test may know of a game in progress: the comet's heading and length.
export const peek = id => saved[id] && [saved[id].heading, saved[id].trail?.length]
export function play(onClose) {
  const dialog = document.createElement('dialog')
  dialog.id = 'star-shift'
  dialog.className = 'skill-editor'
  dialog.setAttribute('aria-labelledby', 'star-title')
  dialog.innerHTML = `
    <div class="star-bar">
      ${$('arcade').querySelector('svg').outerHTML}<h2 id="star-title"></h2>
      <button class="btn" id="star-games">Games</button>
      <button class="btn" id="star-pause" hidden>Pause</button>
      <button class="icon-btn" id="star-sound" aria-label="Game sound" aria-keyshortcuts="M"></button>
      <button class="icon-btn close" aria-label="Close game">${actionIcon('close')}</button>
    </div>
    <div class="star-space">
      <section aria-label="Jobs" class="star-panel">
        <div class="jobs-head"><strong>Jobs</strong><span class="count" id="star-count"></span></div>
        <div id="star-jobs" aria-live="polite"></div>
      </section>
      <div class="star-stats"></div>
      <div class="star-field">
        <canvas tabindex="0" aria-describedby="star-keys"></canvas>
        <div id="star-prompt">
          <strong role="status"></strong>
          <button class="btn primary" id="star-play"></button>
        </div>
      </div>
      <div class="star-covers" role="group" aria-label="Choose a game">${games.map(def => `
        <button class="star-cover" tabindex="0" data-game="${def.id}" style="--tint:${def.tint}">
          <canvas width="320" height="200" aria-hidden="true"></canvas>
          <strong>${esc(def.name)}</strong><small>${esc(def.tagline)}</small><span></span>
        </button>`).join('')}</div>
    </div>
    <div class="star-bar" id="star-keys">
      <button class="btn" data-key="left">${actionIcon('left')}</button>
      <button class="btn" data-key="right">${actionIcon('right')}</button>
      <span></span>
      <button class="btn primary" data-key="fire"></button>
    </div>`
  document.body.append(dialog)
  const canvas = dialog.querySelector('.star-field canvas'), start = $('star-play'), pause = $('star-pause')
  const speaker = $('star-sound'), sound = gameSound(speaker)
  const prompt = $('star-prompt'), keys = new Set()
  const stars = Array.from({length: 190}, () => [Math.random(), Math.random(), Math.random() ** 3 * .7])
  const coverStars = stars.slice(0, 60)
  let def = null, game, best, running = false, frame, last, covers
  const digits = n => String(n).padStart(6, '0')
  const bestOf = d => Number(localStorage.getItem(d.best)) || 0
  const field = () => ({aspect: canvas.clientWidth / canvas.clientHeight || 1.6})
  function draw() {
    if (!def) return
    paint(canvas, def, game, stars)
    if (game.score > best) {
      best = game.score
      localStorage.setItem(def.best, best)
    }
    $('star-score').textContent = digits(game.score)
    $('star-best').textContent = digits(best)
    def.stats.forEach(([label, read]) => { $('star-' + label.toLowerCase()).textContent = read(game) })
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
    const shown = def.stats.map(([, read]) => read(game)).join() + game.score
    def.advance(game, dt, keys, sound)
    if (shown !== def.stats.map(([, read]) => read(game)).join() + game.score) draw()
    else paint(canvas, def, game, stars)
    if (!game.lives) {
      stop()
      sound.gameOver()
    } else frame = requestAnimationFrame(step)
  }
  function run() {
    if (running || !def) return
    if (!game.lives) {
      sound.stop()
      game = def.create(field())
    }
    sound.start()
    saved[def.id] = game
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
  function size() {
    const scale = Math.min(devicePixelRatio, 2)
    canvas.width = canvas.clientWidth * scale
    canvas.height = canvas.clientHeight * scale
  }
  // The covers show each game at play. They move only while they are on screen.
  function showCovers(time = 0) {
    cancelAnimationFrame(covers)
    if (def || !dialog.open) return
    for (const cover of dialog.querySelectorAll('.star-cover')) {
      const game = games.find(g => g.id === cover.dataset.game)
      paint(cover.querySelector('canvas'), game, game.pose(reducedMotion() ? 0 : time / 1000), coverStars)
      cover.lastElementChild.textContent = 'Best ' + digits(bestOf(game))
    }
    if (!reducedMotion()) covers = requestAnimationFrame(showCovers)
  }
  function choose() {
    suspend()
    if (def && !game.lives) delete saved[def.id]
    const from = def?.id
    def = null
    dialog.dataset.mode = 'choose'
    $('star-title').textContent = 'Arcade'
    showCovers()
    dialog.querySelector(`.star-cover[data-game="${from || lastPlayed || games[0].id}"]`).focus()
  }
  function open(id) {
    cancelAnimationFrame(covers)
    def = games.find(g => g.id === id)
    lastPlayed = id
    dialog.dataset.mode = 'play'
    $('star-title').textContent = def.name
    canvas.setAttribute('aria-label', def.name)
    dialog.querySelector('.star-stats').innerHTML = '<div>Score<b id="star-score"></b></div><div>Best<b id="star-best"></b></div>'
      + def.stats.map(([label]) => `<div>${label}<b id="star-${label.toLowerCase()}"></b></div>`).join('')
    const [left, right, hint, fire] = $('star-keys').children
    left.setAttribute('aria-label', def.move + ' left')
    right.setAttribute('aria-label', def.move + ' right')
    hint.textContent = def.hint
    fire.hidden = !def.fire
    fire.textContent = def.fire || ''
    best = bestOf(def)
    size()
    const resumed = saved[id]
    game = resumed || def.create(field())
    draw()
    stop(!resumed)
  }
  start.onclick = run
  pause.onclick = suspend
  $('star-games').onclick = choose
  dialog.querySelector('.star-covers').onclick = event => {
    const cover = event.target.closest('.star-cover')
    if (cover) open(cover.dataset.game)
  }
  speaker.onclick = () => {
    sound.toggle(running)
    if (running) canvas.focus()
    else if (def) start.focus()
  }
  dialog.querySelector('.close').onclick = () => dialog.close()
  const controls = {ArrowLeft:'left', ArrowRight:'right', ' ':'fire'}
  function press(key, repeat = false) {
    keys.add(key)
    // A quick tap can begin and end between animation frames. A held key is one tap.
    if (repeat) return
    keys.add('tap:' + key)
    if (key === 'fire') keys.add('tap')
  }
  dialog.onkeydown = event => {
    if (event.ctrlKey || event.metaKey || event.altKey) return
    if (event.key.toLowerCase() === 'm') {
      if (!event.repeat) speaker.click()
      return
    }
    if (!def) return
    if (event.key.toLowerCase() === 'p') {
      if (!event.repeat) running ? suspend() : run()
      return
    }
    const key = ['Enter', ' '].includes(event.key) && event.target.closest('button')
      ? event.target.dataset.key : controls[event.key]
    if (!key) return
    event.preventDefault()
    if (!running && key === 'fire' && !event.repeat) run()
    if (running) press(key, event.repeat)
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
    if (!dialog.open || !def) return
    size()
    draw()
  })
  resize.observe(canvas)
  window.addEventListener('blur', suspend)
  document.addEventListener('visibilitychange', suspend)
  dialog.onclose = () => {
    sound.stop()
    if (def && !game.lives) delete saved[def.id]
    cancelAnimationFrame(frame)
    cancelAnimationFrame(covers)
    resize.disconnect()
    window.removeEventListener('blur', suspend)
    document.removeEventListener('visibilitychange', suspend)
    dialog.remove()
    onClose()
  }
  const update = jobMonitor(dialog)
  update(visible())
  dialog.showModal()
  // A game left paused opens where it was. Otherwise the player chooses.
  if (lastPlayed && saved[lastPlayed]) open(lastPlayed)
  else choose()
  return update
}
