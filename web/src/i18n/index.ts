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
