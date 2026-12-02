import { test } from 'node:test'
import assert from 'node:assert/strict'
import { publishedImages } from './releases.mjs'

test('lists published release images in date order and labels prereleases', async () => {
  const release = (tag_name, day, extra = {}) => ({
    tag_name, draft: false, prerelease: false, published_at: `2026-12-${day}T00:00:00Z`, ...extra,
  })
  const checked = []
  const request = async (url, options) => {
    if (url.startsWith('https://api.github.com/')) return Response.json([
      release('1.0.0', '01'),
      release('2.0.0', '02'),
      release('2.1.0-pre', '03', { prerelease: true }),
      release('missing', '04'),
      release('draft', '05', { draft: true }),
      release('invalid/tag', '05'),
    ])
    if (url.startsWith('https://ghcr.io/token?')) return Response.json({ token: 'fixture' })
    assert.equal(options.method, 'HEAD')
    assert.equal(options.headers.Authorization, 'Bearer fixture')
    const tag = url.split('/').at(-1)
    checked.push(tag)
    return new Response(null, { status: tag === 'missing' ? 404 : 200 })
  }
  assert.deepEqual(checked, [])
  assert.deepEqual(await publishedImages(request), [
    { tag: '2.1.0-pre', image: 'ghcr.io/labsilva/bibliotheca/bibliotheca-app:2.1.0-pre', prerelease: true },
    { tag: '2.0.0', image: 'ghcr.io/labsilva/bibliotheca/bibliotheca-app:2.0.0', prerelease: false },
  ])
  assert.deepEqual(checked, ['missing', '2.1.0-pre', '2.0.0'])
})

test('reports API failures to the setup fallback', async () => {
  await assert.rejects(publishedImages(async () => new Response(null, { status: 429 })), /lookup failed/)
})
