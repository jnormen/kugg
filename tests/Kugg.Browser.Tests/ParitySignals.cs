using System.Text.Json;

namespace Kugg.Browser.Tests;

internal sealed partial class ParityChecks
{
    private async Task CheckSignalsAsync(bool reduced)
    {
        await page.Locator("#factory-rail [data-monitor=insights]").First.ClickAsync();
        Task<JsonElement> InsightsBoundsAsync() => page.EvaluateAsync<JsonElement>("['.monitor-heading','.insights-tabs','#monitor-body'].map(s=>{const r=document.querySelector(s).getBoundingClientRect();return [r.x,r.y,r.width]})");
        foreach (var width in new[] { 1920, 390 })
        {
            await page.SetViewportSizeAsync(width, 900);
            await page.Locator("[data-insights-tab=overview]").First.ClickAsync();
            await WaitAsync("!!document.querySelector('#monitor-body .metric')", "overview metrics visible");
            var before = await InsightsBoundsAsync();
            await page.Locator("[data-insights-tab=signals]").First.ClickAsync();
            await WaitAsync("document.querySelector('#monitor-controls').inert && !!document.querySelector('.signal-stage')", "live activity is independent of the historical period filter");
            Assert.True(JsonElement.DeepEquals(before, await InsightsBoundsAsync()), $"Signals shares the Insights frame at {width}px");
        }
        await page.SetViewportSizeAsync(1440, 1000);
        await WaitAsync("document.querySelectorAll('.signal-roster button').length>=2", "running cards share one signal graph");
        await page.EvaluateAsync("""
        (() => {
          window.heldPoll=poll;poll=async()=>{}
          const ctx=document.querySelector('.signal-stage').getContext('2d'),fill=ctx.fill,stroke=ctx.stroke
          window.signalBeats=[];window.signalWires=0;window.signalInks=new Set()
          ctx.fill=function(...args){if(this.shadowBlur>0)signalBeats.push(performance.now());return fill.apply(this,args)}
          const reduce=matchMedia('(prefers-reduced-motion: reduce)').matches
          ctx.stroke=function(...args){if(this.lineWidth===2 && this.shadowBlur===0 && (reduce || this.globalAlpha===.5)){signalWires++;signalInks.add(this.strokeStyle)}return stroke.apply(this,args)}
          document.querySelector('[data-zoom=fit]').click()
        })()
        """);
        await WaitAsync((reduced ? "signalWires>0 && !signalBeats.length" : "signalWires>0 && signalBeats.length>0 && performance.now()-signalBeats[0]>4000 && performance.now()-signalBeats.at(-1)<400"), "a running card keeps pulsing between its board and its agent");
        await WaitAsync("(() => {const probe=document.createElement('canvas').getContext('2d');probe.strokeStyle=getComputedStyle(document.documentElement).getPropertyValue('--warn').trim();return signalInks.has(probe.strokeStyle)})()",
            "a card that waits for its owner has a wire from its board to Needs you in that state's colour");
        await page.EvaluateAsync("""
        (() => {
          const ctx=document.querySelector('.signal-stage').getContext('2d'),text=ctx.fillText,clear=ctx.clearRect
          window.signalLabels=new Map()
          // Several dots can share a name (a column and its step, a tool used in two steps): the n-th
          // one drawn in a frame is the same dot as the n-th one in the next.
          const drawn=new Map()
          ctx.clearRect=function(...args){drawn.clear();return clear.apply(this,args)}
          ctx.fillText=function(label,x,y,...args){
            const nth=drawn.get(label)??0,dot=label+'#'+nth
            drawn.set(label,nth+1)
            if(!signalLabels.has(dot))signalLabels.set(dot,[])
            signalLabels.get(dot).push([x,y])
            return text.call(this,label,x,y,...args)
          }
        })()
        """);
        var drift = """
        (() => {
          const all=[...signalLabels.values()],frames=Math.min(...all.map(p=>p.length))
          if(all.length<4||!frames) return {seen:all.length,frames:0,moved:false}
          const centre=[...Array(frames).keys()].map(i=>[all.reduce((s,p)=>s+p[i][0],0)/all.length,all.reduce((s,p)=>s+p[i][1],0)/all.length])
          const moved=all.some(p=>p.slice(0,frames).some(([x,y],i)=>Math.hypot(x-centre[i][0]-(p[0][0]-centre[0][0]),y-centre[i][1]-(p[0][1]-centre[0][1]))>.8))
          return {seen:all.length,frames,moved}
        })()
        """;
        await page.EvaluateAsync("signalLabels.clear(); window.swayStarted = performance.now(); document.querySelector('[data-zoom=fit]').click()");
        await WaitAsync("(() => {const d = " + drift + "; return performance.now() - swayStarted >= 900 && d.seen > 3 && " +
            (reduced ? "d.frames > 0 && !d.moved" : "d.frames > 5 && d.moved") + "})()", "dots sway in place unless motion is reduced");
        await page.EvaluateAsync("poll=heldPoll");
        await page.EvaluateAsync("""
        (() => {
          const ctx=document.querySelector('.signal-stage').getContext('2d'),draw=ctx.fillText
          window.fileHitSizes=new Set()
          ctx.fillText=function(label,...args){
            if(label==='feature.md' && this.shadowBlur>0)fileHitSizes.add(Number(this.font.match(/([\d.]+)px/)[1]))
            return draw.call(this,label,...args)
          }
          const e=visible().find(e=>e.live && working(e.job) && e.job.steps.length)
          const events=e.job.steps.at(-1).signals||=[]
          events.push({sequence:222,at:new Date().toISOString(),tool:'Read',path:'docs/'+'nested-directory/'.repeat(20)+'feature.md'})
          render()
        })()
        """);
        await WaitAsync("[...document.querySelectorAll('.signal-stage li')].some(o=>o.textContent.includes('nested-directory/'))", "long reported paths can be inspected");
        await WaitAsync((reduced ? "fileHitSizes.size===1 && fileHitSizes.has(12)" : "fileHitSizes.size>=2 && Math.max(...fileHitSizes)>14"), "a file arrival highlights its name in the current motion preference");
        await page.EvaluateAsync("document.querySelector('.signal-stage').dispatchEvent(new WheelEvent('wheel',{deltaY:-150,clientX:240,clientY:280,cancelable:true}))");
        await WaitAsync("parseInt(document.querySelector('[data-zoom=fit]').textContent)>100", "wheel zooms into the live map");
        await page.Locator("[data-zoom=fit]").First.ClickAsync();
        await WaitAsync("document.querySelector('[data-zoom=fit]').textContent==='100%'", "fit resets the camera");
        await page.EvaluateAsync("""
        data.repos[0].columns=[...(data.repos[0].columns||[]),{name:'Reference layout',file:'columns/'+'long-path/'.repeat(18)+'reference.yaml',steps:[],states:[]}]
        render()
        """);
        await page.EvaluateAsync("document.querySelector('.signal-stage').dispatchEvent(new KeyboardEvent('keydown',{key:'Enter'}))");
        await WaitAsync("document.activeElement.id==='signal-selected-name' && !!document.querySelector('.signal-refs button')", "keyboard opens the board connections");
        await LayoutAsync("the selected board with its references and long card titles");
        await page.Locator(""".signal-refs button[title$="reference.yaml"]""").First.ClickAsync();
        await WaitAsync("""document.querySelector('.signal-refs[aria-label="Referenced by"] button')?.title==='board.yaml' && document.querySelector('.signal-refs').textContent.endsWith('→ Reference layout')""", "the selected connection points back to the board");
        await page.EvaluateAsync("""
        (() => {
          const cards=visible().filter(e=>e.live && working(e.job) && e.job.steps.length).slice(0,2)
          const at=new Date().toISOString()
          for(const e of cards){
            const events=e.job.steps.at(-1).signals ||= []
            events.push({sequence:(events.at(-1)?.sequence || 0)+1,at,tool:'Read',path:'docs/concurrent.md'})
          }
          render();render()
        })()
        """);
        await WaitAsync("[...document.querySelectorAll('#monitor-body .signal-events li')].filter(li=>li.textContent.includes('Read → concurrent.md')).length===2", "simultaneous events from two cards survive repeat polls");
        await page.Locator(".signal-roster button").First.ClickAsync();
        await WaitAsync("!document.querySelector('#drawer .signal-stage, #drawer [data-tab=signals]') && open?.tab==='details' && !!document.querySelector('#monitor-body .signal-stage')", "the card opens on Details and the graph stays in Insights");
        await page.EvaluateAsync("""
        (() => {
          closeDrawer()
          const duplicate=structuredClone(data.repos.find(r=>r.jobs.some(e=>e.live && working(e.job))))
          duplicate.repositoryId='signal-parity-repo';duplicate.id=duplicate.repositoryId+'/'+duplicate.workspaceId;duplicate.name='Second repository'
          duplicate.jobs=[duplicate.jobs.find(e=>e.live && working(e.job))]
          data.repos.push(duplicate);render()
        })()
        """);
        await WaitAsync("[...document.querySelectorAll('.signal-roster button')].some(b=>b.textContent.includes('Second repository'))", "all repositories include the second runner");
        await page.EvaluateAsync("(() => {const selectRepo=document.querySelector('#repo');selectRepo.value='signal-parity-repo';selectRepo.dispatchEvent(new Event('change'))})()");
        await WaitAsync("document.querySelectorAll('.signal-roster button').length===1 && document.querySelector('.signal-roster button').textContent.includes('Second repository')", "repository filter scopes the global signals");
        await page.EvaluateAsync("data.repos.at(-1).jobs=[];render()");
        await WaitAsync("!document.querySelector('.signal-roster button') && document.querySelector('#monitor-body [role=status]')?.textContent==='No cards running'", "the empty overview clears its cards");
        await WaitAsync("document.querySelector('.signal-stage ul li')?.textContent.includes('Board')", "an idle board remains on the graph after its last runner leaves");
        await page.EvaluateAsync("data.repos.at(-1).columns=Array.from({length:6},(_,i)=>({name:'Lane '+i,steps:[],states:['leaf-'+i,'other-'+i]}));render()");
        await WaitAsync("[...document.querySelectorAll('.signal-stage li')].some(li=>li.textContent.includes('leaf-5'))", "unlabeled leaves on the idle board");
        await page.Locator("[data-zoom=out]").First.ClickAsync();
        await page.EvaluateAsync("document.querySelector('.signal-stage').scrollIntoView({block:'center',behavior:'instant'})");
        var grab = await ReadWhenAsync("""
        (() => {
          const canvas=document.querySelector('.signal-stage'),r=canvas.getBoundingClientRect(),x=r.x+r.width/2,y=r.y+r.height/2
          return document.elementFromPoint(x,y)===canvas && {x,y}
        })()
        """, "uncovered canvas for the drag");
        await page.Mouse.MoveAsync((float)Number(grab, "x"), (float)Number(grab, "y"));
        await page.Mouse.DownAsync();
        var drag = await page.EvaluateAsync<JsonElement>($$$"""
        (() => {
          const canvas=document.querySelector('.signal-stage'),ctx=canvas.getContext('2d')
          const arc=ctx.arc,now=performance.now.bind(performance)
          let time=now(),dots=[]
          ctx.arc=function(x,y,r,...args){
            if([2.2,4,7].includes(r))dots.push({x,y,r})
            return arc.call(this,x,y,r,...args)
          }
          performance.now=()=>time
          const sample=(dx,ms)=>{
            time+=ms;dots=[]
            canvas.dispatchEvent(new PointerEvent('pointermove',{pointerId:1,clientX:{{{Number(grab, "x").ToString(System.Globalization.CultureInfo.InvariantCulture)}}}+dx,clientY:{{{Number(grab, "y").ToString(System.Globalization.CultureInfo.InvariantCulture)}}}}))
            return dots
          }
          try {
            for(let i=0;i<60;i++)sample(4,16)
            const before=sample(4,16),moving=sample(84,16)
            for(let i=0;i<60;i++)sample(84,16)
            const settled=sample(84,16),root=before.find(p=>p.r===7)
            if(!root || before.length!==moving.length || before.length!==settled.length)return null
            return before.map((p,i)=>({r:p.r,dist:Math.hypot(p.x-root.x,p.y-root.y),first:moving[i].x-p.x,end:settled[i].x-p.x}))
          } finally {ctx.arc=arc;delete performance.now}
        })()
        """);
        await page.Mouse.MoveAsync((float)Number(grab, "x") + 84, (float)Number(grab, "y"));
        await page.Mouse.UpAsync();
        var dots = drag.EnumerateArray().ToArray();
        Assert.Contains(dots, p => Number(p, "r") == 2.2);
        Assert.All(dots, p => Assert.True(Number(p, "first") > 0 && Math.Abs(Number(p, "end") - 80) < 12, "dragged dot catches up"));
        Assert.InRange(Math.Abs(Number(dots.Single(p => Number(p, "r") == 7), "first") - 80), 0, 0.999999);
        var leaves = dots.Where(p => Number(p, "r") != 7).OrderBy(p => Number(p, "dist")).ToArray();
        if (reduced)
            Assert.All(leaves, p => Assert.True(Math.Abs(Number(p, "first") - 80) < 1));
        else
            Assert.True(Number(leaves[0], "first") > Number(leaves[^1], "first") + 2, "nearby nodes follow the drag faster than distant nodes");
        await page.EvaluateAsync("data.repos.pop();document.querySelector('#repo').value='all';document.querySelector('#repo').dispatchEvent(new Event('change'));location.hash='#view-jobs'");
        await WaitAsync("monitorView==='jobs' && !document.querySelector('#monitor-body .signal-stage')", "the jobs page replaces global signals");
    }
}
