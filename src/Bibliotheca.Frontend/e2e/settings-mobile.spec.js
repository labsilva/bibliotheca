import { expect, test } from '@playwright/test'

for (const size of [{ width: 320, height: 700 }, { width: 390, height: 844 }, { width: 844, height: 390 }, { width: 1280, height: 800 }]) {
  test(`settings controls fit ${size.width}x${size.height}`, async ({ page, baseURL }) => {
    await page.setViewportSize(size)
    await page.goto('/__test__/blank')
    await page.evaluate(origin => sessionStorage.setItem(`oidc.user:${origin}:bibliotheca-e2e`, JSON.stringify({
      access_token: 'token', token_type: 'Bearer', profile: { sub: 'first', name: 'first' },
      expires_at: Math.floor(Date.now() / 1000) + 3600,
    })), baseURL)
    await page.route('**/api/catalogue-refresh', route => route.fulfill({ json: { bookCount: 3, latest: null, errors: [] } }))
    await page.route('**/api/author-refresh', route => route.fulfill({ json: { authorCount: 3, latest: null, errors: [] } }))
    await page.route('**/api/account/permissions', route => route.fulfill({ json: { canInvite: true } }))
    await page.route('**/api/admin/backups', route => route.fulfill({ json: {
      settings: { automatic: false, intervalMinutes: 1440, rotation: false, retainCount: 7 }, backups: [],
    } }))
    await page.goto('/settings')
    const navigation = page.getByRole('navigation', { name: 'Settings categories' })
    const mobile = size.width < 900
    if (mobile) await expect(page.getByRole('heading', { name: 'Library', exact: true })).toBeHidden()

    for (const category of ['Library', 'Imports', 'Metadata', 'Data cleanup', 'Backup & restore', 'Users']) {
      const link = navigation.getByRole('link', { name: category, exact: true })
      await link.click()
      await expect(page.getByRole('heading', { name: category, exact: true, level: 2 })).toBeFocused()
      if (mobile) await expect(navigation).toBeHidden()
      else await expect(link).toHaveAttribute('aria-current', 'page')
      const panel = page.locator('.settings-page')
      await expect.poll(() => panel.evaluate(el => el.scrollWidth <= el.clientWidth)).toBe(true)
      for (const button of await panel.getByRole('button').all()) {
        if (await button.isVisible()) {
          const box = await button.boundingBox()
          expect(box.x).toBeGreaterThanOrEqual(0)
          expect(box.x + box.width, await button.textContent()).toBeLessThanOrEqual(size.width + 1)
        }
      }
      if (mobile) {
        await page.getByRole('link', { name: 'All settings' }).click()
        await expect(link).toBeFocused()
      }
    }

    await page.goto('/settings#isbn-imports')
    await expect(page.getByRole('heading', { name: 'Imports', exact: true, level: 2 })).toBeVisible()
    await expect(page.getByRole('button', { name: 'Check import status' })).toBeVisible()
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
  await expect(page.getByRole('link', { name: 'Library', exact: true })).toBeVisible()
  await expect(page.getByRole('link', { name: 'Logs', exact: true })).toBeHidden()
  await expect(page.getByRole('link', { name: 'Backup & restore', exact: true })).toBeHidden()

  await page.unroute('**/api/account/permissions')
  await page.route('**/api/account/permissions', route => route.fulfill({ json: { canInvite: true } }))
  let liveRequests = 0
  const fixture = message => ({ timestamp: '2026-12-01T10:00:00Z', level: 'Error', category: 'Backend.Worker', message })
  await page.route('**/api/admin/logs*', route => {
    const query = new URL(route.request().url()).searchParams
    if (!query.has('level')) return route.fulfill({ json: { entries: [fixture('First result')] } })
    expect(query.get('level')).toBe('Error')
    expect(query.get('search')).toBe('import')
    if (query.has('after')) {
      liveRequests++
      return route.fulfill({ json: {
        entries: query.get('after') === 'live-start' ? [fixture('Live import failure')] : [],
        liveCursor: 'live-end',
      } })
    }
    const older = query.get('before') === 'cursor'
    return route.fulfill({ json: {
      entries: [fixture(older ? 'Older import failure' : 'Recent import failure')],
      nextCursor: older ? null : 'cursor',
      liveCursor: 'live-start',
    } })
  })
  await page.reload()
  await page.getByRole('link', { name: 'Logs', exact: true }).click()
  await expect(page.getByText('First result')).toBeVisible()
  await page.getByRole('button', { name: 'Live', exact: true }).click()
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
  expect(liveRequests).toBe(0)
  await page.getByRole('button', { name: 'Paused', exact: true }).click()
  const showNew = page.getByRole('button', { name: 'Show 1 new entry' })
  await expect(showNew).toBeVisible()
  await expect(page.getByText('Live import failure')).toBeHidden()
  await showNew.click()
  await expect(page.getByText('Live import failure')).toBeVisible()
  await expect(page.getByRole('checkbox', { name: /Older import failure/ })).toBeChecked()
  await expect.poll(() => page.locator('.settings-page').evaluate(el => el.scrollWidth <= el.clientWidth)).toBe(true)
})

test('administrators can configure and run database backups on mobile', async ({ page, baseURL }) => {
  await page.setViewportSize({ width: 320, height: 700 })
  await page.goto('/__test__/blank')
  await page.evaluate(origin => sessionStorage.setItem(`oidc.user:${origin}:bibliotheca-e2e`, JSON.stringify({
    access_token: 'token', token_type: 'Bearer', profile: { sub: 'first', name: 'first' },
    expires_at: Math.floor(Date.now() / 1000) + 3600,
  })), baseURL)
  await page.route('**/api/account/permissions', route => route.fulfill({ json: { canInvite: true } }))

  let settings = { automatic: false, intervalMinutes: 1440, rotation: false, retainCount: 7 }
  const backups = []
  await page.route('**/api/admin/backups/settings', async route => {
    expect(route.request().method()).toBe('PUT')
    settings = route.request().postDataJSON()
    await route.fulfill({ status: 204 })
  })
  await page.route('**/api/admin/backups', async route => {
    if (route.request().method() === 'POST') {
      expect(route.request().headers()['requestverificationtoken']).toBe('fixture-token')
      backups.push({ name: 'bibliotheca-test.sqlite', createdAtUtc: '2026-12-02T10:00:00Z', sizeBytes: 8192 })
      await route.fulfill({ json: backups[0] })
    } else {
      await route.fulfill({ json: { settings, backups } })
    }
  })

  await page.goto('/settings?section=backup')
  await expect(page.getByText('No backups yet.')).toBeVisible()
  await page.getByLabel('Automatic backups').check()
  await page.getByLabel('Interval (minutes)').fill('60')
  await page.getByLabel('Rotate completed backups').check()
  await page.getByLabel('Number of copies to keep when rotation is enabled').fill('3')
  await page.getByRole('button', { name: 'Save settings' }).click()
  await expect(page.getByText('Backup settings saved.')).toBeVisible()
  expect(settings).toEqual({ automatic: true, intervalMinutes: 60, rotation: true, retainCount: 3 })
  await page.getByRole('button', { name: 'Back up now' }).click()
  await expect(page.getByText('Database backup completed.')).toBeVisible()
  await expect(page.getByText('bibliotheca-test.sqlite')).toBeVisible()
  await expect(page.getByText('8 KiB')).toBeVisible()
  await page.getByRole('button', { name: 'Restore', exact: true }).click()
  await expect(page.getByRole('heading', { name: 'Restore a database backup' })).toBeVisible()
  await expect(page.getByText('bash restore-database.sh --list', { exact: true })).toBeVisible()
  await expect(page.getByText('bash restore-database.sh --backup BACKUP_NAME', { exact: true })).toBeVisible()
  await expect.poll(() => page.locator('.settings-page').evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true)
})
