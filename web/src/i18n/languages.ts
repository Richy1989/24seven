// The languages the app can be shown in. To add one: put its texts in locales/<code>.json and a
// line here (docs/translating.md). `complete: false` = still being translated: missing texts show
// in English, and only someone who picks the language gets it — never by the browser's setting.

export type Language = { code: string; name: string; complete: boolean }

export const DEFAULT_LANGUAGE = 'en'

export const LANGUAGES: readonly Language[] = [
  { code: 'en', name: 'English', complete: true },
  { code: 'de', name: 'Deutsch', complete: false },
]

const base = (tag: string) => tag.toLowerCase().split('-')[0]

/** The language of ours that fits a tag: "pt-BR" gets pt-BR, else pt. */
export function matchLanguage(tag: string, among: readonly Language[] = LANGUAGES): Language | undefined {
  const exact = among.find((l) => l.code.toLowerCase() === tag.toLowerCase())
  return exact ?? among.find((l) => l.code.toLowerCase() === base(tag))
}

/** The language to show: the picked one, else the first complete one the browser asks for. */
export function resolveLanguage(pref: string | null, wanted: readonly string[], among: readonly Language[] = LANGUAGES): string {
  const picked = among.find((l) => l.code === pref)
  if (picked) return picked.code
  const complete = among.filter((l) => l.complete)
  for (const tag of wanted) {
    const match = matchLanguage(tag, complete)
    if (match) return match.code
  }
  return DEFAULT_LANGUAGE
}

/**
 * The locale for dates and numbers. Without a picked language the browser's own (undefined); with
 * one, the browser's regional variant of it where it has one ("de" on a de-AT browser: "Jänner").
 */
export function resolveDateLocale(pref: string | null, wanted: readonly string[]): string | undefined {
  if (!pref) return undefined
  return wanted.find((tag) => tag.toLowerCase() === pref.toLowerCase() || base(tag) === pref.toLowerCase()) ?? pref
}
