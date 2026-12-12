// Screenshots of a page in headless Chrome or Edge (CHROME_BIN), through the guarded browser: never start
// a browser for a screenshot any other way, as one that hangs is left running.
// node tools/screenshot.mjs <url> <out.png> [--width 1440] [--height 1000] [--theme dark|light] [--at 700,2500] [--eval <js>]
//   --eval runs a script in the page 1.5 s after it loads, before the shots: to open a panel or select something.
//   --at takes a shot at each time (ms after the page loads): out-700.png, out-2500.png. One time: out.png.
// The run stops itself after 60 s (SCREENSHOT_DEADLINE) and closes the browser however it ends.
import {writeFile} from 'node:fs/promises'
import {setTimeout as delay} from 'node:timers/promises'
import {startBrowser, guardRun} from './headless-browser.mjs'

const [url, out, ...rest] = process.argv.slice(2)
if (!url || !out) { console.error('usage: node tools/screenshot.mjs <url> <out.png> [--width n] [--height n] [--theme dark|light] [--at ms,ms]'); process.exit(2) }
const option = (name, fallback) => { const i = rest.indexOf('--' + name); return i < 0 ? fallback : rest[i + 1] }
const width = +option('width', 1440), height = +option('height', 1000), theme = option('theme'), at = option('at', '2000').split(',').map(Number), script = option('eval')

const chrome = await startBrowser('kugg-shot', {width, height})
let socket
const cleanUp = async () => { socket?.close(); await chrome.close() }
guardRun(cleanUp, process.env.SCREENSHOT_DEADLINE ?? 60)
try {
  const port = await chrome.devToolsPort()
  let tab
  for (let i = 0; i < 100 && !tab; i++, await delay(100))
    tab = await fetch(`http://127.0.0.1:${port}/json/list`).then(r => r.json()).then(t => t.find(x => x.type === 'page'), () => null)
  socket = new WebSocket(tab.webSocketDebuggerUrl)
  await new Promise((resolve, reject) => { socket.onopen = resolve; socket.onerror = reject })
  let id = 0
  const pending = new Map()
  socket.onmessage = ({data}) => {
    const m = JSON.parse(data)
    if (m.method === 'Runtime.exceptionThrown') console.log('page error:', m.params.exceptionDetails.exception?.description?.split('\n')[0])
    if (m.method === 'Runtime.consoleAPICalled' && m.params.type === 'error') console.log('console error:', m.params.args.map(a => a.value ?? a.description).join(' ').slice(0, 300))
    pending.get(m.id)?.(m); pending.delete(m.id)
  }
  const send = (method, params = {}) => new Promise(resolve => { const i = ++id; pending.set(i, resolve); socket.send(JSON.stringify({id: i, method, params})) })
  await send('Runtime.enable'); await send('Page.enable')
  await send('Emulation.setDeviceMetricsOverride', {width, height, deviceScaleFactor: 1, mobile: width < 600})
  if (theme) await send('Page.addScriptToEvaluateOnNewDocument', {source: `localStorage.setItem('factory.theme', ${JSON.stringify(theme)})`})
  await send('Page.navigate', {url})
  const start = Date.now()
  if (script) {
    await delay(1500)
    const result = await send('Runtime.evaluate', {expression: script, awaitPromise: true})
    if (result.result?.exceptionDetails) console.log('eval error:', result.result.exceptionDetails.exception?.description?.split('\n')[0])
  }
  for (const ms of at) {
    await delay(Math.max(0, start + ms - Date.now()))
    const file = at.length > 1 ? out.replace(/(\.png)?$/i, `-${ms}.png`) : out
    await writeFile(file, Buffer.from((await send('Page.captureScreenshot', {format: 'png'})).result.data, 'base64'))
    console.log(file)
  }
} finally {
  await cleanUp()
}
