import i18next from 'i18next'
import { dateLocale } from '../i18n'
import type { ContactAddress, ContactDto, ContactSummaryDto, ContactValue, SaveContactRequest } from '../api/contacts'

/** The labels offered per kind of value. Anything else a contact carries shows as a custom label. */
export const PHONE_LABELS = ['mobile', 'home', 'work', 'main', 'home fax', 'work fax', 'fax', 'pager', 'other'] as const
export const EMAIL_LABELS = ['home', 'work', 'other'] as const
export const URL_LABELS = ['home', 'work', 'other'] as const
export const ADDRESS_LABELS = ['home', 'work', 'other'] as const

const LABEL_TEXT = {
  mobile: 'contactLabel.mobile',
  home: 'contactLabel.home',
  work: 'contactLabel.work',
  main: 'contactLabel.main',
  'home fax': 'contactLabel.homeFax',
  'work fax': 'contactLabel.workFax',
  fax: 'contactLabel.fax',
  pager: 'contactLabel.pager',
  other: 'contactLabel.other',
} as const

/** A label as shown: null (none) reads as "other"; built-in ones are translated, custom ones start upper case. */
export function labelText(label: string | null | undefined): string {
  const l = label?.trim() || 'other'
  const known = LABEL_TEXT[l.toLowerCase() as keyof typeof LABEL_TEXT]
  return known ? i18next.t(known) : l.charAt(0).toUpperCase() + l.slice(1)
}

/** The name the server makes when "shown as" is left empty — mirrors ContactCard.DeriveFullName. */
export function derivedName(f: {
  prefix?: string | null
  givenName?: string | null
  middleName?: string | null
  familyName?: string | null
  suffix?: string | null
  nickname?: string | null
  organization?: string | null
  emails?: ContactValue[]
  phones?: ContactValue[]
}): string {
  const name = [f.prefix, f.givenName, f.middleName, f.familyName, f.suffix]
    .map((p) => p?.trim())
    .filter(Boolean)
    .join(' ')
  return (
    name ||
    f.nickname?.trim() ||
    f.organization?.trim() ||
    f.emails?.find((e) => e.value.trim())?.value.trim() ||
    f.phones?.find((p) => p.value.trim())?.value.trim() ||
    ''
  )
}

/** Up to two initials for an avatar without a picture. */
export function initials(c: { fullName?: string | null; givenName?: string | null; familyName?: string | null }): string {
  const given = c.givenName?.trim()
  const family = c.familyName?.trim()
  if (given || family) return ((given?.[0] ?? '') + (family?.[0] ?? '')).toUpperCase()
  const words = (c.fullName ?? '').trim().split(/\s+/).filter((w) => /\p{L}|\p{N}/u.test(w[0] ?? ''))
  return ((words[0]?.[0] ?? '?') + (words.length > 1 ? words[words.length - 1][0] : '')).toUpperCase()
}

/** The letter a contact is grouped under: the first letter of its name, "#" for anything else. */
export function groupLetter(c: ContactSummaryDto): string {
  const first = (c.fullName ?? '').trim().normalize('NFD')[0]?.toUpperCase() ?? ''
  return /\p{L}/u.test(first) ? first : '#'
}

/** Whether a contact matches what was typed: every word somewhere in its name, organization,
 *  email or phone (digits compared without spaces and dashes). */
export function matchesSearch(c: ContactSummaryDto, query: string): boolean {
  const words = query.toLowerCase().trim().split(/\s+/).filter(Boolean)
  if (words.length === 0) return true
  const haystack = [c.fullName, c.organization, c.email].filter(Boolean).join(' ').toLowerCase()
  const digits = (c.phone ?? '').replace(/[^\d+]/g, '')
  return words.every((w) => haystack.includes(w) || (/^[\d+\s-]+$/.test(w) && digits.includes(w.replace(/[^\d+]/g, ''))))
}

/** A birthday split for the form: "YYYY-MM-DD" or "--MM-DD" → its parts ('' where unknown). */
export function splitBirthday(b: string | null | undefined): { year: string; month: string; day: string } {
  const m = /^(\d{4}|-)-(\d{2})-(\d{2})$/.exec(b ?? '')
  if (!m) return { year: '', month: '', day: '' }
  return { year: m[1] === '-' ? '' : m[1], month: String(Number(m[2])), day: String(Number(m[3])) }
}

/** The form's parts back to "YYYY-MM-DD" / "--MM-DD"; null when no day and month are given,
 *  'invalid' when the date doesn't exist. */
export function joinBirthday(parts: { year: string; month: string; day: string }): string | null | 'invalid' {
  const month = Number(parts.month)
  const day = Number(parts.day)
  const year = parts.year.trim()
  if (!parts.month && !parts.day.trim() && !year) return null
  if (!month || !day || (year && !/^\d{4}$/.test(year))) return 'invalid'
  const check = new Date(Date.UTC(year ? Number(year) : 2000, month - 1, day))
  if (check.getUTCMonth() !== month - 1 || check.getUTCDate() !== day) return 'invalid'
  const md = `${String(month).padStart(2, '0')}-${String(day).padStart(2, '0')}`
  return year ? `${year}-${md}` : `--${md}`
}

/** A birthday for reading: "12 March 1990" / "12 March", in the browser's language. */
export function formatBirthday(b: string | null | undefined): string | null {
  const { year, month, day } = splitBirthday(b)
  if (!month) return null
  const date = new Date(Date.UTC(year ? Number(year) : 2000, Number(month) - 1, Number(day)))
  return date.toLocaleDateString(dateLocale(), {
    day: 'numeric',
    month: 'long',
    ...(year ? { year: 'numeric' } : {}),
    timeZone: 'UTC',
  })
}

/** An address as lines for reading. */
export function addressLines(a: ContactAddress): string[] {
  const cityLine = [a.postalCode, a.city].filter(Boolean).join(' ')
  return [a.poBox, a.street, a.extended, [cityLine, a.region].filter(Boolean).join(', '), a.country]
    .map((l) => l?.trim())
    .filter((l): l is string => !!l)
}

/** The form's state for a contact (or a new one). */
export type ContactForm = {
  addressBookId: string
  shownAs: string
  prefix: string
  givenName: string
  middleName: string
  familyName: string
  suffix: string
  nickname: string
  organization: string
  department: string
  jobTitle: string
  birthday: { year: string; month: string; day: string }
  note: string
  emails: ContactValue[]
  phones: ContactValue[]
  urls: ContactValue[]
  addresses: ContactAddress[]
}

export function toForm(c: ContactDto | null, addressBookId: string): ContactForm {
  const parts = {
    prefix: c?.prefix ?? '',
    givenName: c?.givenName ?? '',
    middleName: c?.middleName ?? '',
    familyName: c?.familyName ?? '',
    suffix: c?.suffix ?? '',
    nickname: c?.nickname ?? '',
    organization: c?.organization ?? '',
  }
  const full = c?.fullName ?? ''
  return {
    addressBookId: c?.addressBookId ?? addressBookId,
    // A name the server made from the parts isn't one of the user's: left empty, it follows them.
    shownAs: full === derivedName({ ...parts, emails: c?.emails, phones: c?.phones }) ? '' : full,
    ...parts,
    department: c?.department ?? '',
    jobTitle: c?.jobTitle ?? '',
    birthday: splitBirthday(c?.birthday),
    note: c?.note ?? '',
    emails: c?.emails ?? [],
    phones: c?.phones ?? [],
    urls: c?.urls ?? [],
    addresses: c?.addresses ?? [],
  }
}

const orNull = (s: string) => (s.trim() ? s.trim() : null)

/** The form as a save request. Throws with a message when the birthday doesn't exist. */
export function fromForm(f: ContactForm): SaveContactRequest {
  const birthday = joinBirthday(f.birthday)
  if (birthday === 'invalid') throw new Error(i18next.t('error.birthday'))
  const values = (list: ContactValue[]) =>
    list.filter((v) => v.value.trim()).map((v) => ({ value: v.value.trim(), label: v.label?.trim() || null }))
  return {
    // Empty when the form was opened before the address books were there: the server takes the default one.
    addressBookId: f.addressBookId || null,
    fullName: orNull(f.shownAs),
    prefix: orNull(f.prefix),
    givenName: orNull(f.givenName),
    middleName: orNull(f.middleName),
    familyName: orNull(f.familyName),
    suffix: orNull(f.suffix),
    nickname: orNull(f.nickname),
    organization: orNull(f.organization),
    department: orNull(f.department),
    jobTitle: orNull(f.jobTitle),
    birthday,
    note: orNull(f.note),
    emails: values(f.emails),
    phones: values(f.phones),
    urls: values(f.urls),
    addresses: f.addresses
      .map((a) => ({
        label: a.label?.trim() || null,
        poBox: a.poBox?.trim() || null,
        extended: a.extended?.trim() || null,
        street: a.street?.trim() || null,
        city: a.city?.trim() || null,
        region: a.region?.trim() || null,
        postalCode: a.postalCode?.trim() || null,
        country: a.country?.trim() || null,
      }))
      .filter((a) => a.poBox || a.extended || a.street || a.city || a.region || a.postalCode || a.country),
  }
}

/** Whether the form would make a contact the server accepts (it needs something to call it by). */
export function hasName(f: ContactForm): boolean {
  return !!(f.shownAs.trim() || derivedName(f))
}
