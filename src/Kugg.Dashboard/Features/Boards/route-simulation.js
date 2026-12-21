// Both test-card views follow the board's routes without running members. Keep their
// decisions together and leave movement, handoff loading and rendering to each view.
const RouteSimulation = (() => {
  const entry = board => board.columns.find(c => c.triggers?.some(t => t.source === 'dashboard'))?.steps[0] || board.start
  const skipRoute = step => step.whenDisabled ? step.routes.find(r => r.outcome === step.whenDisabled)
    : step.routes.length === 1 ? step.routes[0] : null

  function create() {
    const decisions = new Map(), skipping = new Set()
    function enter(board, step) {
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
    function decide(board, step, route, next, automatic, repeated = false) {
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
      return null
    }
    return {enter, decide}
  }
  return {entry, skipRoute, create}
})()
