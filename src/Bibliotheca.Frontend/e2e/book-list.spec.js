import { expect, test } from '@playwright/test'
for (const width of [320, 1280]) {
  test(`book list and metrics fit at ${width}px`, async ({ page, baseURL }) => {
    await page.setViewportSize({ width, height: 800 })
    await page.goto('/__test__/blank')
    await page.evaluate(origin => sessionStorage.setItem(`oidc.user:${origin}:bibliotheca-e2e`, JSON.stringify({
      access_token: 'token', token_type: 'Bearer', profile: { sub: 'reader', name: 'reader' },
      expires_at: Math.floor(Date.now() / 1000) + 3600,
    })), baseURL)
    await page.route('**/api/account/settings', route => route.fulfill({ json: { library: { booksView: 'list' } } }))
    await page.route('**/api/books?**', route => route.fulfill({ json: { total: 1,
      items: [{ id: 1, title: 'Matilda', author: 'Roald Dahl' }] } }))
    await page.goto('/books')
    await expect(page.getByRole('heading', { name: 'Books', exact: true })).toBeVisible()
    const bookList = page.getByRole('region', { name: 'Shared catalogue books' })
    await expect(bookList.getByRole('link', { name: /Matilda/ })).toBeVisible()
    const metrics = page.locator('dl[aria-label="Book counts"]')
    await expect(metrics.locator('dt')).toHaveText(['Shared catalogue', 'My reading', 'My read'])
    await expect(metrics.locator('dd')).toHaveText(['1', '1', '1'])
    await expect(metrics.locator('svg')).toHaveCount(3)
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width)
    const carousel = page.getByRole('button', { name: 'Carousels' })
    const list = page.getByRole('button', { name: 'List', exact: true })
    const organise = page.getByRole('link', { name: 'Organise unshelved books' })
    await expect(carousel.locator('svg')).toBeVisible()
    await expect(list.locator('svg')).toBeVisible()
    await expect(list).toHaveAttribute('aria-pressed', 'true')
    await expect(organise.locator('svg')).toBeVisible()
    await expect(organise).toHaveAccessibleDescription('1')
    await carousel.click()
    await expect(carousel).toHaveAttribute('aria-pressed', 'true')
    await expect(page.getByRole('heading', { name: 'Recently Added' })).toBeVisible()
  })
}
