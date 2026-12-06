import { spawn, spawnSync } from 'node:child_process'

const outputLimit = 64 * 1024

export function start(command, args, { cwd, env, timeout, onOutput = () => {} }) {
  const windows = process.platform === 'win32'
  const child = spawn(command, args, {
    cwd, env, stdio: ['ignore', 'pipe', 'pipe'], detached: !windows, windowsHide: true,
  })
  const stop = () => {
    if (!child.pid || child.exitCode !== null || child.signalCode !== null) return
    if (windows) {
      spawnSync('taskkill.exe', ['/pid', String(child.pid), '/t', '/f'], {
        stdio: 'ignore', timeout: 5_000, windowsHide: true,
      })
      child.kill('SIGKILL')
    } else {
      try {
        process.kill(-child.pid, 'SIGKILL')
      } catch (error) {
        if (error.code !== 'ESRCH') throw error
      }
    }
  }
  let timedOut = false
  const timer = setTimeout(() => {
    timedOut = true
    stop()
  }, timeout)
  let output = ''
  const capture = (chunk) => {
    output = (output + chunk).slice(-outputLimit)
    onOutput(output)
  }
  child.stdout.setEncoding('utf8').on('data', capture)
  child.stderr.setEncoding('utf8').on('data', capture)
  const exit = new Promise((resolve, reject) => {
    child.once('error', (error) => {
      clearTimeout(timer)
      reject(error)
    })
    child.once('close', (code, signal) => {
      clearTimeout(timer)
      resolve({ code, signal, timedOut })
    })
  })
  return { stop, exit, output: () => output }
}

export async function run(command, args, options) {
  const processInfo = start(command, args, options)
  const { code, signal, timedOut } = await processInfo.exit
  process.stdout.write(processInfo.output())
  if (timedOut) throw new Error(`${command} timed out after ${options.timeout} ms`)
  if (code !== 0) throw new Error(`${command} exited with ${signal ?? code}`)
}

