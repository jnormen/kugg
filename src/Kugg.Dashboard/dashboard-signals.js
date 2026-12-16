// Insights overlays the dashboard's polled run records on the published board network.
const FactorySignals = (() => {
  let overview
  const key = (...parts) => JSON.stringify(parts)
  const leaf = path => path.split(/[\\/]/).filter(Boolean).at(-1) || path
  const clean = path => path.replaceAll('\\', '/').replace(/^\.\//, '')
  const resource = path => key('file', clean(path))
  const step = (board, id) => key('step', board, id)
  const member = (board, id, name) => key('member', board, id, name)
  const node = (id, label) => ({id, label})
  const nodeTones={Board:'--accent',Column:'--good',Step:'--t-task',Agent:'--attn',File:'--t-story',Other:'--muted'}
  const states={
    fail:{label:'Failed',tone:'--stop'},
    lost:{label:'No contact',tone:'--signal-contact'},
    ask:{label:'Needs you',tone:'--signal-human'},
    cli:{label:'Waiting for CLI',tone:'--warn'},
    runner:{label:'Waiting for runner',tone:'--signal-runner'},
    pr:{label:'Waiting for PR',tone:'--signal-runner'},
    stopped:{label:'Stopped',tone:'--muted'},
    resume:{label:'Interrupted',tone:'--muted'},
  }
  // An assignment survives a lost connection. Only the server can release it.
  function signalKind(job,live,time){
    if(job.ended||['done','merged','rejected'].includes(job.stage))return null
    if(job.stage==='failed')return 'fail'
    if(job.stage==='needs-human'||prNeedsHuman(job))return 'ask'
    if(awaitingCli(job))return 'cli'
    if(job.stage==='stopped'||(!live&&(job.stoppedByOwner||STOPPED_BY_OWNER.test(job.events?.at(-1)?.text||''))))return 'stopped'
    if(waitingForRunner(job))return 'runner'
    if(time>=FactoryRunners.contactDeadline(job.assignment))return 'lost'
    if(prIsWaiting(job))return 'pr'
    return live?'active':'resume'
  }
  const cssTone=tone=>tone.startsWith('--')?'var('+tone+')':tone
  // A file access is drawn agent → file; the tool that read it stays in the text.
  const trail=r=>{const labels=r.path.map(n=>n.label);if(r.tool&&r.path.length>1)labels.splice(-1,0,r.tool);return labels.join(' → ')}
  function observations(job, board) {
    const records = []
    for (const run of job.steps || []) {
      const visit = run.workspaceRun, owner = visit?.workspace || board
      const id = visit?.stepId || run.step
      const stage = node(step(owner, id), visit?.stepName || id)
      const agent = node(member(owner, id, run.step), run.agent || run.step)
      const attempt = key(owner, run.started, run.log, run.step, visit?.visit)
      const add = (seq, at, path, tool) => records.push({id:key(attempt, seq), owner, start:seq==='start', time:Date.parse(at), path, tool})
      add('start', run.started, [stage, agent])
      for(const path of run.promptFiles||[])
        add('prompt:'+path,run.started,[agent,{...node(resource(path),leaf(path)),path,boardFile:true}])
      if(run.workspaceTool)add('tool',run.started,[agent,node(key('tool',run.workspaceTool),run.workspaceTool)])
      for (const event of run.signals || []) {
        // The agent's own tools (Read, Grep, shell) are not part of the board: only the file they reached is.
        const path = event.path ? [agent, {...node(resource(event.path), leaf(event.path)), path:event.path,boardFile:event.boardFile}]
          : [agent, node(key('tool', event.tool), event.tool)]
        add(event.sequence, event.at, path, event.path ? event.tool : undefined)
      }
    }
    const previousStep=new Map()
    for (const event of job.events || []) {
      const owner=event.workspace||board
      if(event.outcome && event.stepId)previousStep.set(owner,event.stepId)
      if(event.stepId && event.text==='Entered '+event.stepId && previousStep.has(owner)){
        const from=previousStep.get(owner),to=event.stepId
        if(from!==to)records.push({id:key('route',owner,event.at,from,to),owner,time:Date.parse(event.at),
          path:[node(step(owner,from),from),{...node(step(owner,to),to),entered:to}]})
        previousStep.delete(owner)
      }
      const handoff = /^Transferred from (\S+) to (\S+)$/.exec(event.text)
      if(handoff && event.workspace===handoff[2]){
        const from=previousStep.get(handoff[1])
        const origin=from?node(step(handoff[1],from),from):node(key('board',handoff[1]),handoff[1])
        previousStep.delete(handoff[1])
        records.push({id:key('transfer',event.at,handoff[1],handoff[2]),owner:handoff[1],target:handoff[2],
          time:Date.parse(event.at),path:[origin,node(key('board',handoff[2]),handoff[2])]})
      }
      const saved = /^Remembered for future cards: (memory\/.+\.md)$/.exec(event.text)
      if (!saved) continue
      const origin = event.stepId ? node(step(owner, event.stepId), event.stepId) : node(key('board',owner), owner)
      records.push({id:key('memory',event.at,saved[1]),owner,time:Date.parse(event.at),path:[origin,{...node(resource(saved[1]),leaf(saved[1])),boardFile:true}]})
    }
    return records.filter(r=>Number.isFinite(r.time)).sort((a,b)=>a.time-b.time).slice(-64)
  }

  // The quiet network comes from the board configuration. Card state and recorded events light its connections.
  function network(map, board) {
    const nodes = new Map(), links = new Map()
    function connect(a,b) {
      if(!nodes.has(a.id))nodes.set(a.id,a)
      if(!nodes.has(b.id))nodes.set(b.id,b)
      links.set(key(a.id,b.id),[a.id,b.id])
    }
    const root = {...node(key('board',board),map?.board.name || board),kind:'Board',file:'board.yaml'}
    nodes.set(root.id,root)
    if(map){
      const document=path=>({...node(resource(path),leaf(path)),kind:'File',file:path})
      const file=(parent,path)=>{if(path)connect(parent,document(path))}
      const steps=new Map(map.steps.map(s=>[s.id,{...node(step(board,s.id),s.name),kind:'Step',file:s.file}]))
      file(root,map.board.instructions);file(root,map.configFile);file(root,map.presentationFile)
      for(const col of map.board.columns){
        const column={...node(key('column',board,col.name),col.name),kind:'Column',file:col.file}
        connect(root,column);file(column,col.instructions)
        for(const id of col.steps||[])if(steps.has(id))connect(column,steps.get(id))
        for(const id of col.states||[])connect(column,node(key('state',board,id),id))
      }
      for(const s of map.steps){
        const stage=steps.get(s.id);file(stage,s.instructions)
        for(const a of s.agents){
          const agent={...node(member(board,s.id,a.id),a.name || a.id),kind:'Agent'}
          connect(stage,agent);file(agent,a.instructions)
          const allSkills = [...new Set([...(a.skill?[a.skill]:[]),...(a.skills||[]),...(a.references||[])])]
          for(const skill of allSkills)file(agent,'skills/'+skill+'/SKILL.md')
        }
        for(const route of s.routes||[]){
          for(const target of [route.to,route.approval?.onRework]){
            const dest=steps.get(target)||nodes.get(key('state',board,target))
            if(dest)connect(stage,dest)
          }
        }
      }
      for(const [path,refs] of Object.entries(map.includes||{}))
        for(const ref of refs)file(document(path),ref)
      for(const type of map.cardTypes||[]){
        const typeFile=document('card-types/'+type.id+'.yaml')
        connect(root,typeFile)
        for(const id of type.fields.map(f=>f.fillAt))if(steps.has(id))connect(steps.get(id),typeFile)
        for(const f of type.fields)file(typeFile,f.instructions)
      }
      for(const note of map.memory||[]){
        const memory=document('memory/'+note.id+'.md')
        connect(root,memory)
        const owner=steps.get(note.step)||[...steps.values()].find(s=>s.label===note.step)
        if(owner)connect(owner,memory)
      }
      // Expand only skill documents reached through this configuration. The server's
      // link index can also contain installed skills that this board never assigns.
      for(const n of nodes.values()){
        const path=n.file && clean(n.file)
        if(!path?.startsWith('skills/'))continue
        for(const ref of map.skillFiles?.[path.slice(7)]||[])file(n,'skills/'+ref)
      }
    }
    return {nodes,links}
  }

  // Lay out the published topology once. Live events always resolve back to these same vertices.
  function boardStructure(source,map){
    const repo=repositoryId(source)
    const board=source.workspaceId||source.boardId||source.name
    map ||= {board:{name:source.workspaceName||board,columns:source.columns||[]},
      steps:Object.entries(source.stepDefinitions||{}).map(([id,s])=>({...s,id,agents:(s.agents||[]).map(id=>({id}))}))}
    const base=network(map,board),scope=id=>key(source.id,id)
    const root=key('board',board), files=new Map(),nodes=new Map(),starts=new Map(),transfers=[]
    const children=new Map([...base.nodes.keys()].map(id=>[id,[]]))
    for(const [a,b] of base.links.values())children.get(a).push(b)
    // Allocate each branch an arc proportional to its number of leaves. Cross-links do not move branches.
    const tree=new Map([[root,[]]]),levels=new Map([[root,0]]),sizes=new Map()
    for(const [parent,kids] of tree)for(const child of children.get(parent)){
      if(tree.has(child))continue
      tree.set(child,[]);levels.set(child,levels.get(parent)+1);kids.push(child)
    }
    for(const [id,kids] of [...tree].reverse())sizes.set(id,Math.max(1,kids.reduce((sum,k)=>sum+sizes.get(k),0)))
    const sectors=new Map([[root,[-Math.PI,Math.PI]]]),depth=Math.max(1,...levels.values())
    for(const [id,children] of tree){
      const [from,to]=sectors.get(id),angle=(from+to)/2,level=levels.get(id)
      const radius=level===0?0:.19+.25*(level-1)/Math.max(1,depth-1)
      const n={...base.nodes.get(id),id:scope(id),group:source.id,anchor:id===root,pos:[radius*Math.cos(angle),radius*Math.sin(angle)]}
      nodes.set(n.id,n)
      if(n.file)files.set(clean(n.file),n)
      let start=from
      for(const child of children){
        const end=start+(to-from)*sizes.get(child)/sizes.get(id)
        sectors.set(child,[start,end]);start=end
      }
    }
    // Relax nearby siblings once, keeping the board at the origin while cards run.
    const vertices=[...nodes.values()],gap=Math.min(.13,1.1/Math.sqrt(vertices.length))
    for(let pass=0;pass<24;pass++){
      const cells=new Map()
      for(const n of vertices){
        const cx=Math.floor(n.pos[0]/gap),cy=Math.floor(n.pos[1]/gap)
        for(let x=cx-1;x<=cx+1;x++)for(let y=cy-1;y<=cy+1;y++){
          for(const peer of cells.get(x+','+y)||[]){
            const dx=n.pos[0]-peer.pos[0],dy=n.pos[1]-peer.pos[1],d=Math.hypot(dx,dy)
            if(d>=gap)continue
            const shift=(gap-d)*.32,vx=d?dx/d:1,vy=d?dy/d:0
            n.pos[0]+=shift*vx;n.pos[1]+=shift*vy
            if(!peer.anchor){peer.pos[0]-=shift*vx;peer.pos[1]-=shift*vy}
          }
        }
        const cell=cx+','+cy
        if(!cells.has(cell))cells.set(cell,[])
        cells.get(cell).push(n)
      }
    }
    const extent=[0,1].map(axis=>Math.max(.05,...vertices.map(n=>Math.abs(n.pos[axis]))))
    for(const n of vertices)n.pos=n.pos.map((v,axis)=>.435*v/extent[axis])
    for(const col of map.board.columns)for(const id of col.steps||[])starts.set(scope(step(board,id)),scope(key('column',board,col.name)))
    for(const s of map.steps)for(const route of s.routes||[])for(const dest of [route.to,route.approval?.onRework])
      if(dest?.startsWith('workspace/')){
        const [,to,targetStep]=dest.split('/')
        transfers.push({from:scope(step(board,s.id)),to,targetStep})
      }
    const stateColumns=new Map()
    for(const col of map.board.columns)for(const state of col.states||[])
      if(!stateColumns.has(state))stateColumns.set(state,scope(key('column',board,col.name)))
    return {id:source.id,board,repo,repoName:source.name,label:source.name+' / '+map.board.name,root:scope(root),starts,transfers,nodes,
      stateColumns,
      links:[...base.links.values()].filter(([a,b])=>tree.has(a)&&tree.has(b)).map(([a,b])=>[scope(a),scope(b)]),
      resolve(n,worktree){
        let repoFile=false
        let [kind,path]=JSON.parse(n.id),id=scope(n.id)
        if(kind==='file'){
          path=clean(path)
          for(const prefix of [worktree,source.path].filter(Boolean).map(p=>clean(p).replace(/\/$/,'')+'/')){
            const matches=/^[a-z]:\//i.test(prefix)?path.toLowerCase().startsWith(prefix.toLowerCase()):path.startsWith(prefix)
            if(matches){path=path.slice(prefix.length);break}
          }
          const file=n.boardFile&&files.get(path)
          if(file)return {...file,path}
          repoFile=!n.boardFile && !/^(?:[a-z]:\/|\/)/i.test(path)
          id=repoFile?key('repository-file',repo,path):scope(resource(path))
        }
        if(n.entered&&!nodes.has(id))id=scope(key('state',board,n.entered))
        if(nodes.has(id))return nodes.get(id)
        let hash=0
        for(const c of id)hash=(Math.imul(31,hash)+c.charCodeAt(0))>>>0
        const a=hash*2.3999632297
        return {...n,id,group:source.id,kind:kind==='tool'?'Tool':kind==='file'?'File':kind,
          file:kind==='file'?path:undefined,pos:[.46*Math.cos(a),.46*Math.sin(a)]}
      }}
  }

  // The actual step comes from the card. A configured question or failure column
  // can be the destination even when the step is on a different part of the map.
  function waitingPath(b,card){
    const target=key(b.id,step(b.board,card.step)),column=b.starts.get(target)
    const ids=[b.root]
    if(b.nodes.has(target)){
      if(b.nodes.has(column))ids.push(column)
      ids.push(target)
    }
    const question=key(b.id,key('column',b.board,card.questionColumn))
    const attention=card.kind==='ask' ? b.stateColumns.get('needs-human') ?? question : b.stateColumns.get(card.stage)
    if(b.nodes.has(attention)&&!ids.includes(attention))ids.push(attention)
    return ids
  }

  function createView(host) {
    const legend=Object.entries(nodeTones).map(([label,tone])=>'<span><i style="--tone:var('+tone+')"></i>'+label+'</span>').join('')
    host.innerHTML='<div class="g-legend signal-key" role="group" aria-label="Node colours">'+legend+'</div>'
      +'<div class="signal-viewport"><canvas class="signal-stage" tabindex="0" aria-label="Board network"></canvas>'
      +'<div class="signal-controls"><span class="note" role="status"></span></div>'
      +'<div class="signal-camera"><button class="btn" data-zoom="out" aria-label="Zoom out">'+actionIcon('minus')+'</button><button class="btn" data-zoom="fit" title="Fit all boards" aria-label="Fit all boards">100%</button><button class="btn" data-zoom="in" aria-label="Zoom in">'+actionIcon('plus')+'</button></div>'
      +'<section class="card signal-selection" aria-labelledby="signal-selected-name" hidden></section></div><div class="signal-roster" aria-label="Active cards"></div><div class="signal-alerts" aria-label="Cards needing attention"></div>'
      +'<details class="signal-log"><summary>How to read the map</summary>'
      +'<p>Select a dot to see its connections. Arrows point from the source to the destination. A dashed arrow marks a handoff to another board. Running cards pulse to the agent and back in their card type colour. A one-way pulse and a ring show where work is waiting. The counters and cards below explain each colour. A dotted line means no runner contact for 30 seconds or an expired lease. Check the card before resuming. For a CLI handoff, open the card and copy its command. To explore with the keyboard, focus the map and press Enter.</p></details>'
      +'<details class="signal-log"><summary>Recent activity</summary><ol class="signal-events"></ol></details>'
    const canvas=host.querySelector('canvas'),ctx=canvas.getContext('2d'),status=host.querySelector('[role=status]'),list=host.querySelector('ol')
    const motion=matchMedia('(prefers-reduced-motion: reduce)'),selection=host.querySelector('.signal-selection'),fit=host.querySelector('[data-zoom=fit]')
    let boards=[],lastUpdate=0
    let picked='',points=new Map(),scale=1,panX=0,panY=0
    let records=[],graph,previous,frame,pulses=[],disposed=false,loading=false
    // A running card's live wire: board → column → step → agent, pulsed back and forth while it works.
    let chains=[]
    const beats=new Map(),wireLanes=new Map()
    function offset(tones,tone){
      return tones?.size>1?([...tones].indexOf(tone)-(tones.size-1)/2)*5:0
    }
    let labels=new Set(),signature
    function zoom(factor,x=canvas.clientWidth/2,y=canvas.clientHeight/2){
      const next=Math.max(.2,Math.min(12,scale*factor)),ratio=next/scale
      panX=x-(x-panX)*ratio;panY=y-(y-panY)*ratio;scale=next
      fit.textContent=Math.round(100*scale)+'%';paint()
    }
    function reset(){scale=1;panX=panY=0;fit.textContent='100%';paint()}
    host.querySelector('.signal-camera').onclick=e=>{
      const action=e.target.closest('button')?.dataset.zoom
      if(action==='fit')reset()
      else if(action)zoom(action==='in'?1.4:1/1.4)
    }
    canvas.addEventListener('wheel',e=>{
      e.preventDefault()
      zoom(Math.exp(-Math.max(-200,Math.min(200,e.deltaY*(e.deltaMode===1?16:1)))*.0025),e.offsetX,e.offsetY)
    },{passive:false})
    function inspect(id){
      describe(id);paint()
    }
    let selectionMarkup=''
    function describe(id){
      picked=id||''
      const n=graph?.nodes.get(picked)
      selection.hidden=!n
      if(!n)return
      const name=esc(n.label)
      let markup='<h3 id="signal-selected-name" tabindex="-1">'+name+'</h3>'
      if(n.file)markup+='<code>'+esc(clean(n.file))+'</code>'
      for(const [edges,incoming,title] of [
        [graph.configured,true,'Referenced by'],[graph.configured,false,'References'],
        [graph.observed,true,'Activity from'],[graph.observed,false,'Activity to']
      ]){
        const refs=[]
        for(const edge of edges){
          const [from,to]=graph.links.get(edge)
          if((incoming?to:from)!==id)continue
          refs.push(graph.nodes.get(incoming?from:to))
        }
        if(!refs.length)continue
        const peers=refs.map(ref=>{
          const path=ref.file?clean(ref.file):ref.label
          const label=refs.some(other=>other!==ref && other.label===ref.label)?path:ref.label
          return '<button type="button" data-node="'+esc(ref.id)+'" title="'+esc(path)+'">'+esc(label)+'</button>'
        }).join(', ')
        const arrow=' <b aria-hidden="true">→</b> '
        const activity=edges===graph.observed?'Activity · ':''
        markup+='<div class="signal-refs" role="group" aria-label="'+title+'">'+activity+(incoming?peers+arrow+name:name+arrow+peers)+'</div>'
      }
      if(markup!==selectionMarkup){
        const focusId=selection.contains(document.activeElement)?document.activeElement.dataset.node:null
        selection.innerHTML='<div class="signal-detail">'+markup+'</div>';selectionMarkup=markup
        if(focusId)([...selection.querySelectorAll('button')].find(b=>b.dataset.node===focusId)||selection.querySelector('h3')).focus({preventScroll:true})
      }
    }
    selection.onclick=e=>{
      const button=e.target.closest('button[data-node]')
      if(button){inspect(button.dataset.node);selection.querySelector('h3').focus({preventScroll:true})}
    }
    selection.onkeydown=e=>{
      if(e.key==='Escape'){inspect('');canvas.focus({preventScroll:true})}
    }
    const pointers=new Map()
    let dragged=false,origin
    const locationOf=e=>({x:e.clientX-canvas.getBoundingClientRect().left,y:e.clientY-canvas.getBoundingClientRect().top})
    canvas.onpointerdown=e=>{
      if(e.button!==0)return
      const p=locationOf(e)
      if(!pointers.size){dragged=false;origin=p}
      pointers.set(e.pointerId,p);canvas.setPointerCapture(e.pointerId)
      if(pointers.size>1)dragged=true
    }
    canvas.onpointermove=e=>{
      const old=pointers.get(e.pointerId)
      if(!old)return
      const p=locationOf(e),peer=[...pointers].find(([id])=>id!==e.pointerId)?.[1]
      pointers.set(e.pointerId,p)
      if(Math.hypot(p.x-origin.x,p.y-origin.y)>3)dragged=true
      if(!dragged)return
      if(peer){
        zoom(Math.hypot(p.x-peer.x,p.y-peer.y)/Math.max(1,Math.hypot(old.x-peer.x,old.y-peer.y)),(old.x+peer.x)/2,(old.y+peer.y)/2)
        panX+=(p.x-old.x)/2;panY+=(p.y-old.y)/2
      }else{panX+=p.x-old.x;panY+=p.y-old.y}
      paint()
    }
    canvas.onpointerup=e=>{
      if(!pointers.delete(e.pointerId)||dragged)return
      const p=locationOf(e)
      let nearest='',distance=15
      for(const [id,q] of points){const d=Math.hypot(q.x-p.x,q.y-p.y);if(d<distance){nearest=id;distance=d}}
      inspect(nearest)
    }
    canvas.onlostpointercapture=e=>pointers.delete(e.pointerId)
    canvas.onkeydown=e=>{
      if(e.key==='+'||e.key==='=')zoom(1.4)
      else if(e.key==='-')zoom(1/1.4)
      else if(e.key==='0')reset()
      else if(e.key==='Enter'&&boards.length){inspect(picked||boards[0].root);selection.querySelector('h3').focus({preventScroll:true})}
      else if(e.key==='Escape')inspect('')
      else if(e.key.startsWith('Arrow')){
        panX+=({ArrowLeft:64,ArrowRight:-64}[e.key]||0);panY+=({ArrowUp:64,ArrowDown:-64}[e.key]||0);paint()
      }else return
      e.preventDefault()
    }
    const travelMs=620, fileGlowMs=720
    function schedule(batch, spacing) {
      const start=performance.now()
      batch.forEach((r,i)=>{
        for(let n=1;n<r.path.length;n++){
          const target=r.path[n],file=target.path || (target.kind==='File' && target.file)
          pulses.push({event:r.id,from:r.path[n-1].id,to:target.id,file,tone:r.group?.tone,card:r.target?r.group.short:null,start:start+i*spacing+(n-1)*500})
        }
      })
    }
    function controls(running,waiting){
      const counts=new Map()
      for(const card of waiting)counts.set(card.kind,(counts.get(card.kind)||0)+1)
      status.dataset.live=String(running>0)
      status.dataset.alert=counts.has('fail')?'stop':waiting.length?'warn':''
      const parts=[]
      const counter=(tone,text)=>'<span style="--signal-tone:'+cssTone(tone)+'">'+text+'</span>'
      if(running)parts.push(counter('--good',running+(running===1?' card running':' cards running')))
      for(const [kind,state] of Object.entries(states)){
        const n=counts.get(kind)
        if(!n)continue
        const label=kind==='ask'&&n>1?'need you':state.label[0].toLowerCase()+state.label.slice(1)
        parts.push(counter(state.tone,n+' '+label))
      }
      setHtml(status,parts.join(' ')||'No cards running')
    }
    function cardList(list,cards){
      const focused=list.contains(document.activeElement)?document.activeElement.dataset.card:null
      const html=cards.map(g=>'<button type="button" class="card signal-card" data-card="'+esc(g.id)+'" data-repo="'+esc(g.repoId)+'" data-job="'+esc(g.jobId)+'" style="--signal-tone:'+cssTone(g.tone)+'">'
        +'<strong>'+esc(g.short+' · '+g.title)+'</strong><span>'+esc(g.repoName+' / '+g.boardName+' · '+g.detail)+'</span></button>').join('')
      setHtml(list,html)
      if(focused&&!list.contains(document.activeElement))
        Array.from(list.children).find(el=>el.dataset.card===focused)?.focus({preventScroll:true})
    }
    function rebuild() {
      for(const id of bodies.keys())if(!boards.some(b=>b.nodes.has(id))&&!records.some(r=>r.path.some(n=>n.id===id)))bodies.delete(id)
      graph={nodes:new Map(),links:new Map()}
      labels=new Set()
      graph.handoffs=new Set()
      for(const b of boards){
        for(const n of b.nodes.values()){
          graph.nodes.set(n.id,n)
          if(n.kind==='Board'||n.kind==='Column'||n.kind==='Step')labels.add(n.id)
        }
        for(const [a,c] of b.links)graph.links.set(key(a,c),[a,c])
        for(const route of b.transfers){
          const dest=boards.find(d=>d.id===b.id.split('/')[0]+'/'+route.to)
          if(!dest)continue
          const end=route.targetStep?key(dest.id,step(dest.board,route.targetStep)):dest.root
          if(dest.nodes.has(end) && b.nodes.has(route.from)){const id=key(route.from,end);graph.links.set(id,[route.from,end]);graph.handoffs.add(id)}
        }
      }
      graph.configured=new Set(graph.links.keys())
      graph.observed=new Set()
      for(const record of records){
        for(const n of record.path)if(!graph.nodes.has(n.id))graph.nodes.set(n.id,n)
        for(let i=1;i<record.path.length;i++){
          const a=record.path[i-1].id,b=record.path[i].id
          graph.links.set(key(a,b),[a,b]);graph.observed.add(key(a,b))
        }
      }
      updateTextMap()
      if(picked)describe(graph.nodes.has(picked)?picked:"")
      canvas.setAttribute('aria-label',(boards.length+' boards')+' · '+graph.nodes.size+' nodes · '+graph.links.size+' connections')
      paint()
    }
    let textSignature=''
    function updateTextMap(){
      const nodes=[...graph.nodes.values()],ids=JSON.stringify(nodes.map(n=>[n.id,n.file,n.label]))
      if(ids===textSignature)return
      textSignature=ids
      canvas.replaceChildren(...boards.map(board=>{
        const ul=document.createElement('ul');ul.setAttribute('aria-label',board.label)
        for(const n of nodes.filter(n=>n.group===board.id)){
          const item=document.createElement('li')
          item.textContent=[n.kind,n.label,n.file].filter(Boolean).join(' · ')
          ul.append(item)
        }
        return ul
      }))
    }
    function updateGlobal(groups,structures,now,configVersion,waiting){
      boards=structures
      loading=waiting
      const active=groups.filter(g=>g.kind==='active'),alerts=groups.filter(g=>g.kind!=='active')
      const batch=[]
      for(const g of groups)for(const r of g.records){
        const b=boards.find(b=>b.repo===g.repo && b.board===(r.owner||g.board))
        if(!b)continue
        const dest=r.target&&boards.find(d=>d.repo===g.repo && d.board===r.target)
        if(r.target&&!dest)continue
        const path=r.path.map((n,i)=>i===1&&dest?dest.nodes.get(dest.root):b.resolve(n,g.worktree))
        if(path.some((n,i)=>i&&n.kind==='Tool'&&!b.nodes.has(n.id)))continue
        const start=r.start&&b.starts.get(path[0].id)
        if(start)path.unshift(b.nodes.get(b.root),b.nodes.get(start))
        batch.push({...r,id:key(g.id,r.id),group:g,path})
      }
      chains=[]
      // Share a pulse per state and path, while retaining every card in the list.
      const waitingPaths=new Set()
      for(const g of alerts){
        const b=boards.find(b=>b.id===g.repoId)
        if(!b)continue
        const ids=waitingPath(b,g)
        const label=b.nodes.get(key(b.id,step(b.board,g.step)))?.label || g.stepName
        g.detail=states[g.kind].label+(label?(g.kind==='fail'?' in ':' · ')+label:'')
        const id=key(g.kind,...ids)
        if(waitingPaths.has(id))continue
        waitingPaths.add(id)
        chains.push({key:id,tone:g.tone,ids,lights:[ids.at(-1)],oneWay:true,lost:g.kind==='lost',alert:g.kind==='fail'||g.kind==='lost'})
      }
      for(const g of active)for(const a of g.active){
        const b=boards.find(b=>b.repo===g.repo && b.board===(a.owner||g.board))
        if(!b)continue
        const path=a.path.map(n=>b.resolve(n,g.worktree)),start=b.starts.get(path[0].id)
        path.unshift(b.nodes.get(b.root),...(start?[b.nodes.get(start)]:[]))
        const ids=path.map(n=>n.id)
        chains.push({key:key(g.id,g.tone,...ids),tone:g.tone,ids})
      }
      const wired=new Set(chains.map(c=>c.key))
      // Separate colours even when all the cards share a step and motion is off.
      wireLanes.clear()
      for(const c of chains)for(let i=1;i<c.ids.length;i++){
        const edge=key(c.ids[i-1],c.ids[i])
        if(!wireLanes.has(edge))wireLanes.set(edge,new Set())
        wireLanes.get(edge).add(c.tone)
      }
      for(const id of beats.keys())if(!wired.has(id))beats.delete(id)
      const events=new Map(batch.map(r=>[r.id,r.group.tone]))
      pulses=pulses.filter(p=>p.chain?wired.has(p.chain):events.get(p.event)===p.tone)
      batch.sort((a,b)=>a.time-b.time)
      cardList(host.querySelector('.signal-roster'),active)
      cardList(host.querySelector('.signal-alerts'),alerts)
      const version=JSON.stringify(groups.map(g=>[g.id,g.repoId,g.title,g.kind,g.tone,g.detail,g.step]))
      accept(batch,now,version+configVersion)
      controls(active.length,alerts)
    }
    function accept(batch,now,version){
      const fresh=batch.filter(r=>!previous?.has(r.id) && r.time >= (lastUpdate||now)-3000)
      lastUpdate=now
      previous=new Set(batch.map(r=>r.id))
      const next=version+JSON.stringify(batch.map(r=>r.id))
      if(next!==signature){
        signature=next;records=batch
        schedule(fresh,Math.min(75,900/Math.max(1,fresh.length)))
        list.replaceChildren(...records.slice(-6).reverse().map(r=>{
          const li=document.createElement('li')
          li.textContent=new Date(r.time).toLocaleTimeString()+' · '+(r.group?r.group.repoName+' / '+r.group.boardName+' · '+r.group.short+' · '+r.group.title+' · ':'')+trail(r)
          const file=r.path.at(-1).path
          if(file)li.title=file
          return li
        }))
        rebuild()
      }
    }
    // Keep pulses on the same connection during a resize, a poll or a theme change.
    // Measure distance in each board's own cell, before camera zoom or pan.
    const bodies=new Map()
    let lastStep=0,lastPaint=0
    function settle(coords,time,cellW,cellH){
      const elapsed=Math.max(0,time-lastStep)
      lastStep=Math.max(time,lastStep)
      const radius=.5*Math.hypot(cellW,cellH)
      for(const [id,target] of coords){
        const n=graph.nodes.get(id)
        if(n.anchor)continue
        let b=bodies.get(id)
        if(!b){
          let hash=0
          for(const c of id)hash=(Math.imul(31,hash)+c.charCodeAt(0))>>>0
          b={x:target.x,y:target.y,phase:hash%628/100,rate:.00045+hash%97/97*.0004}
          bodies.set(id,b)
        }
        // Distances are in board space. Give the tiny peripheral dots a wider arc in screen pixels.
        const distance=Math.min(1,Math.hypot(n.pos[0]*cellW,n.pos[1]*cellH)/radius)
        const sway=2.4+5*distance
        const tx=target.x+sway*Math.sin(time*b.rate+b.phase),ty=target.y+sway*Math.cos(time*b.rate*1.31+b.phase*1.7)
        // Time-based easing keeps the same lag across pointer and animation frame rates.
        const follow=-Math.expm1(-elapsed/(22+185*distance))
        b.x+=(tx-b.x)*follow;b.y+=(ty-b.y)*follow
        coords.set(id,{x:b.x,y:b.y})
      }
    }
    // Between pulses the sway needs no more than 30 frames a second.
    function loop(time){
      if(pulses.length||chains.length||pointers.size||time-lastPaint>=32)paint(time)
      else frame=requestAnimationFrame(loop)
    }
    function paint(time=performance.now()){
      cancelAnimationFrame(frame)
      lastPaint=time
      if(disposed||!graph)return
      const w=canvas.clientWidth,ratio=devicePixelRatio
      const h=canvas.clientHeight
      const columns=Math.max(1,Math.min(boards.length,Math.round(Math.sqrt(boards.length*w/Math.max(1,h)*.76))))
      const rows=Math.max(1,Math.ceil(boards.length/columns))
      if(!w||!h)return
      if(canvas.width!==Math.round(w*ratio)||canvas.height!==Math.round(h*ratio)){
        canvas.width=Math.round(w*ratio);canvas.height=Math.round(h*ratio)
      }
      ctx.setTransform(ratio,0,0,ratio,0,0);ctx.clearRect(0,0,w,h)
      const style=getComputedStyle(canvas),color=name=>style.getPropertyValue(name).trim()
      const nodeInks=Object.fromEntries(Object.entries(nodeTones).map(([kind,tone])=>[kind,color(tone)]))
      const accent=nodeInks.Board,text=color('--text'),line=color('--line-strong')
      const coords=new Map(),vertices=[...graph.nodes.values()]
      const inks=new Map()
      const locations=new Map(boards.map((b,i)=>[b.id,i]))
      const cellW=w/columns,cellH=h/rows
      for(const n of vertices){
        const i=locations.get(n.group),[dx,dy]=n.pos
        const row=Math.floor(i/columns),inRow=Math.min(columns,boards.length-row*columns)
        const x=(i%columns+.5+dx)*cellW+(columns-inRow)*cellW/2
        const y=(row+.5+dy)*cellH
        coords.set(n.id,{x:x*scale+panX,y:y*scale+panY})
        inks.set(n.id,nodeInks[n.kind]||nodeInks.Other)
      }
      if(!motion.matches)settle(coords,time,cellW,cellH)
      points=coords
      if(!boards.length){
        ctx.fillStyle=color('--muted');ctx.font='14px system-ui';ctx.textAlign='center'
        ctx.fillText(loading?'Loading the board…':'No boards in this selection',w/2,h/2);ctx.textAlign='start'
      }
      function curve(a,b,t,lane=0){
        const dx=b.x-a.x,dy=b.y-a.y,bow=Math.sin(Math.PI*t)*(.09+lane/Math.max(1,Math.hypot(dx,dy)))
        return {x:a.x+t*dx-bow*dy,y:a.y+t*dy+bow*dx}
      }
      function stroke(a,b,start,end,ink,width,lane=0){
        ctx.beginPath()
        for(let i=0;i<=12;i++){
          const p=curve(a,b,start+(end-start)*i/12,lane)
          if(i)ctx.lineTo(p.x,p.y);else ctx.moveTo(p.x,p.y)
        }
        ctx.strokeStyle=ink;ctx.lineWidth=width;ctx.stroke()
      }
      const neighbors=new Set()
      for(const [id,[a,b]] of graph.links){
        const handoff=graph.handoffs.has(id)
        const selected=picked&&(picked===a||picked===b)
        if(selected){neighbors.add(a);neighbors.add(b)}
        ctx.globalAlpha=selected||handoff ? 1 : .85
        if(handoff)ctx.setLineDash([6,4])
        stroke(coords.get(a),coords.get(b),0,1,selected||handoff?accent:line,selected||handoff?2:1)
        ctx.globalAlpha=1
        if(handoff||selected){
          ctx.setLineDash([])
          const start=coords.get(a),end=coords.get(b),p=curve(start,end,.68),q=curve(start,end,.69)
          ctx.save();ctx.translate(p.x,p.y);ctx.rotate(Math.atan2(q.y-p.y,q.x-p.x))
          ctx.beginPath();ctx.moveTo(6,0);ctx.lineTo(-4,-4);ctx.lineTo(-4,4);ctx.closePath()
          ctx.fillStyle=accent;ctx.fill();ctx.restore()
        }
      }
      const inkOf=tone=>tone?(tone.startsWith('--')?color(tone):tone):accent
      for(const c of chains){
        ctx.globalAlpha=motion.matches?1:.5
        if(c.lost)ctx.setLineDash([2,4])
        for(let i=1;i<c.ids.length;i++){
          const a=coords.get(c.ids[i-1]),b=coords.get(c.ids[i])
          if(a&&b)stroke(a,b,0,1,inkOf(c.tone),2,offset(wireLanes.get(key(c.ids[i-1],c.ids[i])),c.tone))
        }
        if(c.lost)ctx.setLineDash([])
        ctx.globalAlpha=1
        // Out from the board to the working agent and back again, then the next beat.
        const n=c.ids.length-1,hop=420
        if(motion.matches||n<1||time<(beats.get(c.key)??0))continue
        for(let i=0;i<n;i++)pulses.push({chain:c.key,from:c.ids[i],to:c.ids[i+1],tone:c.tone,start:time+i*hop})
        // A waiting or failed card's pulse only goes one way, towards the place needing attention.
        if(c.oneWay){beats.set(c.key,time+n*hop+(c.alert?700:1400));continue}
        for(let i=n;i>0;i--)pulses.push({chain:c.key,from:c.ids[i-1],to:c.ids[i],reverse:true,tone:c.tone,start:time+(2*n-i)*hop})
        beats.set(c.key,time+2*n*hop+400)
      }
      pulses=pulses.filter(p=>time<p.start+(p.file?travelMs+fileGlowMs:900))
      const lit=new Map(),alerts=new Map(),lanes=new Map(),arrivals=new Map()
      for(const c of chains)for(const id of c.lights||c.ids){
        const ink=inkOf(c.tone)
        lit.set(id,ink)
        if(c.oneWay){
          if(!alerts.has(id))alerts.set(id,new Map())
          alerts.get(id).set(ink,c.alert)
        }
      }
      for(const p of pulses){
        if(!p.tone || time<p.start || time>=p.start+900)continue
        const edge=key(p.from,p.to)
        if(!lanes.has(edge))lanes.set(edge,new Set())
        lanes.get(edge).add(p.tone)
      }
      for(const p of pulses){
        const a=coords.get(p.from),b=coords.get(p.to),elapsed=time-p.start,age=elapsed/travelMs
        if(!a||!b||age<0)continue
        const ink=p.tone?(p.tone.startsWith('--')?color(p.tone):p.tone):accent
        if(p.file && elapsed>=travelMs){
          const progress=(elapsed-travelMs)/fileGlowMs
          const strength=motion.matches?1:Math.sin(Math.PI * progress**.65)
          if(strength>(arrivals.get(p.to)?.strength??0))arrivals.set(p.to,{file:p.file,strength,ink})
        }
        if(elapsed>=900)continue
        const along=t=>p.reverse?1-t:t
        lit.set(p.reverse?p.to:p.from,ink);if(age>.8 || motion.matches)lit.set(p.reverse?p.from:p.to,ink)
        const edge=key(p.from,p.to),wires=wireLanes.get(edge)
        const lane=offset(wires?.has(p.tone)?wires:lanes.get(edge),p.tone)
        if(p.card){
          const marker=curve(a,b,motion.matches?1:Math.min(1,age),lane)
          ctx.font='600 12px system-ui';ctx.fillStyle=ink;ctx.fillText(p.card,marker.x+8,marker.y+14)
        }
        if(motion.matches){stroke(a,b,0,1,ink,2,lane);continue}
        const head=Math.min(age,1),tail=Math.max(0,age-.32)
        if(tail>=head)continue
        const tip=curve(a,b,along(head),lane),end=curve(a,b,along(tail),lane)
        const glow=ctx.createLinearGradient(end.x,end.y,tip.x,tip.y)
        glow.addColorStop(0,'transparent');glow.addColorStop(.7,ink);glow.addColorStop(1,ink)
        ctx.globalAlpha=.22;stroke(a,b,along(tail),along(head),glow,9,lane);ctx.globalAlpha=1
        ctx.shadowColor=ink;ctx.shadowBlur=16;stroke(a,b,along(tail),along(head),glow,4,lane)
        ctx.beginPath();ctx.arc(tip.x,tip.y,2.5,0,2*Math.PI);ctx.fillStyle=ink;ctx.fill();ctx.shadowBlur=0;ctx.beginPath();ctx.arc(tip.x,tip.y,1.3,0,2*Math.PI);ctx.fillStyle="#fff";ctx.fill()
      }
      const occupied=[]
      let minorLabels=0
      const priority=n=>arrivals.has(n.id)?-1:n.id===picked?0:lit.has(n.id)?1:n.anchor?2:neighbors.has(n.id)?3:labels.has(n.id)?4:n.kind==='Agent'?5:6
      for(const n of vertices.sort((a,b)=>priority(a)-priority(b))){
        const p=coords.get(n.id),hot=lit.has(n.id),minor=boards.length===1 && scale>=.9 && (n.kind==='Agent'||n.file) && minorLabels<22,visible=minor||scale>1.5||n.anchor||labels.has(n.id)||hot||neighbors.has(n.id)||n.id===picked
        if(p.x<0||p.y<0||p.x>w||p.y>h)continue
        if(n.anchor){
          const glow=ctx.createRadialGradient(p.x,p.y,2,p.x,p.y,40)
          glow.addColorStop(0,accent);glow.addColorStop(1,'transparent');ctx.globalAlpha=.28
          ctx.fillStyle=glow;ctx.fillRect(p.x-40,p.y-40,80,80);ctx.globalAlpha=1
          ctx.beginPath();ctx.arc(p.x,p.y,12,0,2*Math.PI);ctx.strokeStyle=accent;ctx.lineWidth=1.5;ctx.stroke()
        }
        const ring=alerts.get(n.id)
        if(ring){
          const arc=2*Math.PI/ring.size
          let start=0
          for(const [ink,urgent] of ring){
            const period=urgent?1100:1600,phase=motion.matches?.35:(time%period)/period
            ctx.beginPath();ctx.arc(p.x,p.y,9.5+8.5*phase,start,start+arc)
            ctx.strokeStyle=ink;ctx.lineWidth=urgent?2.5:2;ctx.globalAlpha=motion.matches?.7:(1-phase)*.85;ctx.stroke();ctx.globalAlpha=1
            start+=arc
          }
        }
        ctx.fillStyle=lit.get(n.id)||(n.id===picked?accent:inks.get(n.id));ctx.globalAlpha=visible?1:.6
        ctx.beginPath();ctx.arc(p.x,p.y,n.anchor?7:hot?6:visible?4:2.2,0,2*Math.PI);ctx.fill();ctx.globalAlpha=1
        const hit=arrivals.get(n.id)
        if(!visible && !hit)continue
        const baseSize=n.anchor?18:labels.has(n.id)?13:12
        const size=baseSize+(hit && !motion.matches?4*hit.strength:0)
        ctx.font=(n.anchor?'700 ':labels.has(n.id)?'600 ':'')+size+'px system-ui'
        const label=hit?leaf(hit.file):n.label==='SKILL.md'&&n.file?clean(n.file).split('/').slice(-2,-1)[0]:n.label
        const width=Math.min(w-8,ctx.measureText(label).width)
        const x=Math.max(4,Math.min(w-width-4,p.x+(n.anchor?15:7)))
        const baselines=hit?[p.y-8,p.y+size+5]:[p.y-8]
        const y=baselines.map(y=>Math.max(size,Math.min(h-4,y))).find(y=>!occupied.some(b=>y-size<b.y+3 && y+3>b.y-b.size && x<b.x+b.w && x+width>b.x))
        if(y===undefined)continue
        if(minor&&!labels.has(n.id))minorLabels++
        occupied.push({x,y,w:width,size});ctx.strokeStyle=color('--bg');ctx.lineWidth=3;ctx.strokeText(label,x,y,w-8)
        if(hit){ctx.shadowColor=hit.ink;ctx.shadowBlur=9*hit.strength}
        ctx.fillStyle=text;ctx.fillText(label,x,y,w-8);ctx.shadowBlur=0
      }
      if(pulses.length||!motion.matches)frame=requestAnimationFrame(loop)
    }
    const resize=new ResizeObserver(()=>paint());resize.observe(canvas)
    const theme=new MutationObserver(()=>paint());theme.observe(document.documentElement,{attributes:true,attributeFilter:['data-theme']})
    return {updateGlobal,close(){disposed=true;resize.disconnect();theme.disconnect();cancelAnimationFrame(frame)}}
  }
  function createGlobal(host,demo){
    const view=createView(host)
    const controls=host.querySelector('.signal-controls')
    const issue=document.createElement('span')
    issue.className='note';controls.append(issue)
    const maps=new Map(),untyped=new Map()
    // Until Intake assigns a type, keep simultaneous unclassified cards distinct.
    function activeTone(id,type){
      if(Object.hasOwn(TYPES,type))return '--t-'+type
      if(!untyped.has(id)){
        const i=untyped.size
        untyped.set(id,['--accent','--t-task','--good'][i]||'hsl('+Math.round(i*137.508%360)+' 65% 54%)')
      }
      return untyped.get(id)
    }
    let visible=[],at=0,version=0,nextContactCheck=Infinity
    function redraw(){
      const entries=[...maps.values()]
      const unavailable=entries.filter(m=>m.error).map(m=>m.structure.label)
      issue.textContent=unavailable.length?'Configuration unavailable · '+unavailable.join(', '):''
      view.updateGlobal(visible,entries.filter(m=>m.structure).map(m=>m.structure),at,version,entries.some(m=>!m.structure))
    }
    function update(sources,entries,time){
      nextContactCheck=Infinity
      at=time
      const ids=new Set()
      for(const source of sources){
        if(!source.workspaceId && !(demo && source.boardId))continue
        ids.add(source.id)
        const summary=JSON.stringify([source.workspaceName,source.columns,source.stepDefinitions])
        let entry=maps.get(source.id)
        if(entry?.summary!==summary){
          entry?.controller.abort()
          // A live board is drawn once, from its full configuration: the card list alone would lay out
          // a smaller network that the configuration then replaces. It keeps the last layout until then.
          const live=!demo&&!!source.workspaceId
          entry={summary,structure:live?entry?.structure||null:boardStructure(source),controller:new AbortController(),retryAt:0}
          maps.set(source.id,entry);version++
        }
        if(!demo&&source.workspaceId&&time>=entry.retryAt){
          entry.retryAt=Infinity
          fetch('/guide/map?'+new URLSearchParams({id:source.id,view:'signals'}),{signal:entry.controller.signal})
            .then(r=>{if(!r.ok)throw Error(r.status);return r.json()}).then(map=>{
              if(maps.get(source.id)!==entry)return
              entry.error=false
              const signature=JSON.stringify(map)
              if(signature===entry.signature)return
              entry.structure=boardStructure(source,map);entry.signature=signature;version++;redraw()
            }).catch(()=>{if(maps.get(source.id)===entry){entry.error=true;entry.structure||=boardStructure(source);redraw()}}).finally(()=>{entry.retryAt=at+30000})
        }
      }
      for(const [id,m] of maps)if(!ids.has(id)){m.controller.abort();maps.delete(id);version++}
      const cards=[]
      for(const {repo,job,live} of entries){
        if(!maps.has(repo.id))continue
        const kind=signalKind(job,live,time)
        if(!kind)continue
        const due=FactoryRunners.contactDeadline(job.assignment)
        if(due>time)nextContactCheck=Math.min(nextContactCheck,due)
        const id=originOf(repo,job.id),board=repo.workspaceId||repo.boardId
        const g={id,kind,repo:repositoryId(repo),repoName:repo.name,repoId:repo.id,board,boardName:repo.workspaceName||board,
          jobId:job.id,short:'#'+job.id.split('-')[0],title:job.title,worktree:job.worktree,
          stage:job.stage,step:job.assignment?.step||(kind==='fail'&&job.failedAt)||job.workflow?.pausedAt||job.stage,
          stepName:job.workflow?.stepName,questionColumn:job.workflow?.questionColumn,active:[],records:[]}
        cards.push(g)
        if(kind!=='active'){
          g.tone=states[kind].tone
          g.detail=states[kind].label
          // A handoff can arrive together with a question on the receiving board.
          if(job.events?.some(e=>e.text?.startsWith('Transferred from ')))
            g.records=observations(job,board).filter(r=>r.target)
          continue
        }
        g.tone=activeTone(id,job.type)
        g.records=observations(job,board).slice(-24)
        // Where the card works now: each running member under its step, or the step alone between members.
        for(const run of job.steps||[]){
          if(run.status!=='running')continue
          const visit=run.workspaceRun,owner=visit?.workspace||board,stepId=visit?.stepId||run.step
          g.active.push({owner,path:[node(step(owner,stepId),visit?.stepName||stepId),node(member(owner,stepId,run.step),run.agent||run.step)]})
        }
        for(const [role,started] of Object.entries(job.running||{})){
          if((job.steps||[]).some(run=>run.step===role&&run.status==='running'))continue
          const stage=g.step
          g.active.push({owner:board,path:[node(step(board,stage),stage),node(member(board,stage,role),role)]})
          g.records.push({id:key('running',role,started),time:Date.parse(started),
            path:[node(step(g.board,stage),stage),node(member(g.board,stage,role),role)]})
        }
        if(!g.active.length)g.active.push({owner:board,path:[node(step(board,g.step),g.step)]})
        const latest=g.records.at(-1)
        g.detail=typeName(job.type,'Running')+' · '+(latest?trail(latest):g.stepName||g.step)
      }
      visible=cards.sort((a,b)=>a.id.localeCompare(b.id))
      redraw()
    }
    return {update,contactDue:time=>time>=nextContactCheck,close(){for(const m of maps.values())m.controller.abort();maps.clear();view.close()}}
  }
  function closeGlobal(){overview?.view.close();overview=null}
  return {closeGlobal,contactDue:time=>overview?.view.contactDue(time),showGlobal(host,sources,entries,repo,workspace,now,demo){
    const scope=key(repo,workspace)
    if(overview?.scope!==scope){closeGlobal();overview={scope,view:createGlobal(host,demo)}}
    overview.view.update(sources,entries,now)
  }}
})()
