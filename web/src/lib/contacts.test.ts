import { describe, expect, it } from 'vitest'
import type { ContactDto, ContactSummaryDto } from '../api/contacts'
import { derivedName, fromForm, groupLetter, initials, joinBirthday, matchesSearch, splitBirthday, toForm, labelText } from './contacts'

const summary = (over: Partial<ContactSummaryDto>): ContactSummaryDto => ({
  id: '1',
  addressBookId: 'b',
  fullName: '',
  givenName: null,
  familyName: null,
  organization: null,
  email: null,
  phone: null,
  hasPhoto: false,
  updatedAt: '2026-12-01T00:00:00Z',
  ...over,
})

describe('contacts', () => {
  it('derives the shown name like the server', () => {
    expect(derivedName({ givenName: 'Ada', familyName: 'Lovelace', prefix: 'Dr.' })).toBe('Dr. Ada Lovelace')
    expect(derivedName({ organization: 'Acme' })).toBe('Acme')
    expect(derivedName({ phones: [{ value: ' ' }, { value: '+1 2' }] })).toBe('+1 2')
  })

  it('leaves "shown as" empty while the name follows the parts', () => {
    const c: ContactDto = { id: 'x', addressBookId: 'b', fullName: 'Ada Lovelace', givenName: 'Ada', familyName: 'Lovelace' }
    expect(toForm(c, 'b').shownAs).toBe('')
    expect(toForm({ ...c, fullName: 'Countess of Lovelace' }, 'b').shownAs).toBe('Countess of Lovelace')
    expect(fromForm(toForm(c, 'b')).fullName).toBeNull()
  })

  it('splits and joins birthdays, with or without a year', () => {
    expect(splitBirthday('1990-03-05')).toEqual({ year: '1990', month: '3', day: '5' })
    expect(splitBirthday('--12-24')).toEqual({ year: '', month: '12', day: '24' })
    expect(joinBirthday({ year: '', month: '2', day: '29' })).toBe('--02-29')
    expect(joinBirthday({ year: '2023', month: '2', day: '29' })).toBe('invalid')
    expect(joinBirthday({ year: '', month: '', day: '' })).toBeNull()
    expect(joinBirthday({ year: '1990', month: '3', day: '5' })).toBe('1990-03-05')
  })

  it('drops blank values and keeps labels as they were', () => {
    const form = toForm(null, 'b')
    form.givenName = 'Bo'
    form.emails = [{ value: ' bo@x.example ', label: 'Boat' }, { value: '', label: 'home' }]
    form.phones = [{ value: '1', label: null }]
    const req = fromForm(form)
    expect(req.emails).toEqual([{ value: 'bo@x.example', label: 'Boat' }])
    expect(req.phones).toEqual([{ value: '1', label: null }])
    expect(req.addresses).toEqual([])
  })

  it('searches names, organizations, emails and phone digits', () => {
    const c = summary({ fullName: 'Anna Müller', organization: 'Acme', email: 'anna@acme.example', phone: '+43 660-123' })
    expect(matchesSearch(c, 'ann acme')).toBe(true)
    expect(matchesSearch(c, '660123')).toBe(true)
    expect(matchesSearch(c, 'bob')).toBe(false)
  })

  it('groups by first letter and makes initials', () => {
    expect(groupLetter(summary({ fullName: 'Émile' }))).toBe('E')
    expect(groupLetter(summary({ fullName: '+43 1' }))).toBe('#')
    expect(initials({ givenName: 'ada', familyName: 'Lovelace' })).toBe('AL')
    expect(initials({ fullName: 'Acme (Vienna) Office' })).toBe('AO')
  })
})

describe('labelText', () => {
  it('names built-in labels in any case, no label as "other", and keeps a custom one', () => {
    expect(labelText('HOME FAX')).toBe('Home fax')
    expect(labelText(null)).toBe('Other')
    expect(labelText('boat')).toBe('Boat')
  })
})

it('sends no address book when the form was opened before they were loaded', () => {
  expect(fromForm({ ...toForm(null, ''), givenName: 'Ada' }).addressBookId).toBeNull()
})
