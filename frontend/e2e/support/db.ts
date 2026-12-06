/** Fetches fixed row counts, optionally after loading the synthetic SQL fixture. */
export async function fixtureCounts(seed = false): Promise<{ users: number; transactions: number; snapshots: number }> {
  const url = new URL('/__test/fixture', process.env.E2E_BASE_URL)
  const response = await fetch(url, {
    method: seed ? 'POST' : 'GET',
    headers: { Authorization: `Bearer ${process.env.E2E_FIXTURE_TOKEN}` },
    signal: AbortSignal.timeout(10_000),
  })
  if (!response.ok) throw new Error(`Test database fixture returned HTTP ${response.status}`)
  return response.json()
}
