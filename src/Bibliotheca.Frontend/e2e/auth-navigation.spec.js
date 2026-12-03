import { expect, test } from '@playwright/test'

for (const viewport of [{ width: 1280, height: 800 }, { width: 390, height: 844 }]) {
  test(`signed-in navigation and reload preserve the session at ${viewport.width}px`, async ({ page, baseURL }) => {
    await page.setViewportSize(viewport)
    await page.goto('/__test__/blank')
    await page.evaluate(origin => sessionStorage.setItem(`oidc.user:${origin}:bibliotheca-e2e`, JSON.stringify({
      access_token: 'first-token', token_type: 'Bearer', profile: { sub: 'first', name: 'First Reader' },
      expires_at: Math.floor(Date.now() / 1000) + 3600,
    })), baseURL)
    const authorizationRequests = []
    page.on('request', request => {
      if (new URL(request.url()).pathname === '/connect/authorize') authorizationRequests.push(request.url())
    })

    await page.goto('/books/42')
    await expect(page.getByRole('heading', { name: 'Matilda' })).toBeVisible()
    await page.reload()
    await expect(page.getByRole('heading', { name: 'Matilda' })).toBeVisible()

    await page.goto('/unknown-route')
    await page.getByRole('link', { name: 'Go to dashboard' }).click()
    await expect(page).toHaveURL(/\/dashboard$/)
    await expect(page.getByRole('heading', { name: 'Dashboard', exact: true })).toBeVisible()
    expect(authorizationRequests).toEqual([])
  })
}

test('failed OIDC callbacks offer an explicit retry and do not loop', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await page.goto('/oidc-callback?code=invalid&state=unknown')
  await expect(page.getByRole('alert')).toContainText("Couldn't complete sign-in")
  await expect(page.getByText('Logging in...')).toHaveCount(0)
  await expect(page).toHaveURL(/\/oidc-callback\?/)
  await page.getByRole('button', { name: 'Sign in again' }).click()
  await expect(page.getByRole('button', { name: 'Entrar' })).toBeVisible()
})

test('temporary session renewal failure is shown on a direct link and can be retried', async ({ page, baseURL }) => {
  await page.goto('/__test__/blank')
  await page.evaluate(origin => sessionStorage.setItem(`oidc.user:${origin}:bibliotheca-e2e`, JSON.stringify({
    access_token: 'expired', refresh_token: 'fixture-refresh', token_type: 'Bearer',
    profile: { sub: 'first' }, expires_at: Math.floor(Date.now() / 1000) - 30,
  })), baseURL)
  await page.route('**/connect/token', route => route.fulfill({ status: 503, json: { error: 'temporarily_unavailable' } }))
  await page.goto('/books/42')
  await expect(page.getByRole('alert').filter({ hasText: "Couldn't check your session" })).toBeVisible()
  await page.unroute('**/connect/token')
  await page.getByRole('button', { name: 'Try again' }).click()
  await expect(page.getByRole('heading', { name: 'Matilda' })).toBeVisible()
})

test('temporary session failure keeps the last page visible during navigation', async ({ page, baseURL }) => {
  await page.goto('/__test__/blank')
  const sessionKey = `oidc.user:${baseURL}:bibliotheca-e2e`
  await page.evaluate(key => sessionStorage.setItem(key, JSON.stringify({
    access_token: 'first-token', refresh_token: 'fixture-refresh', token_type: 'Bearer',
    profile: { sub: 'first' }, expires_at: Math.floor(Date.now() / 1000) + 3600,
  })), sessionKey)
  await page.goto('/books/42')
  await expect(page.getByRole('heading', { name: 'Matilda' })).toBeVisible()

  await page.route('**/connect/token', route => route.fulfill({ status: 503, json: { error: 'temporarily_unavailable' } }))
  await page.evaluate(key => {
    const user = JSON.parse(sessionStorage.getItem(key))
    user.expires_at = Math.floor(Date.now() / 1000) - 30
    sessionStorage.setItem(key, JSON.stringify(user))
  }, sessionKey)
  await page.locator('nav a[href="/dashboard"]').click()
  await expect(page.getByRole('alert').filter({ hasText: "Couldn't check your session" })).toBeVisible()
  await expect(page.getByRole('heading', { name: 'Matilda' })).toBeVisible()
  await expect(page).toHaveURL(/\/books\/42$/)

  await page.unroute('**/connect/token')
  await page.getByRole('button', { name: 'Try again' }).click()
  await expect(page.getByRole('heading', { name: 'Dashboard', exact: true })).toBeVisible()
})
