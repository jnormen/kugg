// Both test-card views follow the board's routes without running members. Keep their
// decisions together and leave movement, handoff loading and rendering to each view.
const RouteSimulation = (() => {
  const entry = board => board.columns.find(c => c.triggers?.some(t => t.source === 'dashboard'))?.steps[0] || board.start
  const skipRoute = step => step.whenDisabled ? step.routes.find(r => r.outcome === step.whenDisabled)
    : step.routes.length === 1 ? step.routes[0] : null

  function create() {
    const decisions = new Map(), attempts = new Map(), skipping = new Set()
    let currentBoard, visits = 0
    function enter(board, step) {
      if (currentBoard !== board) {
        currentBoard = board
        visits = 0
      }
      if (step) visits++
      if (!step?.disabled) {
        skipping.clear()
        return {}
      }
      const key = board + '/' + step.id
      if (skipping.has(key)) return {problem: 'Disabled steps form a loop at ' + step.name + '.'}
      const skip = skipRoute(step)
      if (!skip) return {problem: 'Choose a route for ' + step.name + ' while it is off.'}
      skipping.add(key)
      return {skip}
    }

    // Workflow.FollowRoute counts decisions, including a self-loop, before checking the
    // destination. A skipped step makes no decision. An approval takes precedence.
    function decide(board, step, route, next, automatic, repeated = false, maxVisits) {
      const key = board + '/' + step.id
      if (!step.disabled) decisions.set(key, (decisions.get(key) || 0) + 1)
      const {to, approval} = route
      if (to === 'needs-human' || repeated || (approval && (approval.mode !== 'unless-auto' || !automatic))) {
        skipping.clear()
        return {from:step.id, to:to === 'needs-human' ? step.id : to, rework:approval?.onRework,
          question:approval?.mode === 'trial' ? `Trial · ${step.name} returned ${route.outcome}. Continue to ${to}? ${approval.question || ''}` : approval?.question || (repeated ? 'Continue to a previously visited board?' : 'A demo agent asks: which evidence should I use to continue?')}
      }
      if (next?.askAfterVisits && !next.disabled && decisions.get(board + '/' + next.id) >= next.askAfterVisits) {
        skipping.clear()
        return {from:step.id, to, question:next.name + ' reached its visit limit. How should it proceed?'}
      }
      const destination = board + '/' + to
      if (next && !next.disabled && !step.disabled && route.measurement?.rework &&
          next.maxReworkAttempts != null && decisions.has(destination)) {
        const used = attempts.get(destination) || 0
        if (used >= next.maxReworkAttempts) {
          skipping.clear()
          return {from:step.id, to, question:next.name + ' reached its automatic rework limit. Allow one more attempt?'}
        }
        attempts.set(destination, used + 1)
      }
      if (next && visits >= maxVisits) {
        visits = 0
        skipping.clear()
        return {from:step.id, to, question:'This card reached the board’s step visit limit. Allow more visits?'}
      }
      return null
    }
    return {enter, decide}
  }
  return {entry, skipRoute, create}
})()
