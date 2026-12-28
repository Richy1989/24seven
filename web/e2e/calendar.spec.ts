import { expect, test, type APIRequestContext, type Page } from '@playwright/test'

const account = { email: 'e2e@example.com', password: 'EndToEnd1#test' }

/** The API as another device of the same user has it. */
async function device(request: APIRequestContext) {
  const login = await request.post('/api/auth/login', { data: account })
  const headers = { Authorization: `Bearer ${(await login.json()).accessToken}` }
  return {
    create: async (event: object) => (await (await request.post('/api/events', { headers, data: event })).json()) as { id: string },
    update: (id: string, event: object) => request.put(`/api/events/${id}`, { headers, data: event }),
    get: async (id: string) => (await request.get(`/api/events/${id}`, { headers })).json(),
  }
}

/** Today at an hour, in the browser's zone (Vienna), as the API takes it. */
const at = (hour: number) => {
  const d = new Date()
  const day = d.toISOString().slice(0, 10)
  return `${day}T${String(hour).padStart(2, '0')}:00:00Z`
}

async function signIn(page: Page) {
  await page.goto('/')
  await page.getByLabel(/email/i).fill(account.email)
  await page.getByLabel(/^password/i).first().fill(account.password)
  await page.locator('form button[type=submit]').click()
  await expect(page.locator('.fc-view-harness')).toBeVisible()
}

const editor = (page: Page) => page.locator('form.event-form')

test.beforeAll(async ({ request }) => {
  // The first account on a server activates itself. (Refused when a retry finds it there already.)
  await request.post('/api/auth/register', { data: account })
  expect((await request.post('/api/auth/login', { data: account })).ok()).toBeTruthy()
})

test('a new appointment is there after a reload, and search finds it by its umlaut', async ({ page }) => {
  await signIn(page)
  await page.getByRole('button', { name: /new/i }).first().click()
  await page.getByPlaceholder('Add title').fill('Ärztetermin')
  await page.getByRole('button', { name: 'Save' }).click()
  await expect(page.getByPlaceholder('Add title')).toBeHidden()
  await page.reload()
  await expect(page.locator('.fc-event', { hasText: 'Ärztetermin' }).first()).toBeVisible()

  await page.keyboard.type('ärzte')
  await expect(page.getByRole('option', { name: /Ärztetermin/ })).toBeVisible()
})

test('a save that fails keeps the form and what was typed', async ({ page, request }) => {
  await (await device(request)).create({ title: 'Fragile', start: at(10), end: at(11) })
  await signIn(page)
  await page.locator('.fc-event', { hasText: 'Fragile' }).first().dblclick()
  await editor(page).getByLabel('Title').fill('Fragile, but kept')

  await page.route('**/api/events/*', (route) => (route.request().method() === 'PUT' ? route.fulfill({ status: 503, body: 'away' }) : route.continue()))
  await editor(page).getByRole('button', { name: 'Save' }).click()
  await expect(editor(page).getByRole('alert')).toBeVisible()
  await expect(editor(page).getByLabel('Title')).toHaveValue('Fragile, but kept')

  await page.unroute('**/api/events/*')
  await editor(page).getByRole('button', { name: 'Save' }).click()
  await expect(editor(page)).toBeHidden()
  await expect(page.locator('.fc-event', { hasText: 'Fragile, but kept' }).first()).toBeVisible()
})

test('a change made on a phone meanwhile is not overwritten from an old editor', async ({ page, request }) => {
  const phone = await device(request)
  const { id } = await phone.create({ title: 'Shared', start: at(12), end: at(13) })
  await signIn(page)
  await page.locator('.fc-event', { hasText: 'Shared' }).first().dblclick()
  await expect(editor(page)).toBeVisible()

  await phone.update(id, { title: 'Shared, from the phone', start: at(12), end: at(13) })
  await editor(page).getByLabel('Location').fill('Room 1')
  await editor(page).getByRole('button', { name: 'Save' }).click()

  await expect(editor(page).getByRole('alert')).toContainText('changed somewhere else')
  expect((await phone.get(id)).title).toBe('Shared, from the phone')
})

test('a backup can be downloaded and restored', async ({ page }) => {
  await signIn(page)
  await page.getByRole('button', { name: /profile|account/i }).first().click()
  await page.getByText('Settings', { exact: true }).first().click()
  const downloading = page.waitForEvent('download')
  await page.getByRole('button', { name: 'Download backup' }).click()
  const file = await (await downloading).path()

  const choosing = page.waitForEvent('filechooser')
  await page.getByRole('button', { name: 'Restore backup…' }).click()
  await (await choosing).setFiles(file)
  await expect(page.getByText(/Restored 0 appointments and tasks/)).toBeVisible()
})

test('the picked language is used at once and stays after signing out', async ({ page }) => {
  await signIn(page)
  await page.goto('/?settings=general')
  await page.getByRole('button', { name: /^Language:/ }).click()
  await page.getByRole('option', { name: 'Deutsch' }).click()
  await expect(page.getByRole('heading', { name: 'Anzeige' })).toBeVisible()
  await expect(page.getByRole('radio', { name: 'Montag' })).toBeVisible()

  // The other pages too, sentences with markup and counts among them.
  await page.getByRole('button', { name: 'Kalender', exact: true }).click()
  await expect(page.getByText('Keine Standardkategorie').first()).toBeVisible()
  await page.getByRole('button', { name: 'Synchronisierung' }).click()
  await expect(page.getByText('24seven spricht die offenen Standards CalDAV und CardDAV.')).toBeVisible()
  await page.getByRole('button', { name: 'Benutzer', exact: true }).click()
  await expect(page.getByRole('tab', { name: 'Alle (1)' })).toBeVisible()

  await page.getByRole('button', { name: 'Abmelden' }).first().click()
  await expect(page.getByRole('heading', { name: 'Willkommen zurück' })).toBeVisible()
  await page.reload()
  await expect(page.getByRole('button', { name: 'Passwort vergessen?' })).toBeVisible()
  await expect(page.locator('html')).toHaveAttribute('lang', 'de')

  // The sign-in screen can change it too.
  await page.getByRole('button', { name: 'Sprache: Deutsch' }).click()
  await page.keyboard.press('e')
  await page.keyboard.press('Enter')
  await expect(page.getByRole('heading', { name: 'Welcome back' })).toBeVisible()
})

test('the calendar and its editor are in the picked language', async ({ page }) => {
  await signIn(page)
  await page.evaluate(() => localStorage.setItem('calendarit.language', 'de'))
  await page.reload()

  await expect(page.getByRole('button', { name: 'Heute' })).toBeVisible()
  // The grid's own words and dates too, not only ours.
  await expect(page.locator('.calendar-fc-host .fc-col-header')).toContainText('Mo')
  await page.getByRole('button', { name: /Neuer Termin/ }).click()
  await page.getByPlaceholder('Titel hinzufügen').fill('Zahnarzt')
  await page.getByRole('button', { name: 'Weitere Optionen' }).click()
  await page.getByLabel('Wiederholung', { exact: true }).selectOption({ label: 'Benutzerdefiniert…' })
  await expect(page.locator('.repeat-summary')).toContainText('Jede Woche am')
  await page.getByRole('button', { name: 'Speichern' }).click()
  const shown = page.locator('.fc-event', { hasText: 'Zahnarzt' })
  await expect(editor(page)).toBeHidden()
  await expect(shown.first()).toBeVisible()

  // The Delete key is the same key in every language; of a series it deletes the picked occurrence.
  const before = await shown.count()
  await shown.first().click()
  await page.keyboard.press('Delete')
  await expect(shown).toHaveCount(before - 1)
})

test('contacts are in the picked language, their labels too', async ({ page }) => {
  await signIn(page)
  await page.evaluate(() => localStorage.setItem('calendarit.language', 'de'))
  await page.goto('/?contacts')
  await page.getByRole('button', { name: /Neuer Kontakt/ }).click()
  await page.getByLabel('Vorname', { exact: true }).fill('Ada')
  await page.getByRole('button', { name: /Telefonnummer hinzufügen/ }).click()
  await page.getByRole('textbox', { name: 'Telefon' }).fill('+43 1 234')
  await page.getByRole('button', { name: 'Speichern' }).click()
  await expect(page.locator('.contact-field', { hasText: 'Mobil' })).toContainText('+43 1 234')

  // The label is stored as every phone knows it, only shown in German.
  await page.evaluate(() => localStorage.setItem('calendarit.language', 'en'))
  await page.reload()
  await page.getByRole('button', { name: 'Ada' }).click()
  await expect(page.locator('.contact-field', { hasText: 'Mobile' })).toContainText('+43 1 234')
  await page.getByRole('button', { name: 'Delete', exact: true }).click()
  await expect(page.getByText('Deleted Ada')).toBeVisible()
})

test('the notification texts are left where the service worker finds them', async ({ page }) => {
  await page.goto('/')
  await page.evaluate(() => localStorage.setItem('calendarit.language', 'de'))
  await page.reload()
  const snooze = () => page.evaluate(async () => (await (await caches.match('/notification-texts'))?.json())?.snooze)
  await expect.poll(snooze).toBe('In {minutes} Min. erneut')
})
