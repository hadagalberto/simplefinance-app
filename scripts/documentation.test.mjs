import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'
import { test } from 'node:test'
import { fileURLToPath } from 'node:url'

const root = fileURLToPath(new URL('../', import.meta.url))
const read = (file) => readFileSync(join(root, file), 'utf8')
const shellExamples = (markdown) =>
  Array.from(markdown.matchAll(/^```(?:sh|bash)\r?\n([\s\S]*?)^```/gm), ([, body]) => body.trim().split(/\r?\n/)).flat()

function runNode(command, flags, options = {}) {
  const [node, ...args] = command.split(/\s+/)
  assert.equal(node, 'node')
  const result = spawnSync(process.execPath, [...args, ...flags], {
    cwd: root, encoding: 'utf8', timeout: 10_000, maxBuffer: 64 * 1024, windowsHide: true, ...options,
  })
  assert.ifError(result.error)
  return result
}

test('CI runs the developer commands documented in CONTRIBUTING.md', () => {
  const commands = shellExamples(read('CONTRIBUTING.md'))
  const workflow = read('.github/workflows/test.yml')
  assert.ok(commands.length > 0)
  for (const command of commands) assert.ok(workflow.includes(command), `CI command missing: ${command}`)
})

test('the documented backend filter executes the named regression tests', () => {
  const example = read('CONTRIBUTING.md').match(/`(node scripts\/test\.mjs backend --filter [^`]+)`/)?.[1]
  assert.ok(example)
  const result = runNode(example, ['--logger', 'console;verbosity=normal'], { timeout: 90_000 })
  assert.equal(result.status, 0, result.stdout + result.stderr)
  // The detailed logger names executed tests. A zero exit code alone can also
  // mean that dotnet found no tests matching a stale filter.
  assert.match(result.stdout, /\bTransactionPersistenceTests\.\w+/)
})

test('README license and icon examples execute against synthetic files', (t) => {
  const scratch = join(root, '.e2e-out')
  mkdirSync(scratch, { recursive: true })
  const fixture = mkdtempSync(join(scratch, 'doc-examples-'))
  t.after(() => rmSync(fixture, { recursive: true, force: true }))
  const theme = join(fixture, 'theme')
  const frontend = join(fixture, 'frontend')
  for (const dir of [join(theme, 'TS'), join(theme, 'JS'), frontend]) mkdirSync(dir, { recursive: true })

  const copied = 'export const example = "Synthetic fixture text with enough bytes for fingerprinting";\n'
  writeFileSync(join(theme, 'TS', 'sample.js'), copied)
  writeFileSync(join(theme, 'JS', 'sample.js'), copied)
  writeFileSync(join(frontend, 'own.js'), 'export const example = "Independent code for the local documentation example";\n')

  const commands = shellExamples(read('README.md'))
  const license = commands.find((command) => command.startsWith('node scripts/check-theme-free.mjs'))
  assert.ok(license)
  const licenseFlags = ['--themes-dir', theme, '--frontend-dir', frontend]
  const clean = runNode(license, licenseFlags)
  assert.equal(clean.status, 0, clean.stderr)
  assert.equal(JSON.parse(clean.stdout).identical.count, 0)
  writeFileSync(join(frontend, 'copied.js'), copied)
  const violation = runNode(license, licenseFlags)
  assert.equal(violation.status, 1, violation.stderr)
  assert.equal(JSON.parse(violation.stdout).identical.count, 1)

  const icons = commands.filter((command) => command.startsWith('node scripts/build-icon-subset.mjs'))
  assert.equal(icons.length, 2)
  const source = join(fixture, 'icons.json')
  const output = join(fixture, 'subset.json')
  const arrow = { body: '<path d="M1 2h3"/>' }
  writeFileSync(source, JSON.stringify({ prefix: 'lucide', icons: { 'arrow-up': arrow } }))
  writeFileSync(join(fixture, 'info.json'), JSON.stringify({ license: { title: 'ISC' } }))
  writeFileSync(join(frontend, 'example.tsx'), 'const icon = <Icon icon="lucide:arrow-up" />\n')
  const iconFlags = ['--source', source, '--src-dir', frontend, '--out', output]
  const written = runNode(icons[0], iconFlags)
  assert.equal(written.status, 0, written.stderr)
  assert.deepEqual(JSON.parse(readFileSync(output, 'utf8')).icons, { 'arrow-up': arrow })
  const current = runNode(icons[1], iconFlags)
  assert.equal(current.status, 0, current.stderr)
  writeFileSync(join(frontend, 'example.tsx'), 'export const label = "no icon";\n')
  const stale = runNode(icons[1], iconFlags)
  assert.equal(stale.status, 1, stale.stderr)
  assert.match(stale.stderr, /arrow-up/)
})

test('the deployment environment example covers the Compose substitutions', () => {
  const example = read('.env.example')
  const env = Object.fromEntries(Array.from(example.matchAll(/^([\w]+)=(.*)$/gm), ([, key, value]) => [key, value.trim()]))
  for (const manifest of ['docker-compose.yml', 'docker-compose.prod.yml']) {
    for (const [, variable] of read(manifest).matchAll(/\$\{(\w+)}/g)) {
      assert.ok(Object.hasOwn(env, variable), `Missing ${variable} in .env.example`)
    }
  }

  // The Compose service name is the reachable database host on its private network.
  assert.match(env.ConnectionStrings__Default, /(?:^|;)Host=postgres(?:;|$)/)
  assert.match(read('docker-compose.yml'), /"5080:8080"/)
  assert.match(read('docker-compose.yml'), /"5173:80"/)
  assert.equal(env.VITE_API_BASE_URL, 'http://localhost:5080')
  assert.equal(env.Cors__AllowedOrigin, 'http://localhost:5173')
})
