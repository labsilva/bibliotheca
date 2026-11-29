import { expect, test } from '@playwright/test'

const api = 'http://127.0.0.1:49236'
const user = { username: 'smoke-reader', password: 'Test-reader-9876!' }

test('signs in through the real API and persists a library preference', async ({ page }) => {
  await page.goto(api + '/account/register')
  await page.locator('#invitecode').fill('test-only-bootstrap-code-with-at-least-32-characters')
  await page.locator('#username').fill(user.username)
  await page.locator('#name').fill('Smoke Reader')
  await page.locator('#email').fill('smoke-reader@example.invalid')
  await page.locator('#password').fill(user.password)
  await page.getByRole('button', { name: 'Register' }).click()
  await expect(page).toHaveURL(/\/account\/login$/)

  await page.goto('/settings')
  await expect(page).toHaveURL(/\/account\/login\?/)
  await page.locator('#username').fill(user.username)
  await page.locator('#password').fill(user.password)
  await page.getByRole('button', { name: 'Entrar' }).click()
  await expect(page).toHaveURL('http://localhost:5173/settings')

  const toggle = page.locator('.settings-toggle').filter({ hasText: 'Show Reading Books' }).getByRole('switch')
  await expect(toggle).toHaveAttribute('aria-checked', 'true')
  const saved = page.waitForResponse(response => response.url() === api + '/api/account/settings'
    && response.request().method() === 'PATCH')
  await toggle.click()
  expect((await saved).ok()).toBe(true)
  const loaded = page.waitForResponse(response => response.url() === api + '/api/account/settings'
    && response.request().method() === 'GET')
  await page.reload()
  const response = await loaded
  const body = await response.json()
  expect((typeof body === 'string' ? JSON.parse(body) : body).library.showReadingBooks).toBe(false)
  await expect(toggle).toHaveAttribute('aria-checked', 'false')

  const authorization = await response.request().headerValue('authorization')
  const replay = await page.request.post(api + '/api/fetch/process', { headers: { authorization } })
  expect(replay.status()).toBe(404)
})
