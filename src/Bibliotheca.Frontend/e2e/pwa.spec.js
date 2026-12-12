import { expect, test } from '@playwright/test'

const sessionKey = 'oidc.user:http://127.0.0.1:4180:bibliotheca-e2e'

async function setSession(page, account) {
  await page.evaluate(({ key, account }) => {
    sessionStorage.setItem(key, JSON.stringify({
      access_token: account + '-token',
      token_type: 'Bearer',
      profile: { sub: account, name: account },
      expires_at: Math.floor(Date.now() / 1000) + 3600,
    }))
  }, { key: sessionKey, account })
}

test.beforeEach(async ({ page }) => {
  await page.goto('/__test__/blank')
  await setSession(page, 'first')
})

for (const viewport of [{ width: 1280, height: 800 }, { width: 390, height: 844 }]) {
  test(`title search queues the selected edition at ${viewport.width}px`, async ({ page }) => {
    await page.setViewportSize(viewport)
    await page.route('**/api/external-editions/search?**', route => {
      const query = new URL(route.request().url()).searchParams
      expect(query.get('title')).toBe('Matilda')
      expect(query.get('author')).toBe('Roald Dahl')
      return route.fulfill({ json: {
        failedProviders: ['googleBooks'],
        items: [
          {
            externalId: 'OL1M', title: 'Matilda', author: 'Roald Dahl', language: 'eng', publisher: 'Puffin', year: 1988,
            sources: [{ providerId: 'openLibrary', externalId: 'OL1M', name: 'Open Library', url: 'https://openlibrary.org/books/OL1M' }],
          },
          {
            externalId: 'OL2M', title: 'Matilda (English edition)', bookId: 42,
            sources: [{ providerId: 'openLibrary', externalId: 'OL2M', name: 'Open Library' }],
          },
        ],
      } })
    })
    await page.route('**/api/library/shelves', route => route.fulfill({ json: { shelves: [{ shelveId: 1, shelve: 'Favorites' }] } }))
    await page.route('**/api/external-editions/import', route => {
      expect(route.request().postDataJSON()).toEqual({ providerId: 'openLibrary', externalId: 'OL1M', shelfId: 1 })
      return route.fulfill({ status: 202, json: { status: 'queued' } })
    })
    await page.goto('/dashboard')
    const add = page.getByRole('button', { name: 'Add book', exact: true })
    await add.press('Enter')
    const dialog = page.getByRole('dialog', { name: 'Add book' })
    await dialog.getByRole('button', { name: 'Search by title' }).press('Enter')
    await dialog.getByLabel('Title', { exact: true }).fill('Matilda')
    await dialog.getByLabel('Author (optional)').fill('Roald Dahl')
    await dialog.getByLabel('Author (optional)').press('Enter')
    await expect(dialog.getByText('Some providers did not respond. Showing available results.')).toBeVisible()
    await expect(dialog.getByRole('link', { name: 'Open Library' })).toHaveAttribute('href', 'https://openlibrary.org/books/OL1M')
    await expect(dialog.getByRole('link', { name: 'Open book' })).toHaveAttribute('href', '/books/42')
    await dialog.getByRole('button', { name: 'Choose edition' }).press('Enter')
    await dialog.getByLabel('Destination shelf').selectOption('1')
    await dialog.getByRole('button', { name: 'Add edition' }).press('Enter')
    await expect(page.getByText('Book queued for import.')).toBeVisible()
    await expect(dialog).toHaveCount(0)
    await expect(add).toBeFocused()
  })
}

test('settings shows provider readiness in the mobile PWA and handles offline mode', async ({ page, context }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await page.route('**/api/external-editions/providers', route => route.fulfill({ json: [
    { id: 'openLibrary', name: 'Open Library', state: 'active', available: true },
    { id: 'googleBooks', name: 'Google Books', state: 'requiresConfiguration', available: false },
    { id: 'fixture', name: 'Disabled fixture', state: 'disabled', available: false },
  ] }))
  await page.goto('/settings')
  await page.getByRole('navigation', { name: 'Settings categories' })
    .getByRole('link', { name: 'Metadata', exact: true }).click()
  await expect(page.getByRole('heading', { name: 'Title search providers' })).toBeVisible()
  await expect(page.getByText('Active · Available')).toBeVisible()
  await expect(page.getByText('Needs configuration')).toBeVisible()
  await expect(page.getByText('Disabled', { exact: true })).toBeVisible()
  await expect.poll(() => page.evaluate(() => navigator.serviceWorker.controller !== null)).toBe(true)
  await page.unroute('**/api/external-editions/providers')
  await context.setOffline(true)
  await page.reload()
  await expect(page.getByText('Could not load search providers.')).toBeVisible()
})

test('the homepage connects personal reading, tasks and the reading year', async ({ page }) => {
  const stats = {
    currentYearReadBooks: { count: 2 }, readBooks: { count: 79 }, totalPagesRead: { count: 42715 },
    currentBooks: [{ id: 42, title: 'Matilda', author: 'Roald Dahl' }, { id: 44, title: 'Fahrenheit 451', author: 'Ray Bradbury', readingStartedAtUtc: '2026-01-03T19:00:00Z' }],
    readingBooks: { count: 2 }, unreadBooks: { count: 9 },
    genres: [{ id: 1, name: 'Fiction', count: 15 }], unclassifiedBooks: 3,
    topAuthors: [{ id: 1, name: 'Roald Dahl', count: 4 }],
    nextBooks: [{ id: 43, title: 'Next book', shelf: 'Favorites' }],
    unshelvedCount: 2, activeImports: 1, recentFailedImports: 1,
    readByMonth: [2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
    activity: [{ id: 42, title: 'Matilda', date: '2026-01-12T12:00:00' }],
    shelves: [{ name: 'Favorites', count: 1 }],
  }
  await page.route('**/api/dashboard', route => route.fulfill({ json: stats }))
  await page.route('**/api/library/books?**', route => {
    const query = new URL(route.request().url()).searchParams
    const filtered = query.get('genreId') === '1' || query.get('authorId') === '1'
    return route.fulfill({ json: { total: filtered ? 1 : 0, items: filtered ? [{ id: 45, title: 'Filtered book' }] : [] } })
  })
  await page.route('**/api/library/unshelved/books', route => route.fulfill({ json: [] }))
  await page.goto('/dashboard')
  await expect(page.getByRole('link', { name: 'Open book' })).toHaveAttribute('href', '/books/42')
  await page.getByRole('button', { name: 'Next book' }).click()
  await expect(page.getByRole('link', { name: 'Open book' })).toHaveAttribute('href', '/books/44')
  await page.getByRole('button', { name: 'Next book' }).click()
  await expect(page.getByRole('link', { name: 'Open book' })).toHaveAttribute('href', '/books/42')
  const library = page.getByRole('region', { name: 'My library' })
  await expect(library.getByText('90 books', { exact: true })).toBeVisible()
  await expect(library.getByRole('region', { name: 'Books by genre' })).toContainText('Unclassified')
  await expect(library.getByRole('region', { name: 'Top authors' })).toContainText('Roald Dahl')
  for (const [label, filter] of [['Fiction', 'genreId'], ['Roald Dahl', 'authorId']]) {
    await library.getByRole('link', { name: label }).click()
    await expect(page).toHaveURL(new RegExp('/library[?]' + filter + '=1'))
    await expect(page.getByRole('link', { name: 'Filtered book', exact: false })).toBeVisible()
    await page.goBack()
  }
  await expect(page.getByRole('link', { name: 'Organise' })).toHaveAttribute('href', '/library/unshelved')
  await expect(page.getByRole('link', { name: 'See my unread books' })).toHaveAttribute('href', '/library#unread-books')
  await expect(page.getByRole('list', { name: 'Books finished by month' }).getByRole('listitem')).toHaveCount(12)
  await expect(page.locator('.timeline time')).toHaveAttribute('datetime', stats.activity[0].date)
  await expect(page.locator('.shelves').getByRole('link', { name: 'Favorites (1)' })).toBeVisible()

  const screenshotDir = process.env.BIBLIOTHECA_SCREENSHOTS
  if (screenshotDir) await page.screenshot({ path: screenshotDir + '/homepage-desktop.png', fullPage: true })
  await page.setViewportSize({ width: 390, height: 844 })
  await page.reload()
  await expect(page.getByRole('button', { name: 'Fechar menu lateral' })).toHaveCount(0)
  const reading = page.getByRole('region', { name: 'Reading now' })
  await expect(reading.getByRole('link', { name: 'Open book' })).toHaveAttribute('href', '/books/42')
  const touch = await page.context().newCDPSession(page)
  await touch.send('Emulation.setTouchEmulationEnabled', { enabled: true })
  const card = await reading.boundingBox()
  const x = card.x + card.width / 2
  const y = card.y + card.height / 2
  async function swipe(dx, dy) {
    await touch.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [{ x, y }] })
    await touch.send('Input.dispatchTouchEvent', { type: 'touchMove', touchPoints: [{ x: x + dx, y: y + dy }] })
    await touch.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] })
  }
  await swipe(-110, 0)
  await expect(reading.getByRole('link', { name: 'Open book' })).toHaveAttribute('href', '/books/44')
  await swipe(110, 0)
  await expect(reading.getByRole('link', { name: 'Open book' })).toHaveAttribute('href', '/books/42')
  await swipe(10, -85)
  await expect(reading.getByRole('link', { name: 'Open book' })).toHaveAttribute('href', '/books/42')
  await reading.getByRole('button', { name: 'Previous book' }).click()
  await expect(reading.getByRole('link', { name: 'Open book' })).toHaveAttribute('href', '/books/44')
  await touch.detach()
  await expect(page.locator('.featured-book time')).toHaveAttribute('datetime', '2026-01-03T19:00:00Z')
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390)
  if (screenshotDir) await page.screenshot({ path: screenshotDir + '/homepage-mobile.png', fullPage: true })

  await page.getByRole('link', { name: 'Organise' }).click()
  await expect(page.getByRole('heading', { name: 'Unshelved books' })).toBeVisible()
})

test('rating preview, keyboard selection and Escape respect persisted reading data', async ({ page }) => {
  let rating = 2
  await page.route('**/api/wishlist', route => route.fulfill({ status: 503, json: {} }))
  await page.route('**/api/books/42', route => route.fulfill({ json: {
    book: { bookId: 42, title: 'Matilda', authors: [] },
    userBook: { rating, readingStatus: 'Read', shelve: { shelveName: 'Favorites' } },
    shelves: [{ shelveName: 'Favorites' }],
  } }))
  await page.route('**/api/books/42/rating', route => {
    rating = route.request().postDataJSON().rating
    return route.fulfill({ json: {} })
  })
  await page.goto('/books/42')
  await expect(page.getByRole('button', { name: 'Refresh metadata' }).locator('svg')).toBeVisible()
  await expect(page.getByText('Could not load your wishlist.')).toBeVisible()
  const stars = page.getByRole('radiogroup').getByRole('radio')
  await stars.nth(3).hover()
  await expect(page.locator('.star-btn.active')).toHaveCount(4)
  expect(rating).toBe(2)
  const reading = page.getByRole('button', { name: 'Read ▼' })
  await reading.hover()
  await expect(page.locator('.star-btn.active')).toHaveCount(2)
  await expect(stars.nth(1)).toHaveAttribute('tabindex', '0')
  await stars.nth(1).focus()
  await stars.nth(1).press('ArrowRight')
  await expect(stars.nth(2)).toBeFocused()
  await stars.nth(2).press('Enter')
  await expect(stars.nth(2)).toHaveAttribute('aria-checked', 'true')
  await page.reload()
  await expect(stars.nth(2)).toHaveAttribute('aria-checked', 'true')
  await reading.press('ArrowDown')
  await expect(page.getByRole('option', { name: 'Read', exact: true })).toBeFocused()
  await page.getByRole('option', { name: 'Read', exact: true }).press('Escape')
  await expect(page.getByRole('listbox', { name: 'Reading status' })).toHaveCount(0)
  await expect(reading).toBeFocused()
  await expect(reading).toHaveAttribute('aria-expanded', 'false')
})

test.describe('reading date', () => {
  test.use({ timezoneId: 'America/Los_Angeles' })

  test('defaults to the local day and keeps the chosen date after reload on mobile', async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 })
    await page.clock.setFixedTime(new Date('2026-11-21T02:00:00Z'))
    let readingStatus = 'Unread'
    let readingDate = null
    await page.route('**/api/books/42', route => route.fulfill({ json: {
      book: { bookId: 42, title: 'Matilda', authors: [] },
      userBook: { readingStatus, shelve: { shelveName: 'Favorites' } },
      shelves: [{ shelveName: 'Favorites' }], readingDate,
    } }))
    await page.route('**/api/books/42/status', route => {
      const payload = route.request().postDataJSON()
      readingStatus = payload.status
      readingDate = payload.readingDate
      return route.fulfill({ status: 200 })
    })
    await page.goto('/books/42')

    const status = page.getByRole('button', { name: 'Unread ▼' })
    const date = page.getByLabel('Reading date')
    async function markRead() {
      await status.press('ArrowDown')
      await page.getByRole('option', { name: 'Read', exact: true }).press('Enter')
      await expect(date).toHaveValue('2026-11-20')
      await expect(date).toBeFocused()
    }

    await markRead()
    await date.fill('2023-04-10')
    await date.press('Escape')
    await expect(date).toHaveCount(0)
    await expect(status).toBeFocused()
    expect(readingStatus).toBe('Unread')
    expect(readingDate).toBeNull()

    await markRead()
    await date.fill('2024-02-29')
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390)
    await page.getByRole('button', { name: 'Save', exact: true }).click()
    await expect(page.locator('time[datetime="2024-02-29"]')).toHaveText('2024-02-29')
    expect(readingStatus).toBe('Read')
    expect(readingDate).toBe('2024-02-29')
    await page.reload()
    await expect(page.locator('time[datetime="2024-02-29"]')).toHaveText('2024-02-29')
  })
})

test('registered user statistics fit the mobile settings page', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await page.route('**/api/users?**', route => route.fulfill({ json: {
    items: [{
      id: 1, username: 'reader', fullName: 'Example Reader',
      email: 'a.long.account.email.address@an-example-domain.invalid',
      bookCount: 4, read: 1, reading: 1, unread: 2,
    }], total: 1, page: 1, pageSize: 20,
  } }))
  await page.goto('/settings')
  await page.getByRole('navigation', { name: 'Settings categories' })
    .getByRole('link', { name: 'Users', exact: true }).click()
  const directory = page.getByRole('region', { name: 'Registered users' })
  await expect(directory.getByText('Example Reader')).toBeVisible()
  await expect(directory.getByText('4 books', { exact: true })).toBeVisible()
  await expect(directory.getByText('Read: 1 · Reading: 1 · Unread: 2')).toBeVisible()
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390)
})

test('the installed worker removes old private caches and does not reuse a previous account’s library offline', async ({ page, context }) => {
  await page.evaluate(async () => {
    const cache = await caches.open('api')
    await cache.put('/api/library/books?list=read&page=0&size=10', new Response(JSON.stringify({
      items: [{ id: 101, title: 'First reader’s private book' }],
    }), { headers: { 'content-type': 'application/json' } }))
  })
  await page.goto('/library')
  await expect(page.getByText('First reader’s private book')).toBeVisible()
  await expect.poll(() => page.evaluate(() => navigator.serviceWorker.controller !== null)).toBe(true)
  await expect.poll(() => page.evaluate(async () => (await caches.keys()).includes('api'))).toBe(false)

  await page.reload()
  await expect(page.getByText('First reader’s private book')).toBeVisible()

  await context.setOffline(true)
  await setSession(page, 'second')
  await page.reload({ waitUntil: 'domcontentloaded' })
  await expect(page.getByRole('heading', { name: 'Read books', exact: true })).toBeVisible()
  await expect(page.getByText('First reader’s private book')).toHaveCount(0)

  const result = await page.evaluate(async () => {
    const url = '/api/library/books?list=read&page=0&size=10'
    try {
      await fetch(url, { headers: { Authorization: 'Bearer second-token' } })
      return 'served'
    } catch {
      return 'offline'
    }
  })
  expect(result).toBe('offline')

  await context.setOffline(false)
  await page.reload()
  await expect(page.getByText('Second reader’s private book')).toBeVisible()
  await expect(page.getByText('First reader’s private book')).toHaveCount(0)
})

test('keyboard search highlights a result and opens its book', async ({ page }) => {
  await page.goto('/dashboard')
  const search = page.getByRole('combobox', { name: 'Search catalogue' })
  await search.fill('Matilda')
  const result = page.getByRole('option', { name: /Matilda/ })
  await expect(result).toBeVisible()
  expect((await page.locator('.search-panel').boundingBox()).width).toBe((await search.locator('..').boundingBox()).width)
  await expect(page.getByRole('list', { name: 'Wishlist actions for matching books' })).toHaveCount(0)
  await search.press('ArrowDown')
  await expect(result).toHaveAttribute('aria-selected', 'true')
  await search.press('Enter')
  await expect(page).toHaveURL(/\/books\/42$/)
  await expect(page.getByRole('heading', { name: 'Matilda' })).toBeVisible()
})

test('search fits author names, portraits and category pills on mobile', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  const photoUrl = 'http://127.0.0.1:4180/logo.png?portrait'
  const brokenPhoto = 'http://127.0.0.1:4180/portrait-missing.jpg'
  await page.route(brokenPhoto, route => route.fulfill({ status: 404 }))
  await page.route('**/api/search?**', route => route.fulfill({ json: [
    { area: 'Author', id: '1', title: 'Peter V. Brett', photoUrl },
    { area: 'Author', id: '2', title: 'William Peter Blatty', photoUrl: brokenPhoto },
  ] }))
  await page.goto('/dashboard')
  await expect(page.getByRole('link', { name: 'Settings' })).toHaveCount(0)
  const profile = page.getByRole('button', { name: 'Profile' })
  await profile.click()
  await expect(page.getByRole('menuitem', { name: 'Logout' })).toBeVisible()
  await expect(page.getByRole('menu').getByText('Scalar')).toHaveCount(0)
  await page.getByRole('menuitem', { name: 'Settings' }).click()
  await expect(page).toHaveURL(/\/settings$/)
  await expect(profile).toHaveAttribute('aria-expanded', 'false')
  await page.goBack()

  const search = page.getByRole('combobox', { name: 'Search catalogue' })
  await search.fill('Pet')
  const result = page.getByRole('option', { name: /Peter V. Brett/ })
  await expect(result.locator('img')).toHaveAttribute('src', photoUrl)
  await expect(result.locator('.pill')).toHaveText('Author')
  const withoutPhoto = page.getByRole('option', { name: /William Peter Blatty/ })
  await expect(withoutPhoto.locator('.author-thumb')).toHaveText('WB')
  const name = withoutPhoto.locator('.result-title')
  const box = await name.boundingBox()
  expect(box.width).toBeGreaterThan(85)
  expect(box.height).toBeLessThan(55)
  expect((await page.locator('.search-panel').boundingBox()).width).toBe((await search.locator('..').boundingBox()).width)
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390)
})

test('offline settings survive a reload, stay with their account and sync when back online', async ({ page, context }) => {
  const settingsLoaded = page.waitForResponse(response =>
    response.url().endsWith('/api/account/settings') && response.request().method() === 'GET',
  )
  await page.goto('/settings')
  await settingsLoaded
  const readCount = page.locator('.settings-number').filter({
    has: page.getByText('Read books count', { exact: true }),
  })
  const input = readCount.getByRole('spinbutton')
  await expect(input).toHaveValue('10')
  await expect.poll(() => page.evaluate(() => navigator.serviceWorker.controller !== null)).toBe(true)

  await context.setOffline(true)
  await readCount.getByRole('button', { name: 'Aumentar' }).click()
  await expect(input).toHaveValue('11')
  await page.reload({ waitUntil: 'domcontentloaded' })
  await expect(input).toHaveValue('11')

  await setSession(page, 'second')
  await page.reload({ waitUntil: 'domcontentloaded' })
  await expect(input).toHaveValue('10')

  await setSession(page, 'first')
  await page.reload({ waitUntil: 'domcontentloaded' })
  await expect(input).toHaveValue('11')

  const synced = page.waitForResponse(response =>
    response.url().endsWith('/api/account/settings') && response.request().method() === 'PATCH',
  )
  await context.setOffline(false)
  const response = await synced
  expect(response.ok()).toBe(true)
  expect(response.request().postDataJSON().library.readBooksCount).toBe(11)
  expect(response.request().headers().authorization).toBe('Bearer first-token')
})

test('a rejected ISBN import can be retried successfully', async ({ page }) => {
  await page.goto('/dashboard')
  const open = page.getByRole('button', { name: 'Add book', exact: true })
  const isbn = page.getByRole('dialog', { name: 'Add book' }).getByLabel('ISBN', { exact: true })
  const value = '9780140328721'
  await open.click()
  await isbn.fill(value)
  const failed = page.waitForResponse(response => response.url().includes('/api/books/fetch?'))
  await isbn.press('Enter')
  expect((await failed).status()).toBe(503)
  await expect(page.getByText(/Could not queue the book|Erro ao iniciar obtenção/)).toBeVisible()

  // Older builds close the dialog after submission; reopen it if necessary.
  if (!(await isbn.isVisible())) await open.click()
  await isbn.fill(value)
  const retried = page.waitForResponse(response => response.url().includes('/api/books/fetch?'))
  await isbn.press('Enter')
  expect((await retried).status()).toBe(200)
  await expect(page.getByText(/Book queued for import|O livro vai ser obtido/)).toBeVisible()
})

async function installTestCamera(page) {
  await page.addInitScript(() => {
    const canvas = document.createElement('canvas')
    canvas.width = 480
    canvas.height = 180
    const frame = canvas.getContext('2d')
    const stream = canvas.captureStream(15)
    Object.defineProperty(navigator.mediaDevices, 'getUserMedia', { value: async () => stream })
    let modules
    function drawBarcode() {
      frame.fillStyle = 'white'
      frame.fillRect(0, 0, canvas.width, canvas.height)
      if (modules) {
        frame.fillStyle = 'black'
        for (let i = 0; i < modules.length; i++) {
          if (modules[i] === '1') frame.fillRect((i + 12) * 4, 10, 4, 155)
        }
      }
      requestAnimationFrame(drawBarcode)
    }
    requestAnimationFrame(drawBarcode)
    window.showTestBarcode = isbn => {
      const left = ['0001101', '0011001', '0010011', '0111101', '0100011', '0110001', '0101111', '0111011', '0110111', '0001011']
      const invert = bits => [...bits].map(bit => bit === '1' ? '0' : '1').join('')
      const digits = [...isbn].map(Number)
      const leftCode = digits.slice(1, 7).map((digit, i) =>
        'LGGLGL'[i] === 'L' ? left[digit] : [...invert(left[digit])].reverse().join(''),
      ).join('')
      const rightCode = digits.slice(7).map(digit => invert(left[digit])).join('')
      modules = '101' + leftCode + '01010' + rightCode + '101'
    }
  })
}

test('a live barcode scan fills the ISBN field and closes the scanner on mobile', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await installTestCamera(page)
  await page.goto('/dashboard')
  await page.getByRole('button', { name: 'Add book', exact: true }).click()
  await page.getByRole('button', { name: 'Scan barcode' }).click()
  const scanner = page.getByRole('dialog', { name: 'Scan barcode' })
  await expect(scanner.getByText('Align the book’s ISBN barcode inside the guide.')).toBeVisible()
  await page.evaluate(() => window.showTestBarcode('9780140328721'))
  await expect(scanner).toHaveCount(0)
  await expect(page.getByRole('textbox')).toHaveValue('9780140328721')
})

test('a live scan queues a batch and reopens its persisted progress on mobile', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await installTestCamera(page)
  const imports = []
  await page.route('**/api/library/shelves', route =>
    route.fulfill({ json: { shelves: [{ shelveId: 5, shelve: 'Fiction' }] } }))
  await page.route('**/api/imports', route => {
    if (!imports.length) return route.fulfill({ json: [] })
    const failed = imports.reduce((n, entry) => n + entry.failed, 0)
    return route.fulfill({ json: [{
      id: imports[0].batchId, shelfId: 5, createdAtUtc: imports[0].createdAtUtc,
      total: imports.length, succeeded: imports.length - failed, failed, pending: 0, isbnFailureCount: failed,
      status: failed ? 'completedWithErrors' : 'completed',
    }] })
  })
  await page.route('**/api/imports/*/failures?*', route => {
    const items = imports.flatMap(entry => entry.isbnFailures.map(failure => ({ ...failure, importId: entry.id })))
    return route.fulfill({ json: { page: 0, total: items.length, items } })
  })
  await page.route('**/api/fetch/isbn', route => {
    const { isbns, batchId, shelfId, initialReadingStatus } = route.request().postDataJSON()
    expect(initialReadingStatus).toBe('Read')
    expect(shelfId).toBe(5)
    expect(isbns).toHaveLength(1)
    expect(batchId).toBe(imports[0]?.batchId ?? batchId)
    const failure = isbns[0] === '9780140328752'
    const entry = {
      id: 'scan-' + imports.length, batchId, shelfId,
      createdAtUtc: new Date().toISOString(), total: 1, succeeded: 0, failed: 0, status: 'queued',
    }
    imports.unshift({
      ...entry, succeeded: failure ? 0 : 1, failed: failure ? 1 : 0,
      status: failure ? 'completedWithErrors' : 'completed',
      isbnFailures: failure ? [{ isbn: isbns[0], position: 0, reason: 'No metadata was found.\ngoodreads: Upstream did not provide a usable page (HTTP 202)' }] : [],
    })
    return route.fulfill({ status: 202, json: entry })
  })

  await page.goto('/dashboard')
  const open = page.getByRole('button', { name: 'Add book', exact: true })
  await open.click()
  const dialog = page.getByRole('dialog', { name: 'Add book' })
  await dialog.getByRole('button', { name: 'Scan a batch' }).click()
  await dialog.getByLabel('Destination shelf').selectOption('5')
  await dialog.getByLabel('Initial reading status').selectOption('Read')
  await dialog.getByRole('button', { name: 'Start camera' }).click()
  await expect(dialog.locator('video')).toBeVisible()
  await expect(dialog.getByLabel('Initial reading status')).toBeDisabled()
  await page.evaluate(() => window.showTestBarcode('9780140328721'))
  await expect(dialog.getByText('1 queued for import')).toBeVisible()
  await page.evaluate(() => window.showTestBarcode('9780140328752'))
  await expect(dialog.getByText('2 queued for import')).toBeVisible()
  await page.evaluate(() => window.showTestBarcode('9780140328721'))
  await expect(dialog.locator('video')).toBeVisible()
  await dialog.getByRole('button', { name: 'Finish batch' }).click()
  await expect(dialog.getByText('1 of 2 imported, 1 failed, 0 pending')).toBeVisible()
  await expect(dialog.locator('video')).toHaveCount(0)
  await page.reload()
  await open.click()
  await dialog.getByRole('button', { name: 'Import history' }).click()
  await expect(dialog.getByText('1 of 2 imported, 1 failed, 0 pending')).toBeVisible()
  await dialog.getByText('Failed ISBNs', { exact: true }).click()
  await expect(dialog.getByText('No metadata was found.')).toBeVisible()
  await expect(dialog.getByRole('list', { name: 'Extractor attempts' })).toContainText('goodreads: Upstream did not provide a usable page (HTTP 202)')
  expect(imports).toHaveLength(2)
})

test('the mobile wishlist lets a reader choose a shelf and remove the saved edition', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  const item = {
    id: 21, title: 'Wishlist edition', author: 'Fixture author',
    providerId: 'fixture', externalId: 'edition-2', sourceUrl: 'https://example.invalid/edition-2',
  }
  let saved = true
  await page.route('**/api/wishlist', route => {
    if (route.request().method() === 'POST') {
      expect(route.request().headers()['requestverificationtoken']).toBe('fixture-token')
      expect(route.request().postDataJSON()).toEqual({ providerId: 'fixture', externalId: 'edition-2' })
      saved = true
      return route.fulfill({ json: item })
    }
    return route.fulfill({ json: saved ? [item] : [] })
  })
  await page.route('**/api/wishlist/21', route => {
    expect(route.request().method()).toBe('DELETE')
    saved = false
    return route.fulfill({ status: 204 })
  })
  await page.route('**/api/library/shelves', route => route.fulfill({
    json: { shelves: [{ shelveId: 7, shelve: 'Fiction' }] },
  }))
  await page.route('**/api/external-editions/import', route => {
    expect(route.request().postDataJSON()).toEqual({
      providerId: 'fixture', externalId: 'edition-2', shelfId: 7,
    })
    return route.fulfill({ status: 202, json: {} })
  })

  await page.goto('/wishlist')
  await expect(page.getByRole('link', { name: 'Wishlist edition' })).toHaveAttribute('href', item.sourceUrl)
  await page.getByRole('button', { name: 'Add to collection' }).click()
  const dialog = page.getByRole('dialog', { name: 'Add to collection' })
  await expect(dialog).toBeVisible()
  expect((await dialog.boundingBox()).y).toBeGreaterThan(400)
  await page.keyboard.press('Escape')
  await expect(dialog).toBeHidden()
  await expect(page.getByRole('button', { name: 'Add to collection' })).toBeFocused()
  await page.getByRole('button', { name: 'Add to collection' }).click()
  await dialog.getByLabel('Destination shelf').selectOption('7')
  await dialog.getByRole('button', { name: 'Add to collection' }).click()
  await expect(page.getByText('Queued for import into your collection.')).toBeVisible()
  await expect(page.getByRole('link', { name: 'Wishlist edition' })).toBeVisible()
  await page.getByRole('button', { name: 'Remove Wishlist edition from wishlist' }).click()
  await expect(page.getByText(/Your wishlist is empty/)).toBeVisible()
  const undo = page.getByRole('button', { name: 'Undo' })
  await expect(undo).toBeFocused()
  await undo.click()
  await expect(page.getByRole('link', { name: 'Wishlist edition' })).toBeVisible()
  await expect(page.getByRole('status')).toContainText('Restored to your wishlist.')
})

test('wishlist visibility and shared lists work in the mobile PWA', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  let isPublic = false
  await page.route('**/api/wishlist', route => route.fulfill({ json: [] }))
  await page.route('**/api/wishlist/visibility', async route => {
    if (route.request().method() === 'PUT') {
      isPublic = route.request().postDataJSON().isPublic
      return route.fulfill({ status: 204 })
    }
    return route.fulfill({ json: { isPublic } })
  })
  await page.route('**/api/wishlist/shared', route => route.fulfill({ json: [{ id: 7, name: 'Other reader' }] }))
  await page.route('**/api/wishlist/shared/7', route => route.fulfill({ json: [
    { id: 1, title: 'The other reader’s book', author: 'An Author' },
  ] }))

  await page.goto('/wishlist')
  const visibility = page.getByLabel(/^Wishlist visibility:/)
  await expect(visibility).toHaveAccessibleName('Wishlist visibility: Private')
  const publicOption = page.getByRole('button', { name: /^Public/ })
  await visibility.press('Enter')
  await expect(publicOption).toBeVisible()
  await publicOption.press('Escape')
  await expect(publicOption).toBeHidden()
  await expect(visibility).toBeFocused()
  await visibility.click()
  await publicOption.click()
  await expect(visibility).toHaveAccessibleName('Wishlist visibility: Public')
  await page.reload()
  await expect(visibility).toHaveAccessibleName('Wishlist visibility: Public')
  await visibility.click()
  await page.getByRole('button', { name: 'Private', exact: true }).click()
  await expect(visibility).toHaveAccessibleName('Wishlist visibility: Private')

  await page.getByRole('button', { name: 'Shared wishlists', exact: true }).click()
  const shared = page.getByRole('dialog', { name: 'Shared wishlists' })
  await shared.getByRole('button', { name: 'Other reader' }).click()
  await expect(page.getByText('The other reader’s book', { exact: true })).toBeVisible()
  await expect(shared.getByRole('button', { name: /remove/i })).toHaveCount(0)
  await shared.getByRole('button', { name: 'Close shared wishlists' }).click()
  await expect(shared).toBeHidden()
})

test('moves a filtered shelf selection in bulk and can undo on mobile', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  const books = Array.from({ length: 40 }, (_, index) => ({
    id: index + 1,
    title: index < 38 ? `River ${index + 1}` : `Mountain ${index + 1}`,
    author: 'Fixture author',
    cover: '/logo.png',
    status: 'Unread',
  }))
  const ids = books.slice(0, 38).map(book => book.id)
  await page.route('**/api/library/shelves', route => route.fulfill({ json: { shelves: [
    { shelveId: 1, shelve: 'Livros' }, { shelveId: 2, shelve: 'Ficção' },
  ] } }))
  await page.route('**/api/library/shelves/Livros/books', route => route.fulfill({ json: books }))
  await page.route('**/api/library/shelves/Livros/move-books', route => {
    expect(route.request().method()).toBe('PUT')
    expect(route.request().postDataJSON()).toEqual({ destination: 'Ficção', bookIds: ids })
    return route.fulfill({ status: 204 })
  })
  await page.route('**/api/library/shelves/*/move-books', route => {
    if (!decodeURIComponent(route.request().url()).includes('/Ficção/')) return route.fallback()
    expect(route.request().postDataJSON()).toEqual({ destination: 'Livros', bookIds: ids })
    return route.fulfill({ status: 204 })
  })

  await page.goto('/library/shelve/Livros')
  await page.getByRole('button', { name: 'Select books' }).click()
  const search = page.getByPlaceholder('Search shelf...')
  await search.fill('River')
  await page.getByRole('button', { name: 'Select all 38 results' }).click()
  const actions = page.getByRole('region', { name: 'Book selection actions' })
  await expect(actions).toBeInViewport({ ratio: 1 })
  await expect(actions.getByRole('button', { name: 'Mark as read' })).toBeVisible()
  await expect(page.getByRole('link', { name: 'Go back' })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Cancel selection' })).toBeVisible()
  await actions.getByRole('button', { name: 'Move 38 books' }).click()
  const dialog = page.getByRole('dialog', { name: 'Move 38 books' })
  await dialog.getByRole('radio', { name: 'Ficção' }).check()
  await dialog.getByRole('button', { name: 'Move 38 books' }).click()
  await expect(page.getByText('38 books moved to Ficção.')).toBeVisible()
  await expect(search).toHaveValue('River')
  await expect(page.getByText('No books found.')).toBeVisible()
  await page.getByRole('button', { name: 'Undo' }).click()
  await expect(page.getByRole('checkbox', { name: 'Select River 1', exact: true })).toBeVisible()
  await expect(search).toHaveValue('River')
})

test('reviews and retries failed ISBNs across multiple import batches on mobile', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await page.addInitScript(() => {
    Object.defineProperty(navigator, 'clipboard', {
      value: { writeText: async value => { window.copiedIsbn = value } },
    })
  })
  const createdAtUtc = '2026-12-08T19:00:00Z'
  const failures = [
    { batchId: 'batch-1', shelfName: 'Ficção', isbn: '9789727594290' },
    { batchId: 'batch-2', shelfName: 'História', isbn: '9789897731068' },
    { batchId: 'batch-3', shelfName: 'Livros', isbn: '9789896600495' },
    { batchId: 'batch-4', shelfName: 'Livros', isbn: '9780140328721' },
  ].map((row, index) => ({ ...row, importId: 'import-' + index, position: 0, lastAttemptAtUtc: createdAtUtc,
    reason: 'No metadata found\nGoodreads: Request timed out', failureCount: index + 1 }))
  const queued = new Set()
  const discarded = new Set()
  await page.route('**/api/imports', route => route.fulfill({ json: failures.map(row => ({
    id: row.batchId, createdAtUtc, total: 1, succeeded: 0, failed: 1, pending: 0,
    isbnFailureCount: 1, status: 'completedWithErrors',
  })) }))
  await page.route('**/api/imports/isbn-failures/table?**', route => {
    const params = new URL(route.request().url()).searchParams
    const resolved = params.get('resolved') === 'true'
    const items = failures.filter(row => (!params.has('batchId') || row.batchId === params.get('batchId')) &&
      queued.has(row.batchId) === resolved && !discarded.has(row.isbn))
    return route.fulfill({ json: { items, total: items.length, batchCount: items.length, page: 0 } })
  })
  await page.route('**/api/imports/isbn-failures/discard', route => {
    const { isbn, importId, position } = route.request().postDataJSON()
    expect({ isbn, importId, position }).toEqual({ isbn: failures[2].isbn, importId: failures[2].importId, position: 0 })
    discarded.add(isbn)
    return route.fulfill({ status: 204 })
  })
  await page.route('**/api/imports/*/retry', route => {
    const row = failures.find(item => route.request().url().endsWith(item.batchId + '/retry'))
    expect(route.request().postDataJSON()).toEqual({ items: [{ importId: row.importId, position: 0, isbn: row.isbn }] })
    queued.add(row.batchId)
    return route.fulfill({ status: 202, json: { id: row.batchId + '-retry' } })
  })

  await page.goto('/settings?section=imports')
  await page.getByRole('button', { name: '1 ISBN failure' }).first().click()
  await expect(page.getByText('1 ISBN to resolve')).toBeVisible()
  await page.getByRole('button', { name: 'Show all batches' }).click()
  await expect(page.getByText('4 ISBNs to resolve')).toBeVisible()
  const table = page.getByRole('table', { name: 'Failed ISBNs' })
  await expect(table.locator('tbody tr')).toHaveCount(4)
  const selectPage = page.getByRole('checkbox', { name: 'Select all on this page' })
  await selectPage.check()
  await expect(page.getByRole('button', { name: 'Retry 4 selected' })).toBeVisible()
  await selectPage.uncheck()
  await expect(table.locator('time').first()).toHaveAttribute('datetime', createdAtUtc)
  await expect(table.locator('.count-cell')).toHaveText(['1', '2', '3', '4'])
  await page.getByRole('button', { name: 'Copy ISBN ' + failures[0].isbn }).click()
  await expect(page.getByText('ISBN copied.')).toBeVisible()
  expect(await page.evaluate(() => window.copiedIsbn)).toBe(failures[0].isbn)
  await page.getByText('Extractor details').first().click()
  await expect(page.getByText('Goodreads: Request timed out').first()).toBeVisible()
  await page.getByRole('checkbox', { name: 'Select ISBN ' + failures[0].isbn }).check()
  await page.getByRole('checkbox', { name: 'Select ISBN ' + failures[1].isbn }).check()
  await page.getByRole('button', { name: 'Retry 2 selected' }).click()
  await expect(page.getByText('2 ISBNs to resolve')).toBeVisible()
  await page.getByRole('button', { name: 'Retry ISBN ' + failures[3].isbn }).click()
  await expect(page.getByText('1 ISBN to resolve')).toBeVisible()
  await page.getByRole('button', { name: 'Discard ISBN ' + failures[2].isbn }).click()
  await expect(page.getByText('No ISBNs to resolve.')).toBeVisible()
  await page.getByRole('button', { name: 'Resolved', exact: true }).click()
  await expect(page.getByText('3 ISBNs resolved')).toBeVisible()
  await expect(table.getByText(failures[1].isbn, { exact: true })).toBeVisible()
  await page.setViewportSize({ width: 1280, height: 844 })
  await expect(table.getByRole('columnheader', { name: 'Failures' })).toHaveCSS('white-space', 'nowrap')
  expect(await table.evaluate(element => element.parentElement.scrollWidth <= element.parentElement.clientWidth)).toBe(true)
})

test('assigns unshelved books in bulk and undoes the assignment', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  const books = [{ id: 21, title: 'First book' }, { id: 22, title: 'Second book' }]
  await page.route('**/api/library/unshelved/books', route => route.fulfill({ json: books }))
  await page.route('**/api/library/shelves', route => route.fulfill({ json: { shelves: [{ shelveId: 1, shelve: 'Livros' }] } }))
  const assignedAt = '2026-12-09T12:00:00Z'
  await page.route('**/api/library/unshelved/move-books', route => {
    expect(route.request().postDataJSON()).toEqual({ destination: 'Livros', bookIds: [21, 22] })
    return route.fulfill({ json: { assignedAt } })
  })
  await page.route('**/api/library/shelves/Livros/undo-assignment', route => {
    expect(route.request().postDataJSON()).toEqual({ bookIds: [21, 22], assignedAt })
    return route.fulfill({ status: 204 })
  })

  await page.goto('/books')
  await page.getByRole('link', { name: 'Organise unshelved books' }).click()
  await page.getByRole('button', { name: 'Select books' }).click()
  await page.getByRole('button', { name: 'Select all 2 results' }).click()
  await page.getByRole('button', { name: 'Assign 2 books' }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByRole('radio', { name: 'Livros' }).check()
  await dialog.getByRole('button', { name: 'Assign 2 books' }).click()
  await expect(page.getByText('2 books assigned to Livros.')).toBeVisible()
  await expect(page.getByText('No books found.')).toBeVisible()
  await page.getByRole('button', { name: 'Undo' }).click()
  await expect(page.getByRole('checkbox', { name: 'Select First book' })).toBeVisible()
})

test('bulk reading updates unshelved books and reports a removed book', async ({ page }) => {
  await page.route('**/api/library/unshelved/books', route => route.fulfill({
    json: [{ id: 21, title: 'First book', status: 'Unread' }, { id: 22, title: 'Second book', status: 'Unread' }],
  }))
  await page.route('**/api/books/reading-status/read', route => {
    expect(route.request().postDataJSON()).toEqual({ bookIds: [21, 22] })
    return route.fulfill({ json: { succeeded: 1, missingBookIds: [22] } })
  })

  await page.goto('/library/unshelved')
  await page.getByRole('button', { name: 'Select books' }).click()
  await page.getByRole('button', { name: 'Select all 2 results' }).click()
  await page.getByRole('button', { name: 'Mark as read' }).click()
  await expect(page.getByText('1 marked as read.')).toBeVisible()
  await expect(page.getByRole('alert')).toHaveText('No longer in the catalogue: 1 book.')
  await expect(page.getByText('Read', { exact: true })).toBeVisible()
  await expect(page.getByText('Second book')).toHaveCount(0)
})

test('dashboard insights use library data and follow saved panel preferences', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  const year = new Date().getFullYear()
  const author = { id: 1, name: 'Ursula K. Le Guin' }
  const fantasy = { id: 2, name: 'Fantasy' }
  const series = { id: 3, name: 'Earthsea' }
  let settings = {}
  await page.addInitScript(() => {
    Object.defineProperty(navigator, 'share', { value: async data => { window.sharedReview = data } })
    const contentWindow = Object.getOwnPropertyDescriptor(HTMLIFrameElement.prototype, 'contentWindow')
    Object.defineProperty(HTMLIFrameElement.prototype, 'contentWindow', {
      ...contentWindow,
      get() {
        const frame = contentWindow.get.call(this)
        if (frame && this.title === 'Printable reading review') {
          frame.print = () => { window.printedReview = frame.document.body.textContent }
        }
        return frame
      },
    })
  })
  await page.route('**/api/dashboard', route => route.fulfill({ json: {
    readBooks: { count: 1 }, unreadBooks: { count: 1 }, currentYearReadBooks: { count: 1 },
    totalPagesRead: { count: 200 }, readByMonth: Array(12).fill(0),
  } }))
  await page.route('**/api/dashboard/library-insights', route => route.fulfill({ json: [
    { id: 1, title: 'A Wizard of Earthsea', publicationYear: 1968, status: 'Read',
      finishedOn: year + '-01-12', pages: 200, favorite: true, authors: [author], genres: [fantasy], series },
    { id: 2, title: 'The Tombs of Atuan', publicationYear: 1971, status: 'Unread',
      pages: 170, authors: [author], genres: [fantasy], series },
  ] }))
  await page.route('**/api/account/settings', route => {
    if (route.request().method() === 'PATCH') Object.assign(settings, route.request().postDataJSON().library)
    return route.fulfill({ json: { library: settings } })
  })
  await page.goto('/dashboard')
  const random = page.getByRole('region', { name: 'Next book at random' })
  await random.getByLabel('Genre').selectOption({ label: 'Fantasy' })
  await random.getByRole('button', { name: 'Draw a book' }).click()
  await expect(random.getByRole('link', { name: 'Open book' })).toHaveAttribute('href', '/books/2')
  await expect(page.getByRole('region', { name: 'Genre map' })).toContainText('1 of 2 read')
  await expect(page.getByRole('region', { name: 'Author journey' })).toContainText('1 of 2 books read')
  const review = page.getByRole('region', { name: 'Reading year in review' })
  await review.getByRole('button', { name: 'Share' }).click()
  expect(await page.evaluate(() => window.sharedReview.text)).toContain('200 known pages')
  await review.getByRole('button', { name: 'Export PDF' }).click()
  await expect.poll(() => page.evaluate(() => window.printedReview)).toContain('A Wizard of Earthsea')
  const graph = page.getByRole('region', { name: 'Library constellation' })
  await graph.getByRole('button', { name: 'Authors' }).click()
  await graph.getByRole('button', { name: 'Genres' }).click()
  await expect(graph.getByText('Turn on a connection type')).toBeVisible()
  await graph.getByRole('button', { name: 'Series' }).click()
  await graph.getByRole('button', { name: 'Zoom in' }).click()
  await expect(graph.getByText('125%')).toBeVisible()
  await graph.getByRole('button', { name: 'Zoom out' }).click()
  await graph.getByRole('button', { name: 'The Tombs of Atuan · Earthsea' }).click()
  await expect(graph.getByRole('link', { name: 'Open book' })).toHaveAttribute('href', '/books/2')
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390)

  await page.goto('/settings?section=dashboard')
  const switches = page.getByRole('switch')
  await expect(switches).toHaveCount(5)
  for (const control of await switches.all()) await control.click()
  await expect.poll(() => Object.values(settings).filter(value => value === false).length).toBe(5)
  await page.goto('/dashboard')
  await expect(page.getByRole('heading', { name: 'Dashboard', exact: true })).toBeVisible()
  await expect(random).toHaveCount(0)
  await expect(graph).toHaveCount(0)
})
