'use strict';
(() => {
  const get = id => document.getElementById(id)
  let boards = [], boardId = ''
  let jobReference = new URL(location.href).searchParams.get('job') || '', simulation = null
  // From the board editor: the draft of the board it edits, not the board's files.
  const draftOf = new URL(location.href).searchParams.get('draft') === '1' ? new URL(location.href).searchParams.get('board') : null
  const jobSelect = get('flow-job'), testButton = get('flow-test')
  const graph = get('flow-graph'), details = get('flow-details')
  const status = get('flow-status'), download = get('flow-readme')
  const nodes = new Map(), steps = new Map()
  let model, selected, edges, frame, revision = 0
  const viewport = get('flow-viewport'), inspector = get('inspector'), outline = get('flow-outline')
  const reduced = matchMedia('(prefers-reduced-motion: reduce)')
  const tones = ['#8fb9ff','#b7a1ff','#82ccf9','#67dac7','#9fdeb6','#efba88','#a8b6d2']
  const positions = new Map(), paths = new Map()
  let links = [], worldWidth = 0, worldHeight = 0, zoom = 1, panX = 0, panY = 0
  let fitted = true, paused = reduced.matches, drill, drag
  const cardWidth = 194, cardHeight = 82, stride = 264
  const svgNS = 'http://www.w3.org/2000/svg'
  // Who does the work (the skill and what it may touch) and what the step asks of it.
  function describeAgent(agent) {
    const output = agent.output && 'Result · ' + agent.output + ' (' + (agent.format || 'text') + ')'
    if (agent.action) return ['Runner action · ' + agent.action, output].filter(Boolean).join(' · ')
    return [output, agent.skill && 'Skill: '+agent.skill+(agent.access?' ('+agent.access+')':''), agent.instructions && 'Instructions: '+agent.instructions,
      agent.allowedTools?.length && 'Tools: '+agent.allowedTools.join(', ')].filter(Boolean).join(' · ')
  }
  function element(tag, label = '') {
    const item = document.createElement(tag)
    item.textContent = label
    return item
  }
  function svg(tag, attributes) {
    const item = document.createElementNS(svgNS, tag)
    for (const [name, value] of Object.entries(attributes)) item.setAttribute(name, value)
    return item
  }
  function glyph(name) {
    const icon = element('span')
    icon.className = 'glyph'
    icon.setAttribute('aria-hidden','true')
    if (Object.hasOwn(ICON,name)) {
      const shape = svg('svg',{viewBox:'0 0 24 24',fill:'none',stroke:'currentColor','stroke-width':1.7,'stroke-linejoin':'round','stroke-linecap':'round'})
      shape.innerHTML = ICON[name]
      icon.append(shape)
    } else icon.textContent = name || '◇'
    return icon
  }
  const title = id => steps.get(id)?.name || id
  const handoffBoardId = to => boardId.split('/')[0] + '/' + to.split('/')[1]
  function position(el,x,y,w,h) {
    Object.assign(el.style,{left:x+'px',top:y+'px',width:w+'px',height:h+'px'})
  }
  function project() {
    graph.style.transform = 'translate('+panX+'px,'+panY+'px) scale('+zoom+')'
    get('zoom-level').textContent = Math.round(zoom*100)+'%'
  }
  function fit() {
    if (!viewport.clientWidth || !worldWidth) return
    fitted = true
    zoom = Math.min(1.5,(viewport.clientWidth-24)/worldWidth,(viewport.clientHeight-18)/worldHeight)
    zoom = Math.max(.04,zoom)
    panX = (viewport.clientWidth-worldWidth*zoom)/2
    panY = (viewport.clientHeight-worldHeight*zoom)/2
    project()
  }
  function centerOn(id) {
    const p=positions.get(id)
    if(!p || !viewport.clientWidth) return
    panX=viewport.clientWidth/2-(p.x+cardWidth/2)*zoom
    if(simulation && worldWidth*zoom>viewport.clientWidth)
      panX=Math.max(viewport.clientWidth-worldWidth*zoom,Math.min(0,panX))
    panY=viewport.clientHeight/2-(p.y+cardHeight/2)*zoom
    fitted=false;project()
  }
  function initialCamera(id) {
    fit()
    if(viewport.clientWidth && viewport.clientWidth<640 && zoom<.9) {
      zoom=.95; centerOn(id)
    }
  }
  function magnify(factor,x=viewport.clientWidth/2,y=viewport.clientHeight/2) {
    const next = Math.max(.04,Math.min(3,zoom*factor))
    panX = x-(x-panX)*next/zoom
    panY = y-(y-panY)*next/zoom
    zoom = next; fitted = false; project()
  }
  get('zoom-fit').onclick = fit
  get('zoom-in').onclick = () => magnify(1.25)
  get('zoom-out').onclick = () => magnify(.8)
  viewport.onwheel = e => {
    e.preventDefault()
    const rect = viewport.getBoundingClientRect()
    magnify(Math.exp(-Math.sign(e.deltaY)*.12),e.clientX-rect.left,e.clientY-rect.top)
  }
  viewport.onpointerdown = e => {
    if (e.button !== 0 || e.target.closest('button')) return
    viewport.setPointerCapture(e.pointerId); drag = [e.clientX-panX,e.clientY-panY]
  }
  viewport.onpointermove = e => {
    if (!drag) return
    panX=e.clientX-drag[0]; panY=e.clientY-drag[1]; fitted=false; project()
  }
  viewport.onlostpointercapture = () => { drag=null }
  viewport.onkeydown = e => {
    if (e.key === '0') fit()
    else if (e.key === '+' || e.key === '=') magnify(1.25)
    else if (e.key === '-') magnify(.8)
    else if (e.key.startsWith('Arrow')) {
      panX += ({ArrowLeft:60,ArrowRight:-60}[e.key] || 0)
      panY += ({ArrowUp:60,ArrowDown:-60}[e.key] || 0)
      fitted=false; project()
    } else return
    e.preventDefault()
  }
  new ResizeObserver(() => {if(fitted) fit()}).observe(viewport)
  function showInspector() { inspector.hidden=false }
  get('close-inspector').onclick = () => {
    inspector.hidden=true; (nodes.get(selected) || viewport).focus({preventScroll:true})
  }
  function setRail(open) {
    get('flow-map').classList.toggle('rail-open',open)
    get('rail-toggle').setAttribute('aria-expanded',String(open))
  }
  get('rail-toggle').onclick = () => setRail(!get('flow-map').classList.contains('rail-open'))
  function updateMotion() {
    get('motion').innerHTML = actionIcon(paused ? 'resume' : 'pause')
    get('motion').title = paused ? 'Play route animation' : 'Pause route animation'
    get('motion').setAttribute('aria-label',get('motion').title)
    if (edges) { if(paused) edges.pauseAnimations(); else edges.unpauseAnimations() }
  }
  updateMotion()
  get('motion').onclick = () => {paused=!paused; updateMotion()}
  reduced.addEventListener('change',() => {paused=reduced.matches; updateMotion()})
  // Round the turns while preserving the horizontal tracks between columns.
  function rounded(points) {
    let d = 'M'+points[0].join(' ')
    for (let i=1;i<points.length-1;i++) {
      const [x,y]=points[i], [px,py]=points[i-1], [nx,ny]=points[i+1]
      const r=Math.min(8,(Math.abs(x-px)+Math.abs(y-py))/2,(Math.abs(nx-x)+Math.abs(ny-y))/2)
      d+=' L'+(x+Math.sign(px-x)*r)+' '+(y+Math.sign(py-y)*r)+' Q'+x+' '+y+' '+(x+Math.sign(nx-x)*r)+' '+(y+Math.sign(ny-y)*r)
    }
    return d+' L'+points.at(-1).join(' ')
  }
  function packet(path, tone, duration, repeat) {
    const dot=svg('circle',{r:repeat?3:5,fill:tone})
    dot.append(svg('animateMotion',{path,dur:duration+'s',repeatCount:repeat?'indefinite':'1',fill:'freeze'}))
    return dot
  }
  function drawEdges() {
    if (!edges) return
    edges.replaceChildren(); paths.clear()
    const defs=svg('defs',{})
    // An arrowhead for each colour: WebKit cannot take it from the line.
    const arrows=new Map()
    function arrow(tone) {
      if(!arrows.has(tone)) {
        const id='wire-arrow-'+arrows.size
        const marker=svg('marker',{id,viewBox:'0 0 8 8',refX:7,refY:4,markerWidth:5,markerHeight:5,orient:'auto'})
        const head=svg('path',{d:'M1 1 L7 4 L1 7',fill:'none','stroke-width':1.5})
        head.style.stroke=tone
        marker.append(head);defs.append(marker);arrows.set(tone,'url(#'+id+')')
      }
      return arrows.get(tone)
    }
    edges.append(defs)
    const active=svg('g',{})
    let track=0, selectedTrack=0
    for (const link of links) {
      const a=positions.get(link.from), b=positions.get(link.to)
      if (!a || !b) continue
      const start=[a.x+cardWidth,a.y+cardHeight/2], end=[b.x-4,b.y+cardHeight/2]
      const internal=b.col===a.col && b.y!==a.y
      const back=b.col<a.col || (b.col===a.col && b.y<=a.y), nearby=b.col===a.col+1
      const slot=link.from===selected ? selectedTrack++%6 : track++%6, exit=start[0]+16+slot*3, entrance=end[0]-14-slot*3
      let points, labelX, labelY
      if (link.handoff) {
        const y=b.y-50-slot*5
        points=[start,[exit,start[1]],[exit,y],[entrance,y],[entrance,end[1]],end]
        labelX=(exit+entrance)/2;labelY=y-6
      } else if (internal) {
        const side=b.x+cardWidth+4, trackX=exit+6
        points=[start,[trackX,start[1]],[trackX,end[1]],[side,end[1]]]
        labelX=side-34; labelY=(start[1]+end[1])/2
      } else if (nearby) {
        const x=(start[0]+end[0])/2+(slot-2)*4
        points=[start,[x,start[1]],[x,end[1]],end]
        labelX=(start[0]+end[0])/2; labelY=(start[1]+end[1])/2-9
      } else {
        const y=back ? worldHeight-20-slot*10 : 16+slot*10
        points=[start,[exit,start[1]],[exit,y],[entrance,y],[entrance,end[1]],end]
        labelX=(exit+entrance)/2; labelY=y-6
      }
      const d=rounded(points), lit=link.from===selected || link.handoff
      const path=svg('path',{d,class:'wire'+(back?' return':'')+(lit?' active':''),'marker-end':arrow(lit?a.tone:'var(--line-strong)')})
      path.style.setProperty('--wire-color',a.tone)
      const group=svg('g',{}), tip=svg('title',{})
      tip.textContent=link.label; group.append(tip,path)
      if(lit) {
        if(link.from===selected) paths.set(JSON.stringify([link.to,link.label]),path)
        group.append(packet(d,a.tone,Math.max(1.4,pathLengthEstimate(points)/155),true))
        if(link.label) {
          const label=svg('text',{x:labelX,y:labelY,'text-anchor':'middle',class:'route-label'})
          label.textContent=link.label;group.append(label)
        }
        active.append(group)
      } else edges.append(group)
    }
    edges.append(active); updateMotion()
  }
  function pathLengthEstimate(points) {
    return points.slice(1).reduce((sum,p,i)=>sum+Math.hypot(p[0]-points[i][0],p[1]-points[i][1]),0)
  }
  function selectNode(id) {
    selected=id
    for (const [key,button] of nodes) button.setAttribute('aria-pressed',String(key===id))
    drawEdges()
  }
  function follow(id,outcome,arrive = () => inspect(id,true)) {
    cancelAnimationFrame(frame)
    const path=paths.get(JSON.stringify([id,outcome]))
    if (!path || paused) return arrive()
    const dot=simulation ? svg('g',{'aria-hidden':'true'}) : svg('circle',{r:6,fill:'#fff',stroke:'#9e97ff','stroke-width':3})
    if(simulation) {
      dot.append(svg('rect',{x:-40,y:-10,width:80,height:20,rx:10,fill:'#9be9d3'}))
      const label=svg('text',{'text-anchor':'middle',y:4,fill:'#10231f','font-size':12,'font-weight':650})
      label.textContent='Demo card';dot.append(label)
    }
    edges.append(dot)
    const start=performance.now(), length=path.getTotalLength()
    function move(now) {
      const t=Math.min(1,(now-start)/750), pos=path.getPointAtLength(t*length)
      if(simulation) dot.setAttribute('transform','translate('+pos.x+' '+pos.y+')')
      else {dot.setAttribute('cx',pos.x);dot.setAttribute('cy',pos.y)}
      if(t<1 && !paused) frame=requestAnimationFrame(move)
      else arrive()
    }
    frame=requestAnimationFrame(move)
  }
  function showColumn(map, column) {
    if (!column) return
    details.append(element('p','Column: '+column.name+' · '+(column.file || './board.yaml')))
    if (column.instructions) {
      const file=element('details')
      file.append(element('summary','Column instructions · '+column.instructions),element('pre',map.columnTexts[column.instructions]))
      details.append(file)
    }
  }
  function inspect(id, focus = false) {
    cancelAnimationFrame(frame)
    if (simulation) { showTest(); return }
    if (drill) routes()
    selectNode(id)
    if (focus) { showInspector(); nodes.get(id)?.focus({preventScroll:true}); if(!fitted) centerOn(id) }
    details.replaceChildren(element('h3', title(id)))
    const step = steps.get(id)
    if(step && model.jobs.length) {
      const source=jobSelect.cloneNode(true)
      source.removeAttribute('id');source.value=jobReference
      source.onchange=()=>{jobSelect.value=source.value;jobSelect.onchange()}
      details.append(source)
    }
    const column = model.board.columns.find(c => c.steps.includes(id) || c.states.includes(id))
    showColumn(model,column)
    if (model.history && step) { showJobStep(step); return }
    if (id.startsWith('workspace/')) {
      const [, target, step] = id.split('/')
      const targetId = handoffBoardId(id)
      if (!boards.some(board => board.id === targetId)) {
        details.append(element('p','Destination board unavailable in this workspace.'))
        return
      }
      const open = element('button','Open '+target+(step ? ' / '+step : ' at its starting step'))
      open.onclick = () => chooseBoard(targetId,step)
      details.append(open)
      return
    }
    if (!step) { details.append(element('p','Card state · '+id)); return }
    details.append(element('p', [id, step.models?.length && step.models.join(' → ')].filter(Boolean).join(' · ')))
    if (step.publication) details.append(element('p','Branch publication · ' + step.publication))
    if (step.inputs?.length) details.append(element('p','Inputs · ' + step.inputs.map(id => id.startsWith('result:') ? id.slice(7) : title(id)).join(', ')))
    if (step.instructions) details.append(element('p','Shared step instructions: '+step.instructions))
    if (model.purpose) {
      const purpose = element('details',''), body = element('pre', model.purpose)
      purpose.append(element('summary','What this board is for · '+model.board.instructions), body)
      details.append(purpose)
    }
    if (step.agents[0]?.action) {
      details.append(element('p', describeAgent(step.agents[0])), element('p','Repository · ' + step.repository))
    } else if (step.agents.length) {
      const drillButton=element('button','Explore members ')
      drillButton.insertAdjacentHTML('beforeend',actionIcon('right'))
      drillButton.className='drill'; drillButton.onclick=()=>openAgents(step); details.append(drillButton)
      if (step.repository) details.append(element('p','Repository · '+step.repository))
      details.append(element('strong','Members · '+ step.execution))
      const list = document.createElement('ul')
      for (const agent of step.agents) {
        const item = element('li', agent.id+(describeAgent(agent) ? ' · '+describeAgent(agent) : ''))
        const models = agent.models.length ? agent.models : step.models
        item.append(element('div', 'Model: '+(models.length ? models.join(' → ') : 'inherited from the job')))
        const assigned = [...new Set([...(agent.skill ? [agent.skill] : []), ...(agent.skills || [])])]
        for (const name of [...assigned, ...(agent.references || [])]) {
          const skill = element('details',''), body = element('pre','')
          skill.append(element('summary',(assigned.includes(name)?'Assigned skill · ':'Instruction reference · ')+name),body)
          const board = boardId
          skill.ontoggle = () => {
            if (!skill.open || body.textContent) return
            loadSkill(name,body,board)
          }
          item.append(skill)
        }
        list.append(item)
      }
      details.append(list)
    }
    const heading=element('strong','Routes')
    const before=details.querySelector('.drill')
    details.insertBefore(heading,before)
    const list = document.createElement('ul')
    for (const route of step.routes) {
      const item = element('li',''), button = element('button',route.outcome+' → '+title(route.to))
      button.onclick = () => follow(route.to,route.outcome)
      item.append(button)
      if (route.when) item.append(document.createTextNode(' '+route.when))
      if (route.delaySeconds) item.append(element('div','Wait '+route.delaySeconds+'s before starting the next step'))
      if (route.approval) item.append(element('div',['Approval: '+route.approval.mode, route.approval.question,
        route.approval.onRework && 'Rework → '+title(route.approval.onRework)].filter(Boolean).join(' · ')))
      list.append(item)
    }
    if (step.agents.some(a => !a.action) && !step.routes.some(r=>r.outcome.toUpperCase()==='ASK')) {
      list.append(element('li','ASK → wait in '+questionColumn(step)+'. The answer continues at '+title(step.resumeStep || step.id)+'.'))
    }
    details.insertBefore(list,before)
  }
  function showJobStep(step) {
    const history=model.history
    const runs=history.runs.filter(r=>r.workspaceRun.stepId===step.id)
    const events=history.events.filter(e=>e.stepId===step.id)
    details.append(element('p','Job '+history.id+' · Saved board configuration'))
    if (!runs.length && !events.length) {
      details.append(element('strong','No recorded visit to this step.'))
      const last=history.events.filter(e=>e.text.startsWith('Entered ')).at(-1)
      if(last) details.append(element('p','Last recorded step on this board: '+title(last.text.slice(8))))
    }
    details.append(element('p','Job status: '+(history.decision==='cancelled'?'cancelled':history.stage)+' · '+history.currentBoard))
    for (const run of runs) {
      const section=element('section');section.className='trace-visit'
      const agent=step.agents.find(a=>a.id===run.step)
      section.append(element('strong',run.step+' · '+run.status),element('small',[
        'Visit '+run.workspaceRun.visit,new Date(run.started).toLocaleString(),run.models.join(', ') || run.tool,
        run.costUsd!=null && '$'+run.costUsd.toFixed(2)].filter(Boolean).join(' · ')))
      if(agent) {
        section.append(element('p',describeAgent(agent)))
        for(const name of [...agent.skills,...agent.references]) {
          const source=element('details'), body=element('pre')
          source.append(element('summary',(agent.skills.includes(name)?'Assigned skill · ':'Instruction reference · ')+name),body)
          source.ontoggle=()=>{if(source.open && !body.textContent) loadSkill(name,body,boardId)}
          section.append(source)
        }
      }
      if(run.report) {
        const link=element('a','Read visit report ')
        link.insertAdjacentHTML('beforeend',actionIcon('external'))
        link.href='/api/file?'+new URLSearchParams({repo:history.origin,path:history.id+'/'+run.report})
        link.target='_blank';link.rel='noopener';section.append(link)
      }
      details.append(section)
    }
    for(const event of events) {
      const route=event.outcome && {outcome:event.outcome,to:event.destination}
      const time=new Date(event.at).toLocaleTimeString()+' · '
      if(!route) {details.append(element('p',time+event.text));continue}
      details.append(element('strong',time+route.outcome))
      const next=history.events.slice(history.events.indexOf(event)+1).find(e=>e.text.startsWith('Entered ') ||
        e.text.startsWith('Transferred from ') || e.text==='Cancelled by user' || e.text.startsWith('Failed in '))
      details.append(element('p','Configured destination: '+route.to))
      if(next) details.append(element('p',next.text))
    }
  }

  // A card made on the dashboard enters the column whose triggers list it: there the test card starts too.

  function startTest() {
    simulation={origin:boardId,step:RouteSimulation.entry(model.board),visited:new Set([boardId]),trail:[],auto:false,routes:RouteSimulation.create()}
    testButton.textContent='Exit test'
    get('flow-source').hidden=get('flow-view').hidden=true
    routes();enterTest()
  }
  testButton.onclick=()=>{if(simulation) chooseBoard(simulation.origin);else startTest()}

  const questionColumn = step => step.questionColumn || model.board.columns.find(c=>c.steps.includes(step.id))?.name

  function enterTest() {
    const step=steps.get(simulation.step)
    const {skip,problem}=simulation.routes.enter(boardId,step)
    simulation.problem=problem
    if(skip) takeRoute(step,skip)
    else showTest()
  }

  function takeRoute(step,route) {
    const test=simulation
    test.trail.push(model.board.name+' / '+step.name+(step.disabled?' (skipped)':'')+' · '+route.outcome+' → '+route.to)
    const repeated=route.to.startsWith('workspace/') && test.visited.has(handoffBoardId(route.to))
    test.pending=test.routes.decide(boardId,step,route,steps.get(route.to),test.auto,repeated)
    if(test.pending) {
      test.pending.column=questionColumn(step)
      showTest()
    } else moveTest(route.to,route.outcome)
  }

  function showTest() {
    const test=simulation, step=steps.get(test.step)
    const waiting = test.pending?.column
    const state = model.board.columns.find(c => c.name === waiting && c.states.includes('needs-human'))
    const position = state ? 'needs-human' : test.step
    selectNode(position);showInspector()
    for(const [id,node] of nodes) node.classList.toggle('demo-card',id===position && (!waiting || !!state))
    for(const group of graph.querySelectorAll('[data-column]')) group.classList.toggle('waiting',!!waiting && !state && group.dataset.column===waiting)
    if(!fitted) {
      const column = model.board.columns.find(c=>c.name===waiting)
      centerOn(waiting && !state ? column?.steps[0] || column?.states[0] || position : position)
    }
    details.replaceChildren(element('h3','Test this board'),element('p',model.board.name+' / '+(waiting || title(test.step))))
    if(!test.trail.length) {
      const label=element('label'), box=element('input');box.type='checkbox';box.checked=test.auto
      box.onchange=()=>{test.auto=box.checked};label.append(box,document.createTextNode(' Use automatic approvals where allowed'))
      details.append(label)
    }
    const add=(name,fn)=>{const button=element('button',name);button.onclick=fn;details.append(button)}
    if(test.pending) {
      const pending=test.pending
      details.append(element('strong','Waiting for your decision'),element('p',pending.question))
      function answer(to,label) {
        test.trail.push(label+' → '+to);test.pending=null
        test.visited=new Set([boardId])
        moveTest(to,label)
      }
      add('Continue',()=>answer(pending.to,'Continue'))
      if(pending.rework) add('Request changes',()=>answer(pending.rework,'Request changes'))
    } else if(test.problem) details.append(element('strong',test.problem))
    else if(step) {
      details.append(element('strong','Choose the step outcome'))
      for(const route of step.routes) {
        add(route.outcome,()=>takeRoute(step,route))
        if(route.when) details.append(element('small',route.when))
      }
      if(step.agents.some(a => !a.action) && !step.routes.some(r=>r.outcome.toUpperCase()==='ASK')) {
        add('ASK',()=>{
          takeRoute(step,{outcome:'ASK',to:step.resumeStep || step.id,
            approval:{mode:'always',question:'An agent is waiting for an answer in '+questionColumn(step)+'.'}})
        })
        details.append(element('small','An answer continues at '+title(step.resumeStep || step.id)+'.'))
      }
    } else details.append(element('strong','Demo job finished at '+test.step))
    if(test.trail.length) {
      const list=element('ol')
      for(const entry of test.trail) list.append(element('li',entry))
      details.append(element('strong','Demo job history'),list)
      add('Restart test',()=>{boardId=test.origin;simulation=null;load().then(()=>{if(model) startTest()})})
    }
  }

  function moveTest(to,outcome) {
    const test=simulation
    if(to.startsWith('workspace/')) {
      const target=handoffBoardId(to)
      if(!boards.some(b=>b.id===target)) {showTest();details.prepend(element('p','Destination board unavailable: '+to));return}
      details.querySelectorAll('button').forEach(b=>b.disabled=true)
      follow(to,outcome,async ()=>{
        if(test!==simulation) return
        boardId=target;test.visited.add(target);test.step=null
        await load(to.split('/')[2])
      })
      return
    }
    // Disable the old outcome buttons while the demo card travels to its next step.
    details.querySelectorAll('button').forEach(b=>b.disabled=true)
    follow(to,outcome,()=>{
      if(test!==simulation) return
      test.step=to;enterTest()
    })
  }

  function boardColumns() {
    const columns=model.board.columns.map(col=>({...col,items:[...col.steps,...col.states].map(id=>{
      const step=steps.get(id), count=step?.agents.length || 0
      return {id,name:title(id),icon:step?.marker?.icon,state:!step,note:step?.disabled ? 'Off · cards pass through' : (count ? count+' member'+(count===1?'':'s')+(count>1?' · '+step.execution:'') : '') || (step?'Step':'Card state')}
    })}))
    const known=new Set(columns.flatMap(c=>c.items.map(item=>item.id)))
    const missing=[...new Set(links.map(link=>link.to))].filter(id=>!known.has(id))
    for (const [name,ids] of [['Other boards',missing.filter(id=>id.startsWith('workspace/'))],['Destinations',missing.filter(id=>!id.startsWith('workspace/'))]]) {
      if(ids.length) columns.push({name,icon:'job',items:ids.map(id=>({id,name:title(id),note:id.startsWith('workspace/')?'Board handoff':'Card state',state:true}))})
    }
    return columns
  }
  function scene(columns,onPick) {
    nodes.clear();positions.clear()
    const maxRows=Math.max(1,...columns.map(c=>c.items.length))
    worldWidth=(1+Math.max(0,...columns.map((c,i)=>c.columnIndex??i)))*stride
    worldHeight=Math.max(200+maxRows*102,...columns.map(c=>(c.top||0)+130+c.items.length*102))
    graph.style.width=worldWidth+'px';graph.style.height=worldHeight+'px'
    graph.replaceChildren()
    edges=svg('svg',{class:'wires',width:worldWidth,height:worldHeight,'aria-hidden':'true'})
    columns.forEach((col,index)=>{
      const c=col.columnIndex??index
      const tone=col.color && CSS.supports('color',col.color) ? col.color : tones[c%tones.length]
      const x=45+c*stride, height=66+Math.max(1,col.items.length)*102-22, top=col.top ?? (col.boardGroup ? 76 : (worldHeight-height)/2)
      const group=element('div');group.className='group'
      if(col.steps) group.dataset.column=col.name
      group.style.setProperty('--tone',tone)
      position(group,x-14,top,cardWidth+28,height)
      if(col.lane) {
        const label=element('b',col.lane), span=element('i')
        label.className='column-caption';span.className='column-span'
        span.style.width=((col.laneSize-1)*stride+cardWidth+28)+'px'
        group.append(label,span)
      }
      if(col.schedule) {
        const members=col.items.filter(i=>i.kind==='agent' || i.kind==='skill').length
        const box=element('div');box.className='agent-box';box.style.height=(members*102-8)+'px'
        const caption=element('b',col.schedule);caption.className='schedule';box.append(caption);group.append(box)
      }
      if(!col.boardGroup) {
        const head=element('b');head.append(glyph(col.icon),document.createTextNode(col.name));group.append(head)
      }
      graph.append(group)
      col.items.forEach((item,r)=>{
        const y=top+(col.boardGroup ? 20 : 45)+r*102
        const button=element('button');button.className='vertex'+(item.state?' state':'')
        if(item.kind) button.dataset.kind=item.kind
        button.style.setProperty('--tone',tone);button.setAttribute('aria-label',item.label ?? item.name)
        const heading=element('span');heading.className='vertex-title'
        if(item.kind==='step') heading.append(element('em',String(col.sequence)))
        if(item.icon) heading.append(glyph(item.icon))
        heading.append(element('strong',item.name));button.append(heading,element('small',item.note))
        if(item.model) button.append(element('small',item.model))
        button.title=[item.name,item.note,item.model].filter(Boolean).join(' · ')
        position(button,x,y,cardWidth,cardHeight)
        button.onclick=()=>onPick(item.id,true)
        button.onfocus=()=>{
          if(fitted || !viewport.clientWidth) return
          const vx=(x+cardWidth/2)*zoom+panX, vy=(y+cardHeight/2)*zoom+panY
          if(vx<0 || vx>viewport.clientWidth || vy<0 || vy>viewport.clientHeight) {
            panX+=viewport.clientWidth/2-vx; panY+=viewport.clientHeight/2-vy; project()
          }
        }
        positions.set(item.id,{x,y,col:c,tone:getComputedStyle(group).getPropertyValue('--tone').trim()})
        nodes.set(item.id,button)
      })
    })
    graph.append(edges,...nodes.values())
    graph.hidden=false; fit()
  }
  const explorer=get('skill-explorer')
  let explorerRevision=0
  function closeExplorer(){explorer.close()}
  get('explorer-close').onclick=closeExplorer
  explorer.addEventListener('close',()=>{explorerRevision++})

  function skillDocument(board,skill,job,trail) {
    const params=new URLSearchParams({id:board,skill,view:'references'})
    if(job) params.set('job',job)
    for(const path of trail) params.append('file',path)
    return json('/guide/map?'+params)
  }

  function exploreSkill(board,skill,origin,job,first) {
    const entry=skill+'/SKILL.md', cache=new Map()
    if(first)cache.set(entry,first)
    if(!explorer.open)explorer.showModal()
    get('explorer-origin').textContent=origin
    async function visit(trail) {
      const current=++explorerRevision, path=trail.at(-1) || entry
      const heading=get('explorer-title'), crumbs=get('explorer-trail'), branch=get('explorer-links'),
        source=get('explorer-source'), message=get('explorer-status')
      heading.textContent=path.endsWith('/SKILL.md')?path.slice(0,-'/SKILL.md'.length):path.split('/').at(-1)
      heading.tabIndex=-1;heading.focus({preventScroll:true})
      crumbs.replaceChildren()
      const sequence=[entry,...trail]
      sequence.forEach((file,index)=>{
        const label=file.endsWith('/SKILL.md')?file.slice(0,-'/SKILL.md'.length):file.split('/').at(-1)
        if(index)crumbs.append(element('span','›'))
        const crumb=element(index===sequence.length-1?'strong':'button',label)
        crumb.title=file
        if(index<sequence.length-1)crumb.onclick=()=>visit(trail.slice(0,index))
        crumbs.append(crumb)
      })
      message.textContent='Loading references…';branch.replaceChildren();source.textContent=''
      try {
        const doc=cache.get(path) || await skillDocument(board,skill,job,trail)
        if(current!==explorerRevision || !explorer.open)return
        cache.set(path,doc);source.textContent=doc.source;source.scrollTop=0
        message.textContent=doc.path
        for(const ref of doc.references) {
          const crossSkill=ref.path.split('/')[0]!==path.split('/')[0]
          const link=element('button'), label=element('strong',crossSkill?ref.path:ref.path.slice(ref.path.indexOf('/')+1))
          link.append(label,element('small',(crossSkill?'Related skill':'Local file')+' · line '+ref.line))
          if(ref.context)link.append(element('span',ref.context))
          link.onclick=()=>{
            const ancestor=sequence.indexOf(ref.path)
            visit(ancestor<0?[...trail,ref.path]:trail.slice(0,ancestor))
          }
          branch.append(link)
        }
        if(!doc.references.length)branch.append(element('p','No local file references found in this document.'))
      } catch(error) {
        if(current!==explorerRevision)return
        message.textContent=error.message
        const retry=element('button','Try again');retry.onclick=()=>visit(trail);branch.append(retry)
      }
    }
    visit([])
  }

  function loadSkill(skill, body, board, openNow=false, context) {
    const job=jobReference, origin=context || get('flow-title').textContent
    const button=element('button','Explore references')
    body.before(button);body.textContent='Loading…'
    let document
    button.onclick=()=>exploreSkill(board,skill,origin,job,document)
    skillDocument(board,skill,job,[]).then(doc=>{
      document=doc;body.textContent=doc.source
      button.textContent='Explore references ('+doc.references.length+')'
      if(openNow && body.isConnected && !inspector.hidden && !explorer.open)button.click()
    }).catch(error=>{body.textContent=error.message})
  }
  function openAgents(step) {
    cancelAnimationFrame(frame); drill=step.id;inspector.hidden=true
    const root='step:'+step.id
    const memberSkills = a => [...new Set([...(a.skill?[a.skill]:[]), ...(a.skills||[])])]
    const files=[...new Set(step.agents.flatMap(memberSkills))]
    const agents=step.agents.map(a=>({id:'agent:'+a.id,name:a.id,icon:a.icon,note:describeAgent(a)}))
    const columns=[{name:'Step',icon:'job',items:[{id:root,name:title(step.id),icon:step.marker?.icon,note:step.execution}]},
      {name:'Members',icon:'reviewer',items:agents}]
    if(files.length) columns.push({name:'Skills',icon:'spec',items:files.map(name=>({id:'skill:'+name,name,note:'Skill source'}))})
    links=[]
    step.agents.forEach((agent,i)=>{
      links.push({from:step.execution==='sequential' && i ? agents[i-1].id : root,to:agents[i].id,label:''})
      for(const name of memberSkills(agent)) links.push({from:agents[i].id,to:'skill:'+name,label:''})
    })
    get('flow-title').textContent=title(step.id)
    get('flow-crumb').textContent=model.board.name+' / '+step.execution
    get('flow-back').hidden=false
    scene(columns,(id)=>{
      if(id===root) {inspect(step.id,true);return}
      cancelAnimationFrame(frame);selectNode(id);showInspector()
      const agent=step.agents.find(a=>'agent:'+a.id===id)
      if(agent) {
        details.replaceChildren(element('h3',agent.id),element('p',describeAgent(agent)),
          element('strong','Model'),element('p',(agent.models.length?agent.models:step.models).join(' → ') || 'Inherited from the job'))
        showColumn(model,model.board.columns.find(c=>c.steps.includes(step.id)))
        if(step.instructions) details.append(element('p','Shared step instructions: '+step.instructions))
        const assigned = memberSkills(agent)
        if(assigned.length) details.append(element('strong','Skills'))
        for(const name of assigned) {
          const button=element('button',name);button.onclick=()=>nodes.get('skill:'+name).click();details.append(button)
        }
      } else {
        const name=id.slice('skill:'.length), body=element('pre')
        details.replaceChildren(element('h3','Skill source'),element('p',name),body);loadSkill(name,body,boardId,true)
      }
    })
    selectNode(root);initialCamera(root)
  }
  get('flow-back').onclick=()=>{const id=drill; routes();inspect(id,true)}
  async function overview() {
    cancelAnimationFrame(frame)
    const current=revision, rootBoard=boardId, maps=new Map([[boardId,model]])
    drill=null;inspector.hidden=true;get('flow-back').hidden=true
    setStructureLegend(true);graph.classList.add('skill-board')
    get('flow-title').textContent=model.board.name
    get('flow-crumb').textContent=boards.find(b=>b.id===boardId).repository+' / Board & skills'
    const menuButton=[...outline.children].find(b=>b.dataset.board===boardId)
    menuButton.querySelector('strong').textContent=model.board.name
    get('flow-view').textContent='Workflow routes';get('flow-view').onclick=routes
    for(const step of model.steps) steps.set(step.id,step)
    const errors=new Map()
    // A board can route to itself, or several steps can reach the same board.
    for(const map of maps.values()) {
      if(jobReference) break
      const targets=new Set(map.steps.flatMap(s=>s.routes.filter(r=>r.to.startsWith('workspace/')).map(r=>handoffBoardId(r.to))))
      await Promise.all([...targets].filter(id=>!maps.has(id) && !errors.has(id)).map(async id=>{
        try {maps.set(id,await json('/guide/map?'+new URLSearchParams({id,view:'structure'})))}
        catch(err) {errors.set(id,err.message)}
      }))
      if(current!==revision || !graph.classList.contains('skill-board')) return
    }
    const columns=[],actions=new Map(),key=(...parts)=>JSON.stringify(parts)
    links=[]
    let top=76
    for(const [board,map] of maps) {
      const offset=columns.length, root=key(board), lookup=new Map(map.steps.map(s=>[s.id,s]))
      const openStep=id=>{
        if(board===rootBoard){routes();inspect(id,true)}
        else {boardId=board;const url=new URL(location.href);url.searchParams.set('board',board);history.replaceState(null,'',url);load(id)}
      }
      columns.push({name:map.board.name,boardGroup:true,columnIndex:0,top,items:[{id:root,name:map.board.name,note:map.steps.length+' steps',kind:'board'}]})
      actions.set(root,()=>openStep(map.board.start))
      for(const col of map.board.columns) for(const id of col.steps) {
        const step=lookup.get(id), sid=key(board,id), n=step.agents.length
        const items=[{id:sid,name:step.name,note:col.name,icon:step.marker?.icon,kind:'step'}]
        const index=columns.length-offset
        columns.push({name:step.name,sequence:index,columnIndex:index,top,boardGroup:true,items,color:col.color,
          lane:col.steps[0]===id?col.name:null,laneSize:col.steps.length,
          schedule:n>1?(step.execution==='parallel'?'Parallel':'Sequential')+' · '+n+' members':null})
        if(id===map.board.start) links.push({from:root,to:sid,label:'Start'})
        actions.set(sid,()=>openStep(id))
        for(const [i,agent] of step.agents.entries()) {
          if (agent.action) {
            const node=key(board,id,agent.id,null)
            items.push({id:node,name:agent.action,note:'Runner action',kind:'agent'})
            links.push({from:sid,to:node,label:''})
            actions.set(node,()=>openStep(id))
            continue
          }
          const assigned = [...new Set([...(agent.skill?[agent.skill]:[]), ...(agent.skills||[])])]
          for(const skill of assigned.length && assigned.length<=3?assigned:[null]) {
            const node=key(board,id,agent.id,skill), path=skill?'./skills/'+skill+'/SKILL.md':agent.instructions||step.instructions||col.instructions
            const models=(agent.models.length?agent.models:step.models).join(' → ') || 'Inherit job model'
            const label=[skill,step.name,agent.id,map.board.name].filter(Boolean).join(' · ')
            items.push({id:node,name:skill || agent.id,label,note:(step.execution==='sequential' && n>1?(i+1)+'. ':'')+(assigned.length>3?'View '+assigned.length+' skills →':agent.id),model:models,kind:skill?'skill':'agent'})
            links.push({from:sid,to:node,label:''})
            actions.set(node,()=>{
              details.replaceChildren(element('h3',skill || agent.id),element('p',map.board.name+' / '+step.name+' / '+agent.id),
                ...(path?[element('p',path)]:[]),element('strong','Configured model'),element('p',models))
              if(agent.access || agent.allowedTools?.length) details.append(element('p',[agent.access && 'Access: '+agent.access, agent.allowedTools?.length && 'Tools: '+agent.allowedTools.join(', ')].filter(Boolean).join(' · ')))
              if(skill){const body=element('pre');details.append(body);loadSkill(skill,body,board,true,[map.board.name,step.name,agent.id].join(' / '))}
              showColumn(map,col)
              if(step.instructions && step.instructions!==path) details.append(element('p','Shared step instructions: '+step.instructions))
              if(!skill && assigned.length) {
                for(const name of assigned) {
                  const disclosure=element('details'), body=element('pre')
                  disclosure.append(element('summary',name),body)
                  disclosure.ontoggle=()=>{if(disclosure.open && !body.textContent) loadSkill(name,body,board)}
                  details.append(disclosure)
                }
              }
              if(agent.references.length) {
                details.append(element('strong','References from '+agent.id+' instructions'))
                for(const name of agent.references) {
                  const button=element('button',name)
                  button.onclick=()=>exploreSkill(board,name,agent.instructions,jobReference)
                  details.append(button)
                }
              }
              showInspector()
            })
          }
        }
        for(const r of step.routes.filter(r=>r.to.startsWith('workspace/'))) {
          const target=handoffBoardId(r.to), dest=maps.get(target), node=key(board,id,'@route',r.outcome)
          const stepId=r.to.split('/')[2] ?? dest?.board.start
          const entry=dest?.steps.find(s=>s.id===stepId)
          items.push({id:node,name:r.to.slice(10),note:r.outcome,kind:'handoff'})
          links.push({from:sid,to:node,label:''})
          const next=entry && key(target,entry.id)
          if(next) links.push({from:node,to:next,label:r.outcome,handoff:true})
          actions.set(node,()=>{
            details.replaceChildren(element('h3',r.outcome+' → '+r.to.slice(10)),element('p',r.when||''))
            if(entry) {
              const visit=element('button','Follow to '+dest.board.name)
              visit.onclick=()=>follow(next,r.outcome,()=>{
                selectNode(next);centerOn(next);nodes.get(next)?.focus({preventScroll:true})
                details.replaceChildren(element('h3',dest.board.name),element('p','Enters at '+entry.name))
                const explore=element('button','Explore '+entry.name);explore.onclick=()=>actions.get(next)?.();details.append(explore)
              })
              details.append(visit)
            } else details.append(element('p',errors.get(target)||(dest?'Destination step unavailable: '+stepId:'Destination is outside this snapshot.')))
            showInspector()
          })
        }
      }
      top+=150+Math.max(...columns.slice(offset).map(c=>c.items.length))*102
    }
    scene(columns,id=>{selectNode(id);actions.get(id)?.()})
    selectNode(key(rootBoard));initialCamera(key(rootBoard))
    if((maps.size>1 || zoom<.64) && viewport.clientWidth){zoom=.85;panX=10;panY=10;fitted=false;project()}
    status.textContent='';download.disabled=false
  }
  function setStructureLegend(visible) {
    document.querySelector('.structure-key').hidden=!visible
    for(const label of document.querySelectorAll('.route-key')) label.hidden=visible
  }
  function routes() {
    setStructureLegend(false)
    get('flow-view').textContent='Board & skills';get('flow-view').onclick=overview;graph.classList.remove('skill-board')
    drill=null; inspector.hidden=true;get('flow-back').hidden=true
    for(const step of model.steps) steps.set(step.id,step)
    links=[]
    for(const step of model.steps) for(const route of step.routes) {
      links.push({from:step.id,to:route.to,label:route.outcome})
      if(route.approval?.onRework) links.push({from:step.id,to:route.approval.onRework,label:'Rework'})
    }
    scene(boardColumns(),inspect)
    get('flow-title').textContent=model.board.name
    get('flow-crumb').textContent=boards.find(b=>b.id===boardId).repository+' / Flow map'
    status.textContent=''
    inspect(model.board.start); initialCamera(model.board.start)
    if(simulation && zoom<.85) {zoom=.85;centerOn(simulation.step)}
    download.disabled=false
  }
  async function json(url) {
    const response = await fetch(url)
    if (!response.ok) throw Error(await response.text() || 'Could not read workspace.')
    return response.json()
  }
  function reset() {
    testButton.hidden=true;get('flow-source').hidden=true; get('flow-view').hidden=true; inspector.hidden=true; get('flow-back').hidden=true; get('flow-edit').hidden=true; worldWidth=0; get('flow-title').textContent='Flow map';get('flow-crumb').textContent='Workspace'
    ++revision
    cancelAnimationFrame(frame)
    model = null; edges = null; selected = null
    download.disabled = true; graph.hidden = true
    graph.replaceChildren(); details.replaceChildren(); nodes.clear(); steps.clear()
    return revision
  }
  function configurationQuery() {
    const params=new URLSearchParams({id:boardId})
    if(jobReference) params.set('job',jobReference)
    else if(boardId===draftOf) params.set('draft','1')
    return params
  }
  async function load(stepId) {
    const current = reset()
    for(const button of outline.children) button.setAttribute('aria-pressed',String(button.dataset.board===boardId))
    status.textContent = 'Reading workspace files…'
    try {
      const response = await json('/guide/map?'+configurationQuery())
      if (revision !== current) return
      model = response
      if(stepId && !model.steps.some(s=>s.id===stepId)) throw Error('Destination step unavailable: '+stepId)
      if(simulation && !simulation.step) {
        simulation.step=stepId ?? model.board.start
      }
      jobSelect.replaceChildren(new Option('Configuration',''))
      for (const job of model.jobs) jobSelect.add(new Option('Job '+job.id+' · '+job.title,job.reference))
      jobSelect.value=jobReference
      get('flow-source').hidden=!!simulation
      get('flow-edit').href='/?'+new URLSearchParams({board:boardId})+'#view-editor'
      get('flow-edit').hidden=!!simulation
      testButton.hidden=!!jobReference
      get('flow-view').hidden=!!simulation
      if (simulation || jobReference || stepId) {
        routes()
        if (simulation) enterTest()
        else inspect(steps.has(stepId) ? stepId : model.board.start,true)
      } else if (draftOf) routes()
      else overview()
    } catch (err) {
      if (current !== revision) return
      status.textContent = err.message
      if(simulation) testButton.hidden=false
    }
  }
  async function discover() {
    const current = reset(), requested = new URL(location.href).searchParams.get('board') || boardId
    outline.replaceChildren(); status.textContent = 'Finding workspaces…'
    try {
      const discovered = await json('/guide/map')
      if (current !== revision) return
      const scope = new URL(location.href).searchParams.get('scope')
      boards=scope ? discovered.filter(board=>board.id.split('/')[0]===scope) : discovered
      for (const board of boards) {
        const button=element('button')
        button.dataset.board=board.id
        button.append(element('strong',board.workspace),element('small',board.repository))
        button.onclick=()=>chooseBoard(board.id)
        outline.append(button)
      }
      boardId=boards[0]?.id || ''
      if (!boards.length) { status.textContent = 'Make a board in Settings › Boards to see its flow here.'; return }
      const query = new URL(location.href).searchParams
      if (!requested && query.has('repoId')) {
        const local=boards.find(b=>b.id.split('/')[0]===query.get('repoId'))
        if (!local) {boardId='';status.textContent='Choose a board from the menu.';return}
        boardId=local.id
      }
      if (!requested && query.has('workspace')) {
        const matches = boards.filter(b => b.workspace === query.get('workspace') && b.repository === query.get('repo'))
        if (matches.length !== 1) {
          boardId=''; status.textContent = 'Select the workspace for this checkout.'; return
        }
        boardId = matches[0].id
      }
      if (requested) {
        boardId = requested
        if (!boards.some(b=>b.id===requested)) {boardId='';status.textContent = 'This workspace is unavailable. Select another board.'; return}
      }
      await load()
    } catch (err) { if (current === revision) status.textContent = err.message }
  }
  function chooseBoard(id,stepId) {
    simulation=null;testButton.textContent='Test this board';jobReference='';boardId=id
    const url = new URL(location.href); url.searchParams.set('board', boardId)
    url.searchParams.delete('job');history.replaceState(null,'',url); setRail(false); load(stepId)
  }
  jobSelect.onchange=()=>{
    jobReference=jobSelect.value
    const url=new URL(location.href)
    if(jobReference) url.searchParams.set('job',jobReference)
    else url.searchParams.delete('job')
    history.replaceState(null,'',url);setRail(false);load(steps.has(selected)?selected:null)
  }
  get('flow-reload').onclick = ()=>{simulation=null;testButton.textContent='Test this board';discover()}
  download.onclick = async () => {
    try {
      const params=configurationQuery();params.set('format','readme')
      const response = await fetch('/guide/map?'+params)
      if (!response.ok) throw Error(await response.text())
      const file = URL.createObjectURL(await response.blob())
      const link = document.createElement('a')
      link.href = file
      link.download = 'README.md'
      link.click()
      setTimeout(() => URL.revokeObjectURL(file),1000)
    } catch (error) { status.textContent = error.message }
  }
  discover()
})()
