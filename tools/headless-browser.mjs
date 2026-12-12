// Browser launcher for manual screenshots. Whatever ends the run (it passes, fails, hangs past
// its deadline, gets Ctrl+C, loses its caller or is killed outright) the browser is closed and its
// profile removed: a browser left running slows every later run on the machine.
import {spawn} from 'node:child_process'
import {existsSync} from 'node:fs'
import {mkdtemp, readFile, rm} from 'node:fs/promises'
import {tmpdir} from 'node:os'
import path from 'node:path'
import {setTimeout as delay} from 'node:timers/promises'

// Chrome installs machine-wide (Program Files) or, without admin rights, per user (LocalAppData).
export const chrome = process.env.CHROME_BIN || (process.platform === 'win32'
  ? [process.env.ProgramFiles, process.env.LOCALAPPDATA].filter(Boolean)
      .map(root => path.join(root, 'Google/Chrome/Application/chrome.exe'))
      .find(existsSync) ?? path.join(process.env.ProgramFiles, 'Google/Chrome/Application/chrome.exe')
  : process.platform === 'darwin' ? '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome'
  : 'google-chrome')

export async function startBrowser(name, {width = 1440, height = 1000} = {}) {
  const profile = await mkdtemp(path.join(tmpdir(), name + '-'))
  const browser = spawn(chrome, ['--headless', '--disable-gpu', '--disable-background-networking', '--disable-extensions',
    `--window-size=${width},${height}`, '--remote-debugging-port=0', '--user-data-dir=' + profile, 'about:blank'],
    {stdio:'ignore', windowsHide:true})
  // A run killed outright (a caller's timeout, a closed terminal) runs none of its own clean-up. A
  // watchdog outside this process then closes the browser and removes its profile. It finds the browser
  // by its DevTools port and its profile, not by the pid started here: that pid can hand the browser on.
  spawn(process.execPath, ['-e', `
    const [run, profile] = process.argv.slice(1), fs = require('fs'), path = require('path')
    const alive = pid => { try { process.kill(Number(pid), 0); return true } catch { return false } }
    const sleep = ms => new Promise(resolve => setTimeout(resolve, ms))
    const answers = port => fetch('http://127.0.0.1:' + port + '/json/version', {signal: AbortSignal.timeout(1000)})
      .then(res => res.json(), () => null)
    ;(async () => {
      while (alive(run)) await sleep(500)
      // A run that ended well removed its profile: its browser is closed.
      if (!fs.existsSync(profile)) return
      let port
      try { port = fs.readFileSync(path.join(profile, 'DevToolsActivePort'), 'utf8').split('\\n')[0] } catch {}
      const version = port && await answers(port)
      if (version) try {
        const ws = new WebSocket(version.webSocketDebuggerUrl)
        await new Promise((ok, no) => { ws.onopen = ok; ws.onerror = no; setTimeout(no, 3000) })
        ws.send(JSON.stringify({id: 1, method: 'Browser.close'}))
        for (let i = 0; i < 20 && await answers(port); i++) await sleep(250)
      } catch {}
      const {spawnSync} = require('child_process')
      if (process.platform === 'win32')
        spawnSync('powershell', ['-NoProfile', '-Command', "Get-CimInstance Win32_Process | ? { $_.CommandLine -like '*--user-data-dir=" + profile + "*' -and $_.ProcessId -ne $PID }" +
          " | % { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }"], {stdio: 'ignore', windowsHide: true})
      else spawnSync('pkill', ['-KILL', '-f', '--', '--user-data-dir=' + profile], {stdio: 'ignore'})
      for (let i = 0; i < 20 && fs.existsSync(profile); i++) {
        try { fs.rmSync(profile, {recursive: true, force: true}) } catch { await sleep(500) }
      }
    })()`, String(process.pid), profile], {cwd:tmpdir(), detached:true, stdio:'ignore', windowsHide:true}).unref()

  let port, startupError
  browser.on('error', error => { startupError = error })
  // On Windows the chrome.exe that was started can hand the browser to another process and end with
  // code 0: the browser still runs and answers on its DevTools port. Only a failing exit is a crash.
  const crashed = () => browser.exitCode !== null && browser.exitCode !== 0
  async function devToolsPort(seconds = 30) {
    const portFile = path.join(profile, 'DevToolsActivePort')
    for (const end = Date.now() + seconds * 1000; Date.now() < end; await delay(100)) {
      if (startupError) throw startupError
      if (crashed()) throw Error('The browser exited with code ' + browser.exitCode)
      if (existsSync(portFile)) {
        const value = (await readFile(portFile, 'utf8').catch(() => '')).split('\n')[0]
        if (value) return port = value
      }
    }
    throw Error('The browser did not start within ' + seconds + 's')
  }
  let closing
  // Close through DevTools first: that reaches the browser also when another process runs it.
  const close = () => closing ??= (async () => {
    if (port) await (async () => {
      const {webSocketDebuggerUrl} = await (await fetch('http://127.0.0.1:' + port + '/json/version', {signal: AbortSignal.timeout(2000)})).json()
      const connection = new WebSocket(webSocketDebuggerUrl)
      await new Promise((resolve, reject) => { connection.onopen = resolve; connection.onerror = reject })
      const closed = new Promise(resolve => { connection.onclose = resolve })
      connection.send(JSON.stringify({id:1, method:'Browser.close'}))
      await Promise.race([closed, delay(5000, undefined, {ref:false})])
    })().catch(() => {})
    if (browser.pid && browser.exitCode === null) {
      const exited = new Promise(resolve => browser.once('exit', resolve))
      browser.kill()
      await Promise.race([exited, delay(5000, undefined, {ref:false})])
    }
    await rm(profile, {recursive:true, force:true, maxRetries:5, retryDelay:200}).catch(() => {})
  })()
  return {browser, profile, crashed, devToolsPort, close, startupError: () => startupError}
}

// Stops the run, after cleanUp, on Ctrl+C and the like, when its caller is gone, and past deadline seconds.
export function guardRun(cleanUp, deadline) {
  const abort = reason => { console.error('ABORTED — ' + reason); cleanUp().finally(() => process.exit(1)) }
  for (const signal of ['SIGINT', 'SIGTERM', 'SIGBREAK', 'SIGHUP']) process.on(signal, () => abort(signal))
  const caller = process.ppid
  setInterval(() => { try { process.kill(caller, 0) } catch { abort('its caller is gone') } }, 1000).unref()
  if (deadline) setTimeout(() => abort('over the deadline of ' + deadline + 's'), Number(deadline) * 1000).unref()
  return abort
}
