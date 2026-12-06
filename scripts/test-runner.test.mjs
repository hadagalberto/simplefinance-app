import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { copyFileSync, mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'
import { test } from 'node:test'
import { fileURLToPath } from 'node:url'
import { run } from './test-process.mjs'

const scratch = fileURLToPath(new URL('../.e2e-out/', import.meta.url))
const script = fileURLToPath(new URL('./test.mjs', import.meta.url))

test('the test CLI diagnoses invalid usage and absent build output before loading dependencies', (t) => {
  mkdirSync(scratch, { recursive: true })
  const checkout = mkdtempSync(join(scratch, 'test-cli-'))
  t.after(() => rmSync(checkout, { recursive: true, force: true }))
  const scripts = join(checkout, 'scripts')
  mkdirSync(scripts)
  const runner = join(scripts, 'test.mjs')
  copyFileSync(script, runner)
  copyFileSync(new URL('./test-process.mjs', import.meta.url), join(scripts, 'test-process.mjs'))

  const check = (args, code, message) => {
    const result = spawnSync(process.execPath, [runner, ...args], {
      cwd: checkout, encoding: 'utf8', timeout: 10_000, maxBuffer: 64 * 1024, windowsHide: true,
    })
    assert.ifError(result.error)
    assert.equal(result.status, code, result.stderr)
    assert.match(result.stderr, message)
    assert.doesNotMatch(result.stderr, /Error:|\r?\n\s+at /)
  }

  for (const [args, code, message] of [
    [[], 2, /Usage: node scripts\/test.mjs <backend\|browser>/],
    [['unknown'], 2, /Usage:/],
    [['backend'], 1, /dotnet build SimpleFinance.sln --configuration Release/],
    [['browser'], 1, /dotnet build SimpleFinance.sln --configuration Release/],
  ]) {
    check(args, code, message)
  }

  // Only the build presence check sees the sentinel file. Dependency resolution fails
  // first, so no subprocess ever attempts to execute it.
  const assemblyDir = join(checkout, 'tests', 'SimpleFinance.UnitTests', 'bin', 'Release', 'net10.0')
  mkdirSync(assemblyDir, { recursive: true })
  writeFileSync(join(assemblyDir, 'SimpleFinance.UnitTests.dll'), '')
  check(['backend'], 1, /Test dependencies are missing.*npm --prefix frontend ci/)
})

test('the subprocess runner distinguishes a timeout from a normal exit', async () => {
  await run(process.execPath, ['-e', 'process.exit(0)'], { timeout: 5000 })
  await assert.rejects(
    run(process.execPath, ['-e', 'setInterval(() => {}, 1000)'], { timeout: 500 }),
    /timed out after 500 ms/,
  )
})
