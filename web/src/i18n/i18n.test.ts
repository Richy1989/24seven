import { describe, expect, it } from 'vitest'
import { DEFAULT_LANGUAGE, LANGUAGES, resolveDateLocale, resolveLanguage, type Language } from './languages'

type Tree = { [key: string]: string | Tree }
const files = import.meta.glob<Tree>('./locales/*.json', { eager: true, import: 'default' })
const texts = (code: string) => flatten(files[`./locales/${code}.json`])

function flatten(tree: Tree, prefix = ''): Map<string, string> {
  const out = new Map<string, string>()
  for (const [key, value] of Object.entries(tree)) {
    if (typeof value === 'string') out.set(prefix + key, value)
    else for (const [k, v] of flatten(value, `${prefix}${key}.`)) out.set(k, v)
  }
  return out
}

// Languages differ in their plural forms (Polish has four, Chinese one): compare without them.
const PLURAL = /_(zero|one|two|few|many|other)$/
const stem = (key: string) => key.replace(PLURAL, '')
const parts = (text: string) => [...text.matchAll(/\{\{\s*\w+\s*\}\}|<\/?\w+\s*\/?>/g)].map((m) => m[0].replace(/\s/g, '')).sort()

describe('language files', () => {
  it('has one for every language, and a language for every file', () => {
    expect(Object.keys(files).sort()).toEqual(LANGUAGES.map((l) => `./locales/${l.code}.json`).sort())
  })

  const english = texts(DEFAULT_LANGUAGE)
  const englishByStem = new Map([...english].map(([k, v]) => [stem(k), v]))

  for (const { code, complete } of LANGUAGES.filter((l) => l.code !== DEFAULT_LANGUAGE)) {
    const own = texts(code)

    it(`${code}: only texts the app has`, () => {
      expect([...own.keys()].filter((k) => !englishByStem.has(stem(k)))).toEqual([])
    })

    it(`${code}: keeps the {{placeholders}} and <tags>`, () => {
      // A singular may say "one day" without the number.
      const wrong = [...own].filter(([k, v]) => v && !PLURAL.test(k) && String(parts(v)) !== String(parts(englishByStem.get(k) ?? '')))
      expect(wrong.map(([k]) => k)).toEqual([])
    })

    if (complete) {
      it(`${code}: every text, in every plural form`, () => {
        const forms = new Intl.PluralRules(code).resolvedOptions().pluralCategories
        const needed = [...english.keys()].flatMap((k) => (PLURAL.test(k) ? forms.map((f) => `${stem(k)}_${f}`) : [k]))
        expect([...new Set(needed)].filter((k) => !own.get(k))).toEqual([])
      })
    }
  }
})

describe('choosing the language', () => {
  const some: Language[] = [
    { code: 'en', name: '', complete: true },
    { code: 'de', name: '', complete: false },
    { code: 'pt', name: '', complete: true },
    { code: 'pt-BR', name: '', complete: true },
  ]

  it('follows the browser, in its order', () => {
    expect(resolveLanguage(null, ['pt-BR', 'en'], some)).toBe('pt-BR')
    expect(resolveLanguage(null, ['pt-PT', 'en'], some)).toBe('pt')
    expect(resolveLanguage(null, ['ja', 'pt'], some)).toBe('pt')
    expect(resolveLanguage(null, ['ja'], some)).toBe('en')
  })

  it('shows an unfinished language only when it was picked', () => {
    expect(resolveLanguage(null, ['de-AT'], some)).toBe('en')
    expect(resolveLanguage('de', ['en-US'], some)).toBe('de')
  })

  it('formats dates in the picked language, as the region writes it', () => {
    expect(resolveDateLocale(null, ['de-AT'])).toBeUndefined()
    expect(resolveDateLocale('de', ['en-US', 'de-AT'])).toBe('de-AT')
    expect(resolveDateLocale('de', ['en-US'])).toBe('de')
  })
})
