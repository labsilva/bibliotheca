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

