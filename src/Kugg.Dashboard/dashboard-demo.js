const layout = /* template-layout */{}
const contextLogs = new Map()
export const demoFile = (path) => contextLogs.get(path) || ({
  'spec.md': `# Spec: Present factory progress clearly

## Summary
- Show the status of every factory round clearly.
- Make acceptance criteria easy to scan.
- Block merge when the gate is red.

## Context
The factory dashboard shows jobs, rounds and reports. The spec view should explain what will change and what proof is required.

## User stories
### US-1 Review the scope before starting a build
As a maintainer, I want to read the story and its acceptance criteria together so I can decide whether the builder has enough information.

- AC-1 Find the requirements for a story
  Given a specification with two user stories,
  When I open the first story,
  Then I can read its criteria before the next story begins.
- AC-2 Keep the original wording
  Given a criterion that mentions \`Given/When/Then\`,
  When I read the specification,
  Then the example remains part of the sentence.
- AC-3 A small job shows the scope and criteria agreed at intake.

### US-2 Understand a failed gate
As a maintainer, I want the approval to be explicitly blocked by a failed gate, so that I do not mistake the job for ready.

- AC-4 Approval stays blocked: Given a failed gate, When I open the job, Then I can request rework but cannot approve a merge.
- AC-5 Given a failed gate, When I open the gate report, Then it identifies the failing tests.

## Out of scope
- Editing the spec in place.
- Changing the board's visit limit.

## Assumptions
- The dashboard has no authentication and remains local-only.

## Decisions
D-1 Keep the existing one-page dashboard and add presentation-only demo data — why: no real jobs should be changed by preview mode.
D-2 Use semantic icons and existing theme tokens — why: the preview must match light and dark themes.
`,
  'visit-7/checks.md': `GATE: FAIL

## Summary
- dotnet test demo.slnx **failed** (exit 2)
- Unit tests: 857 passed
- E2E tests: 2 failed
- Protected paths: none changed
- Vulnerable packages: none
- Secrets: none blocking

## Output
- HealthEndpointTests expected the local service to listen on HTTP.
- Both tests received connection refused.
- The failure is environmental, not a unit-test regression.
`,
  'visit-5/acceptance.md': `# Acceptance coverage

## Summary
- 4 of 5 verified.
- AC-2 needs a test for the original wording.

## Acceptance coverage
| AC | Result | Evidence |
| --- | --- | --- |
| AC-1 | verified | tests/dashboard.test.js#storyScope checks that criteria stay with their story. |
| AC-2 | not covered | The rendering test counts clauses but does not check the original sentence. |
| AC-3 | verified | tests/dashboard.test.js#smallJobScope checks the agreed scope and criteria. |
| AC-4 | verified | tests/dashboard.test.js#failedGate checks that approval is blocked. |
| AC-5 | verified | tests/dashboard.test.js#failingTests checks the test names in the gate report. |
`,
  'visit-5/checks.md': `GATE: FAIL

## Summary
- Two live-service health tests failed because no service was running.
- 857 unit tests passed.
`,
  'visit-3/checks.md': `GATE: FAIL

## Summary
- dotnet test could not start in Microsoft.Testing.Platform mode.
- Builder moved the test command to SDK 11-compatible configuration.
`,
  'visit-5/security.md': `VERDICT: PASS

## Summary
- No new package dependency or secret is present.

## Findings
- None.
`,
  'visit-5/code.md': `VERDICT: PASS

## Summary
- The change stays within the dashboard presentation layer.

## Findings
- None.
`,
  'visit-5/test.md': `VERDICT: PASS

## Summary
- New UI behavior needs visual verification.

## Findings
- None.
`,
  'visit-5/observability.md': `VERDICT: PASS

## Summary
- The demo data has no runtime effects.

## Findings
- None.
`,
  'consult-2-architect.md': `## Recommendation
Approve. AC-3 is a layout check: inspection is the honest way to verify it.

## Draft answer
Yes, implement it. Inspection is enough for AC-3.
`,
  'question-2.md': `May the builder implement this specification?

The specification is ready. AC-3 is checked by inspection only: decide whether that is enough.`,
  'response-2.md': 'Yes, implement it. Inspection is enough for AC-3, but name the reviewer who checks it in the report.',
  'instructions-6.md': 'Keep the live-service E2E tests out of this card. Fix the two unit tests that fail on Linux first.',
}[path] || `# Demo report

## Summary
- This is presentation data for previewing the dashboard.

## Checked
- Layout
- Status labels
- Report readability
`)

export function demoBoards() {
  const now = new Date()
  const ago = (minutes) => new Date(now.getTime() - minutes * 60000).toISOString()
  const names = { intake: 'Intake', spec: 'Specification', build: 'Implementation', gate: 'Tests & scans', review: 'Review', approve: 'Approval', merge: 'Merge' }
  const icons = (stepId) => layout.stepDefinitions?.[stepId]?.icons || {}
  const visit = (stepId, n, member) => ({ visit: n, stepId, stepName: names[stepId], icon: icons(stepId)[member] ?? null, parallel: stepId === 'review', workspace: 'dark-factory' })
  // One agent's run in a step visit, with what its CLI reported.
  const run = (stepId, n, member, status, minutes, extra = {}) => ({
    step: member, status,
    started: ago(minutes + 2), ended: status === 'running' ? null : ago(minutes),
    lastEventAt: status === 'running' ? ago(0.5) : ago(minutes),
    models: ['claude-sonnet-5.5'], tokensReported: true,
    inputTokens: 12000, outputTokens: 2800, cacheReadTokens: 400000, cacheWriteTokens: 30000,
    thinkingTokens: 400, costUsd: 0.42, credits: null,
    turns: 9, tool: 'copilot', recent: ['Read spec and implementation files'], workspaceRun: visit(stepId, n, member), log: `logs/visit-${n}-${member}.log`,
    signals: [{sequence: 1, at: ago(minutes), tool: 'view', path: 'spec.md'}], ...extra,
  })
  // A tool runs a command: no model, no tokens, no cost.
  const toolRun = (stepId, n, member, status, minutes, outcome = null) => ({
    step: member, status, tool: 'tool', costNote: 'a tool: no model', outcome,
    started: ago(minutes + 1), ended: status === 'running' ? null : ago(minutes), durationMs: status === 'running' ? null : 60000,
    models: [], tokensReported: false, recent: [], workspaceRun: visit(stepId, n, member), log: `logs/visit-${n}-${member}.log`,
  })
  const flow = (stepId, n, activities, extra = {}) => ({ workspace: 'dark-factory', visit: n, stepName: names[stepId], activities, icons: icons(stepId), ...extra })
  const entered = (minutes, stepId) => ({ at: ago(minutes), text: `Entered ${stepId}`, workspace: 'dark-factory', stepId })
  // How a step's visit ended: the outcome its members chose and where the route sent the card.
  const outcome = (minutes, stepId, result, destination) => ({ at: ago(minutes), text: `${names[stepId]}: ${result}`, workspace: 'dark-factory', stepId, outcome: result, destination })
  const moved = (minutes, stepId, result, destination) => [outcome(minutes, stepId, result, destination), entered(minutes, destination)]
  const built = (n, minutes) => [run('build', n, 'builder', 'done', minutes + 2, { outcome: 'completed' }), toolRun('build', n, 'commit', 'done', minutes, 'completed')]
  const specified = (minutes) => [run('intake', 1, 'intake', 'done', minutes + 4, { outcome: 'ACCEPT' }), run('spec', 2, 'spec-writer', 'done', minutes, { outcome: 'READY_TO_BUILD' })]
  const specifiedEvents = (minutes) => [...moved(minutes + 4, 'intake', 'ACCEPT', 'spec'), ...moved(minutes, 'spec', 'READY_TO_BUILD', 'build')]
  // The five reviewers of one review visit, each with the outcome it chose. Two run on other makers' models,
  // so Insights shows more than one maker: Codex reports tokens but no cost.
  const makers = { security: { tool: 'codex', models: ['gpt-6.2-sol'], costUsd: null }, observability: { models: ['gemini-4-neon'], costUsd: 0.19 } }
  const reviewed = (n, minutes, outcomes) => Object.entries(outcomes).map(([member, result]) => run('review', n, member, 'done', minutes, { outcome: result, ...makers[member] }))
  const passed = { acceptance: 'PASS', security: 'PASS', code: 'PASS', test: 'PASS', observability: 'PASS' }
  const repo = {
    id: 'demo',
    boardId: 'dark-factory', workspaceName: 'Dark Factory',
    name: 'Demo · Orders.Api',
    path: 'F:/Sources/Orders.Api',
    stallWarningSeconds: 300,
    stallTimeoutMinutes: 20,
  }
  // What the board API sends for a card.
  const base = {
    source: 'mcp', sourceCli: 'copilot', tool: 'copilot', branch: 'workspace/dark-factory/003-demo', base: 'main', startedBy: 'Ada Lovelace-Montgomery',
    created: ago(75), updated: ago(1), ended: null, mergeCommit: null,
  }
  const failedFiles = [
    { path: 'spec.md', tone: 'good' },
    { path: 'visit-3/checks.md', tone: 'stop' },
    { path: 'visit-5/checks.md', tone: 'stop' },
    { path: 'visit-7/checks.md', tone: 'stop' },
  ]
  const jobs = [
    {
      job: { ...base, source: 'dashboard', sourceCli: null, id: '008-acceptance-coverage', startedBy: 'Linnea Berg',
        interactions: [{at:ago(46), action:'created', actor:'Ada Lovelace-Montgomery'},
          {at:ago(43), action:'takeover', actor:'Linnea Berg'}, {at:ago(40), action:'answered', actor:'Samira Ek', visit:2}],
        title: 'Verify the requirements before merge',
        type: 'story', stage: 'needs-human',
        note: 'AC-2 has no test that checks the original wording.\n\n**Decision needed.** Should the builder add that test, or is counting the clauses enough?',
        workflow: flow('review', 5, { acceptance: 'ASK', security: 'PASS', code: 'PASS', test: 'PASS', observability: 'PASS' }, { pausedAt: 'review', destination: 'review' }),
        steps: [...specified(40), ...built(3, 30), toolRun('gate', 4, 'checks', 'done', 26, 'PASS'), ...reviewed(5, 6, { ...passed, acceptance: 'ASK' })],
        running: {},
        // The spec was approved in the conversation: its question, the advice asked for and the answer.
        events: [...moved(44, 'intake', 'ACCEPT', 'spec'), outcome(42, 'spec', 'OWNER_APPROVAL_REQUIRED', 'build'),
          { at: ago(42), text: 'Waiting for a response: May the builder implement this specification?' }, { at: ago(41.5), text: 'Asked Architect for advice' },
          { at: ago(41), text: 'Advice from Architect: consult-2-architect.md' }, { at: ago(40), text: 'Human answered: Yes, implement it.' }, entered(40, 'build'),
          ...moved(30, 'build', 'completed', 'gate'), ...moved(26, 'gate', 'PASS', 'review'), outcome(3, 'review', 'ASK', 'needs-human'),
          { at: ago(3), text: 'Waiting for a response: AC-2 has no test that checks the original wording.' }],
      }, live: false, files: [{ path: 'question-2.md', written: ago(42) }, { path: 'consult-2-architect.md', written: ago(41) }, { path: 'response-2.md', written: ago(40) },
        { path: 'spec.md' }, { path: 'visit-5/acceptance.md', tone: 'warn' }],
    },
    {
      job: { ...base, source: 'dashboard', sourceCli: null, id: '001-dashboard-status', title: 'Present factory progress clearly',
        type: 'story', stage: 'needs-human',
        note: 'Tests & scans failed three times: 857 unit tests pass, but 2 live-service E2E tests cannot run without the service.\n\n**Decision needed.** Start the service in the checks, or leave those two tests out here?',
        workflow: flow('build', 8, { builder: 'ASK', commit: 'pending' }, { pausedAt: 'build', destination: 'build' }),
        steps: [run('intake', 1, 'intake', 'done', 70, { outcome: 'ACCEPT' }), ...built(2, 62), toolRun('gate', 3, 'checks', 'done', 58, 'FAIL'),
          ...built(4, 46), toolRun('gate', 5, 'checks', 'done', 42, 'FAIL'), ...built(6, 30), toolRun('gate', 7, 'checks', 'done', 26, 'FAIL'),
          run('build', 8, 'builder', 'done', 12, { outcome: 'ASK' })],
        running: {},
        events: [...moved(70, 'intake', 'ACCEPT', 'build'), ...moved(62, 'build', 'completed', 'gate'), ...moved(58, 'gate', 'FAIL', 'build'),
          ...moved(46, 'build', 'completed', 'gate'), ...moved(42, 'gate', 'FAIL', 'build'),
          { at: ago(33), text: 'Resumed with instructions: Keep the live-service E2E tests out of this card.' }, ...moved(30, 'build', 'completed', 'gate'), ...moved(26, 'gate', 'FAIL', 'build'),
          outcome(12, 'build', 'ASK', 'needs-human'), { at: ago(12), text: 'Waiting for a response: Tests & scans failed three times.' },
          { at: ago(9), text: 'Asked Architect for advice' },
          { at: ago(4), text: 'No advice from Architect: architect was stopped before it gave advice: it ran out of time or went quiet; see logs/consult-architect.log' }],
        actions: [{ id: 'answer', label: 'Send answer' }, { id: 'consult', label: 'Get advice' }, { id: 'cancel', label: 'Cancel card' }],
      }, live: false, files: [...failedFiles, { path: 'instructions-6.md', written: ago(33) }],
    },
    {
      job: { ...base, id: '002-update-package-versions', title: 'Update NuGet package versions',
        type: 'task', stage: 'gate',
        workflow: flow('gate', 4, { checks: 'pending' }),
        steps: [run('intake', 1, 'intake', 'done', 40, { outcome: 'ACCEPT' }), run('spec', 2, 'spec-writer', 'done', 34, { outcome: 'READY_TO_BUILD' }), ...built(3, 22),
          toolRun('gate', 4, 'checks', 'running', 18)],
        running: { checks: ago(19).toString() },
        events: [outcome(38, 'intake', 'ACCEPT', 'spec'), entered(38, 'spec'), outcome(30, 'spec', 'READY_TO_BUILD', 'build'), entered(30, 'build'),
          outcome(20, 'build', 'completed', 'gate'), entered(20, 'gate')],
      }, live: false, files: [{ path: 'spec.md', tone: 'good' }],
    },
    {
      job: { ...base, id: '003-review-accessibility', title: 'Present factory progress clearly',
        type: 'story', stage: 'needs-human',
        note: 'May the builder implement this specification?',
        workflow: flow('spec', 2, { 'spec-writer': 'OWNER_APPROVAL_REQUIRED' }, { pausedAt: 'spec', destination: 'build', rework: 'spec' }),
        steps: [run('intake', 1, 'intake', 'done', 70, { outcome: 'ACCEPT' }), run('spec', 2, 'spec-writer', 'done', 65, { outcome: 'OWNER_APPROVAL_REQUIRED' })], running: {},
        events: [outcome(68, 'intake', 'ACCEPT', 'spec'), entered(68, 'spec'), outcome(62, 'spec', 'OWNER_APPROVAL_REQUIRED', 'build'),
          { at: ago(62), text: 'Waiting for a response: May the builder implement this specification?' }],
      }, live: false, files: [{ path: 'spec.md', tone: 'good' }],
    },
    {
      job: { ...base, sourceCli: 'codex', id: '004-given-when-then', title: 'Make acceptance criteria readable',
        type: 'story', stage: 'build',
        workflow: flow('build', 6, { builder: 'pending', commit: 'pending' }),
        steps: [...specified(50), ...built(3, 40), toolRun('gate', 4, 'checks', 'done', 36, 'PASS'),
          ...reviewed(5, 14, { ...passed, acceptance: 'CHANGES', code: 'CHANGES' }),
          run('build', 6, 'builder', 'running', 8, { recent: ['Add the assertion missing for AC-2'] })],
        running: { builder: ago(8).toString() },
        events: [...specifiedEvents(50), ...moved(40, 'build', 'completed', 'gate'), ...moved(36, 'gate', 'PASS', 'review'), ...moved(12, 'review', 'CHANGES', 'build')],
      }, live: true, files: [{ path: 'spec.md', tone: 'good' }, { path: 'visit-5/acceptance.md', tone: 'warn' }],
    },
    {
      job: { ...base, sourceCli: 'claude', id: '005-review-copy', title: 'Improve review summary and report hierarchy',
        type: 'issue', stage: 'review',
        workflow: flow('review', 5, { acceptance: 'PASS', security: 'PASS', code: 'pending', test: 'PASS', observability: 'PASS' }),
        steps: [...specified(30), ...built(3, 22), toolRun('gate', 4, 'checks', 'done', 20, 'PASS'),
          run('review', 5, 'acceptance', 'done', 17, { outcome: 'PASS' }), run('review', 5, 'security', 'done', 16, { outcome: 'PASS' }),
          run('review', 5, 'code', 'running', 7, { recent: ['Checking report hierarchy and findings'] }),
          run('review', 5, 'test', 'done', 15, { outcome: 'PASS' }), run('review', 5, 'observability', 'done', 12, { outcome: 'PASS' })],
        running: { code: ago(7).toString() },
        events: [...specifiedEvents(30), ...moved(22, 'build', 'completed', 'gate'), ...moved(20, 'gate', 'PASS', 'review')],
      }, live: true, files: [{ path: 'spec.md', tone: 'good' }, { path: 'visit-5/security.md', tone: 'good' }],
    },
    {
      job: { ...base, id: '006-approve-preview', title: 'Ship the factory dashboard preview',
        type: 'task', stage: 'approve',
        workflow: flow('approve', 6, { approver: 'pending' }),
        steps: [...specified(35), ...built(3, 25), toolRun('gate', 4, 'checks', 'done', 22, 'PASS'), ...reviewed(5, 9, passed),
          run('approve', 6, 'approver', 'running', 3, { recent: ['Checking scope, evidence and merge danger'] })],
        running: { approver: ago(3).toString() },
        events: [...specifiedEvents(35), ...moved(25, 'build', 'completed', 'gate'), ...moved(22, 'gate', 'PASS', 'review'), ...moved(9, 'review', 'PASS', 'approve')],
      }, live: true, files: [{ path: 'spec.md', tone: 'good' }],
    },
    {
      job: { ...base, source: 'dashboard', sourceCli: null, id: '007-factory-merged', title: 'Make failed gates impossible to approve',
        type: 'bug', stage: 'merged', mergeCommit: 'd0637b33d8a',
        ended: ago(20), updated: ago(20),
        workflow: flow('merge', 8, {}, { stepName: null }),
        steps: [...specified(66), ...built(3, 60), toolRun('gate', 4, 'checks', 'done', 56, 'PASS'), ...reviewed(5, 40, passed),
          run('approve', 6, 'approver', 'done', 23, { outcome: 'APPROVED' }), toolRun('merge', 7, 'merge', 'done', 20, 'MERGED')],
        running: {},
        events: [...specifiedEvents(66), ...moved(60, 'build', 'completed', 'gate'), ...moved(56, 'gate', 'PASS', 'review'), ...moved(38, 'review', 'PASS', 'approve'),
          ...moved(22, 'approve', 'APPROVED', 'merge'), outcome(20, 'merge', 'MERGED', 'merged'), entered(20, 'merged')],
      }, live: false, files: [{ path: 'spec.md', tone: 'good' }, { path: 'pr.md', tone: 'good' }],
    },
    {
      // An approval with a fixed question: the reports behind it follow the question. An agent is being asked for advice.
      job: { ...base, id: '009-consult-running', title: 'Show the question while an agent advises',
        type: 'bug', stage: 'needs-human',
        note: 'May the builder implement this specification?\n\nThe specification is ready. AC-3 is checked by inspection only: decide whether that is enough.',
        workflow: flow('spec', 2, { 'spec-writer': 'OWNER_APPROVAL_REQUIRED' }, { pausedAt: 'spec', destination: 'build', rework: 'spec' }),
        steps: [run('intake', 1, 'intake', 'done', 20, { outcome: 'ACCEPT' }), run('spec', 2, 'spec-writer', 'done', 12, { outcome: 'OWNER_APPROVAL_REQUIRED' })],
        running: { 'consult-architect': ago(2) },
        events: [...moved(20, 'intake', 'ACCEPT', 'spec'), outcome(10, 'spec', 'OWNER_APPROVAL_REQUIRED', 'build'),
          { at: ago(10), text: 'Waiting for a response: May the builder implement this specification?' }, { at: ago(2), text: 'Asked Architect for advice' }],
        actions: [{ id: 'answer', label: 'Send answer' }, { id: 'rework', label: 'Request changes' }, { id: 'consult', label: 'Get advice' },
          { id: 'cancel', label: 'Cancel card' }, { id: 'stop', label: 'Stop run' }],
      }, live: true, files: [{ path: 'spec.md', tone: 'good' }],
    },
  ]
  const example = jobs.find(entry=>entry.job.id==='001-dashboard-status')
  for (const attempt of example.job.steps.filter(r=>r.tool!=='tool')) {
    const build = attempt.step==='builder'
    const primary = build?'workflow/build':'workflow/intake'
    attempt.skills = build?[primary,'guidelines/ai-native-code']:[primary]
    attempt.promptFiles = ['instructions.md','skills/'+primary+'/SKILL.md']
    const at = seconds => new Date(Date.parse(attempt.started)+seconds*1000).toISOString()
    const trace = [{operation:'read',source:'card',path:'feature.md',at:at(4),end:at(7)}]
    if (build) trace.push(
      {operation:'read',source:'skill',path:'skills/guidelines/ai-native-code/SKILL.md',at:at(12),end:at(14)},
      {operation:'search',source:'tool',at:at(18)},
      {operation:'read',source:'project',path:'src/Kugg.Dashboard/dashboard.html',at:at(24),end:at(30)},
      {operation:'read',source:'project',path:'src/Kugg.Dashboard/DashboardServer.cs',at:at(44),end:at(52)},
      {operation:'write',source:'project',path:'src/Kugg.Dashboard/dashboard.html',at:at(70),end:at(92)},
      {operation:'read',source:'project',path:'src/Kugg.Dashboard/dashboard.html',at:at(100),end:at(106)})
    attempt.context = {saved:true,events:trace.length,opaqueShell:0,reads:build?5:1,searches:build?1:0,firstProjectWriteMs:build?70000:null}
    contextLogs.set(attempt.log.slice(0,-4)+'.context.log',JSON.stringify(trace))
  }
  return { now: now.toISOString(), repos: [{ ...repo, ...layout, jobs }] }
}

export const patch = `diff --git a/src/Kugg.Dashboard/dashboard.html b/src/Kugg.Dashboard/dashboard.html
index 4d5e6a1..c0ffee2 100644
--- a/src/Kugg.Dashboard/dashboard.html
+++ b/src/Kugg.Dashboard/dashboard.html
@@ -455,0 +456,2 @@
+  .spec-prose { max-width: 68ch; }
+  .md .criterion-line { margin: .12em 0; line-height: 1.55; }
diff --git a/src/Kugg.Dashboard/DashboardServer.cs b/src/Kugg.Dashboard/DashboardServer.cs
index 30d9a81..b23b1ff 100644
--- a/src/Kugg.Dashboard/DashboardServer.cs
+++ b/src/Kugg.Dashboard/DashboardServer.cs
@@ -100,6 +100,7 @@
+                "/demo" or "/demo/" => (200, "text/html", Encoding.UTF8.GetBytes(DashboardHtml())),
`

export async function openExample(openDrawer) {
  const example = new URLSearchParams(location.search).get('example')
  const job = { story: '003-review-accessibility', gate: '001-dashboard-status', coverage: '008-acceptance-coverage', retry: '004-given-when-then', review: '005-review-copy' }[example]
  if (example==='context') return openDrawer('demo','001-dashboard-status',null,null,'context')
  if (!job) return
  const report = { gate: 'visit-7/checks.md', coverage: 'visit-5/acceptance.md' }[example]
  await openDrawer('demo', job, document.querySelector(`.card[data-job="${job}"] .open-btn`), report || 'spec.md')
  if (!report) document.getElementById('d-doc').querySelector('.story-title')?.scrollIntoView({ block: 'start' })
}
