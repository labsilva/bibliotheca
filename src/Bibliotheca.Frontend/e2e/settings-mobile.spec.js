import { expect, test } from '@playwright/test'

for (const size of [{ width: 320, height: 700 }, { width: 390, height: 844 }, { width: 844, height: 390 }]) {
  test(`settings controls fit ${size.width}x${size.height}`, async ({ page, baseURL }) => {
    await page.setViewportSize(size)
    await page.goto('/__test__/blank')
    await page.evaluate(origin => sessionStorage.setItem(`oidc.user:${origin}:bibliotheca-e2e`, JSON.stringify({
      access_token: 'token', token_type: 'Bearer', profile: { sub: 'first', name: 'first' },
      expires_at: Math.floor(Date.now() / 1000) + 3600,
    })), baseURL)
    await page.route('**/api/catalogue-refresh', route => route.fulfill({ json: { bookCount: 3, latest: null, errors: [] } }))
    await page.route('**/api/author-refresh', route => route.fulfill({ json: { authorCount: 3, latest: null, errors: [] } }))
    await page.goto('/settings')
    for (const tab of ['Library', 'Database']) {
      await page.getByRole('tab', { name: tab }).click()
      const panel = page.locator('.settings-page')
      await expect.poll(() => panel.evaluate(el => el.scrollWidth <= el.clientWidth)).toBe(true)
      for (const button of await panel.getByRole('button').all()) {
        if (await button.isVisible()) {
          const box = await button.boundingBox()
          expect(box.x).toBeGreaterThanOrEqual(0)
          expect(box.x + box.width, await button.textContent()).toBeLessThanOrEqual(size.width + 1)
        }
      }
    }
  })
}


test('administrators can filter, page and copy logs on mobile', async ({ page, context, baseURL }) => {
  await page.setViewportSize({ width: 320, height: 700 })
  await context.grantPermissions(['clipboard-read', 'clipboard-write'])
  await page.goto('/__test__/blank')
  await page.evaluate(origin => sessionStorage.setItem(`oidc.user:${origin}:bibliotheca-e2e`, JSON.stringify({
    access_token: 'token', token_type: 'Bearer', profile: { sub: 'first', name: 'first' },
    expires_at: Math.floor(Date.now() / 1000) + 3600,
  })), baseURL)
  await page.route('**/api/account/permissions', route => route.fulfill({ json: { canInvite: false } }))
  await page.goto('/settings')
  await expect(page.getByRole('tab', { name: 'Library' })).toBeVisible()
  await expect(page.getByRole('tab', { name: 'Logs' })).toBeHidden()

  await page.unroute('**/api/account/permissions')
  await page.route('**/api/account/permissions', route => route.fulfill({ json: { canInvite: true } }))
  const fixture = message => ({ timestamp: '2026-12-01T10:00:00Z', level: 'Error', category: 'Backend.Worker', message })
  await page.route('**/api/admin/logs*', route => {
    const query = new URL(route.request().url()).searchParams
    if (!query.has('level')) return route.fulfill({ json: { entries: [fixture('First result')] } })
    expect(query.get('level')).toBe('Error')
    expect(query.get('search')).toBe('import')
    const older = query.get('before') === 'cursor'
    return route.fulfill({ json: {
      entries: [fixture(older ? 'Older import failure' : 'Recent import failure')],
      nextCursor: older ? null : 'cursor',
    } })
  })
  await page.reload()
  await page.getByRole('tab', { name: 'Logs' }).click()
  await expect(page.getByText('First result')).toBeVisible()
  await page.getByLabel('Level').selectOption('Error')
  await page.getByLabel('Search logs').fill('import')
  await page.getByRole('button', { name: 'Apply filters' }).click()
  await expect(page.getByText('Recent import failure')).toBeVisible()
  await page.getByRole('button', { name: 'Load older entries' }).click()
  await expect(page.getByText('Older import failure')).toBeVisible()
  await page.getByRole('checkbox', { name: /Older import failure/ }).check()
  await page.getByRole('button', { name: 'Copy selected (1)' }).click()
  await expect(page.getByText('Selected entries copied.')).toBeVisible()
  expect(await page.evaluate(() => navigator.clipboard.readText())).toContain('Older import failure')
  await expect.poll(() => page.locator('.settings-page').evaluate(el => el.scrollWidth <= el.clientWidth)).toBe(true)
})
