import { expect, test } from '@playwright/test'

test('photographs, straightens and saves a cover, then allows automatic covers again', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await page.addInitScript(() => {
    Object.defineProperty(navigator.mediaDevices, 'getUserMedia', {
      value: async () => {
        const canvas = document.createElement('canvas')
        canvas.width = 320
        canvas.height = 240
        const context = canvas.getContext('2d')
        context.fillStyle = '#0f766e'
        context.fillRect(0, 0, canvas.width, canvas.height)
        const stream = canvas.captureStream(10)
        const track = stream.getVideoTracks()[0]
        const timer = setInterval(() => {
          if (track.readyState === 'ended') {
            clearInterval(timer)
            return
          }
          context.fillStyle = '#facc15'
          context.fillRect(30, 30, 250, 180)
        }, 100)
        return stream
      },
    })
  })
  await page.goto('/__test__/blank')
  await page.evaluate(() => sessionStorage.setItem('oidc.user:http://127.0.0.1:4180:bibliotheca-e2e', JSON.stringify({
    access_token: 'first-token', token_type: 'Bearer', profile: { sub: 'first', name: 'first' },
    expires_at: Math.floor(Date.now() / 1000) + 3600,
  })))

  let manual = false
  await page.route('**/api/books/42', route => route.fulfill({ json: {
    book: {
      bookId: 42, title: 'Matilda', isbn: '9780140328721', authors: [], genres: [], tags: [], externalLinks: [],
      hasManualCover: manual,
    },
    userBook: null, shelves: [], canManage: true,
  } }))
  await page.route('**/api/books/42/cover', route => {
    if (route.request().method() === 'GET') return route.fulfill({ status: 404 })
    expect(route.request().method()).toBe('PUT')
    expect(route.request().postDataBuffer().includes(Buffer.from([0xff, 0xd8, 0xff]))).toBe(true)
    manual = true
    return route.fulfill({ status: 204 })
  })
  await page.route('**/api/books/42/cover/manual', route => {
    expect(route.request().method()).toBe('DELETE')
    manual = false
    return route.fulfill({ status: 204 })
  })

  await page.goto('/books/42')
  await page.getByRole('button', { name: 'Photograph cover' }).click()
  const editor = page.getByRole('dialog', { name: 'Photograph cover' })
  await editor.getByRole('button', { name: 'Open camera' }).click()
  await editor.getByRole('button', { name: 'Take photo' }).click()
  await editor.getByRole('button', { name: 'Rotate right' }).click()
  await editor.getByRole('button', { name: 'Top left' }).press('Shift+ArrowRight')
  await editor.getByRole('button', { name: 'Bottom right' }).press('Shift+ArrowLeft')
  await editor.getByRole('button', { name: 'Preview cover' }).click()
  const preview = editor.getByRole('img', { name: 'Corrected cover preview' })
  await expect(preview).toBeVisible()
  expect(await preview.evaluate(image => image.naturalWidth < image.naturalHeight)).toBe(true)
  await editor.getByRole('button', { name: 'Save cover' }).click()
  await expect(editor).toHaveCount(0)
  const automatic = page.getByRole('button', { name: 'Use automatic cover' })
  await expect(automatic).toBeVisible()
  await automatic.click()
  await expect(automatic).toHaveCount(0)
  expect(manual).toBe(false)
})
