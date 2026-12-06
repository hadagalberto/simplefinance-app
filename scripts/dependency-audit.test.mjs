import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'

const { packages } = JSON.parse(readFileSync(new URL('../frontend/package-lock.json', import.meta.url), 'utf8'))

const patched = {
  // https://github.com/advisories/GHSA-w5vr-8v7q-w6rv
  'baseline-browser-mapping': '2.11.0',
  // https://github.com/advisories/GHSA-q2hr-2g5m-vwhr
  'brace-expansion': '5.0.12',
  // https://github.com/advisories/GHSA-c83g-rgw3-j3cx
  browserslist: '4.28.7',
  // https://github.com/advisories/GHSA-w3gc-668g-rf8f
  'cross-spawn': '7.1.1',
  // https://github.com/advisories/GHSA-c859-jr93-m5j4
  minimatch: '11.0.8',
  // https://github.com/advisories/GHSA-2v37-7h3g-55p8
  nanoid: '3.3.18',
  // https://github.com/advisories/GHSA-fxqj-rqcc-2cmp
  postcss: '8.5.23',
  // https://github.com/advisories/GHSA-2rq8-3rm6-2w8f
  'react-router': '7.18.5',
  // https://github.com/advisories/GHSA-68fv-2mgg-jv7q
  'source-map-js': '1.2.2',
  // https://github.com/advisories/GHSA-587h-7wmj-h5pm
  vite: '7.3.7',
  // https://github.com/advisories/GHSA-mrhx-c7xc-m3w5
  zod: '4.6.6',
}

test('locked frontend dependencies resolve to patched releases', () => {
  for (const [path, { version }] of Object.entries(packages)) {
    const name = path.split('/node_modules/').at(-1).replace(/^node_modules\//, '')
    if (!Object.hasOwn(patched, name)) continue

    assert.match(version, /^\d+\.\d+\.\d+$/, `${path} must resolve to a stable release`)
    assert.ok(version.localeCompare(patched[name], 'en', { numeric: true }) >= 0,
      `${path} resolves to ${version}, below patched version ${patched[name]}`)
  }
})
