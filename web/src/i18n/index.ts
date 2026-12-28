import i18next from 'i18next'
import { initReactI18next } from 'react-i18next'
import en from './locales/en.json'
import { DEFAULT_LANGUAGE, LANGUAGES, resolveDateLocale, resolveLanguage } from './languages'

// English is built in (it fills every gap); the others are loaded when they are used.
const loaders = import.meta.glob<{ default: Record<string, unknown> }>(['./locales/*.json', '!./locales/en.json'])

const KEY = 'calendarit.language'

// The picked language's code, kept per browser; null = automatic, the browser's.
let pref: string | null = null

export function getLanguagePref(): string | null {
  return pref
}

/** The locale to format dates and numbers in: pass it wherever `undefined` would mean the browser's. */
export function dateLocale(): string | undefined {
  return pref ? resolveDateLocale(pref, navigator.languages) : undefined
}

/** The service worker shows reminders when no tab is open, and can't read the language picked here:
 *  it takes the words on a notification from this cache entry (public/sw.js). */
async function saveNotificationTexts() {
  try {
    const { t } = i18next
    const texts = {
      reminder: t('reminder.untitled'),
      snooze: t('reminder.snoozeButton', { minutes: '{minutes}' }), // the worker knows how many
      dismiss: t('reminder.dismissButton'),
    }
    const cache = await caches.open('calendarit-texts')
    await cache.put('/notification-texts', new Response(JSON.stringify(texts)))
  } catch {
    // no cache (plain http, private window): the worker has English
  }
}

async function show(code: string) {
  if (!i18next.hasResourceBundle(code, 'translation')) {
    try {
      i18next.addResourceBundle(code, 'translation', (await loaders[`./locales/${code}.json`]()).default)
    } catch {
      code = DEFAULT_LANGUAGE // offline, or an old tab after an update: readable beats translated
    }
  }
  await i18next.changeLanguage(code)
  document.documentElement.lang = code
  void saveNotificationTexts()
}

/** Starts in English, without looking at the browser (all a unit test needs). */
export async function startI18n() {
  await i18next.use(initReactI18next).init({
    resources: { en: { translation: en } },
    lng: DEFAULT_LANGUAGE,
    fallbackLng: DEFAULT_LANGUAGE,
    returnEmptyString: false, // a text left empty in a language file shows in English
    interpolation: { escapeValue: false }, // React escapes
  })
}

/** Ready when the first render can be in the right language. */
export async function initI18n() {
  await startI18n()
  const stored = localStorage.getItem(KEY)
  pref = LANGUAGES.some((l) => l.code === stored) ? stored : null
  await show(resolveLanguage(pref, navigator.languages))
}

export async function setLanguagePref(code: string | null) {
  pref = code
  if (code) localStorage.setItem(KEY, code)
  else localStorage.removeItem(KEY)
  await show(resolveLanguage(code, navigator.languages))
}
