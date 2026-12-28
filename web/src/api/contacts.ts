import i18next from 'i18next'
import { api } from './client'
import type { components } from './schema'
import { authHeaders } from '../auth/session'
import { problemMessage } from './errors'
import { apiFetch } from './http'

export type AddressBookDto = components['schemas']['AddressBookDto']
export type ContactSummaryDto = components['schemas']['ContactSummaryDto']
export type ContactDto = components['schemas']['ContactDto']
export type SaveContactRequest = components['schemas']['SaveContactRequest']
export type ContactValue = components['schemas']['ContactValue']
export type ContactAddress = components['schemas']['ContactAddress']
export type ContactImportResult = { imported: number; updated: number; skipped: number; photosDropped: number }

/** The address books, the first ("Contacts") created when there is none. */
export async function listAddressBooks(): Promise<AddressBookDto[]> {
  const { data, error } = await api.GET('/api/addressbooks')
  if (error || !data) throw new Error(i18next.t('error.addressBooksLoad'))
  return data
}

export async function createAddressBook(name: string): Promise<AddressBookDto> {
  const { data, error } = await api.POST('/api/addressbooks', { body: { name } })
  if (error || !data) throw new Error(problemMessage(error, i18next.t('error.addressBookAdd')))
  return data
}

export async function renameAddressBook(id: string, name: string, color?: string | null): Promise<AddressBookDto> {
  const { data, error } = await api.PUT('/api/addressbooks/{id}', { params: { path: { id } }, body: { name, color } })
  if (error || !data) throw new Error(problemMessage(error, i18next.t('error.addressBookRename')))
  return data
}

/** Deletes the address book with its contacts. */
export async function deleteAddressBook(id: string): Promise<void> {
  const { error } = await api.DELETE('/api/addressbooks/{id}', { params: { path: { id } } })
  if (error) throw new Error(i18next.t('error.addressBookDelete'))
}

/** Every contact (or one address book's), sorted by name. */
export async function listContacts(addressBookId?: string): Promise<ContactSummaryDto[]> {
  const { data, error } = await api.GET('/api/contacts', { params: { query: { addressBookId } } })
  if (error || !data) throw new Error(i18next.t('error.contactsLoad'))
  return data
}

export async function getContact(id: string): Promise<ContactDto> {
  const { data, error } = await api.GET('/api/contacts/{id}', { params: { path: { id } } })
  if (error || !data) throw new Error(i18next.t('error.contactLoad'))
  return data
}

export async function createContact(body: SaveContactRequest): Promise<ContactDto> {
  const { data, error } = await api.POST('/api/contacts', { body })
  if (error || !data) throw new Error(problemMessage(error, i18next.t('error.contactAdd')))
  return data
}

export async function updateContact(id: string, body: SaveContactRequest): Promise<ContactDto> {
  const { data, error } = await api.PUT('/api/contacts/{id}', { params: { path: { id } }, body })
  if (error || !data) throw new Error(problemMessage(error, i18next.t('error.contactSave')))
  return data
}

export async function deleteContact(id: string): Promise<void> {
  const { error } = await api.DELETE('/api/contacts/{id}', { params: { path: { id } } })
  if (error) throw new Error(i18next.t('error.contactDelete'))
}

/** The contact's picture as an object URL (the endpoint needs the access token, so no plain <img src>). */
export async function fetchContactPhoto(id: string): Promise<string | null> {
  const res = await apiFetch(`/api/contacts/${encodeURIComponent(id)}/photo`, { headers: await authHeaders() })
  if (!res.ok) return null
  return URL.createObjectURL(await res.blob())
}

export async function setContactPhoto(id: string, image: Blob): Promise<ContactDto> {
  const res = await apiFetch(`/api/contacts/${encodeURIComponent(id)}/photo`, {
    method: 'PUT',
    headers: { ...(await authHeaders()), 'Content-Type': image.type || 'image/jpeg' },
    body: image,
  })
  if (!res.ok) throw new Error(problemMessage(await res.json().catch(() => null), i18next.t('error.photoSave')))
  return res.json()
}

export async function clearContactPhoto(id: string): Promise<ContactDto> {
  const { data, error } = await api.DELETE('/api/contacts/{id}/photo', { params: { path: { id } } })
  if (error || !data) throw new Error(i18next.t('error.photoRemove'))
  return data
}

/** One contact as vCard text — kept before a delete, so Undo can bring it back whole. */
export async function exportContactVcf(id: string): Promise<string> {
  const res = await apiFetch(`/api/contacts/${encodeURIComponent(id)}/vcf`, { headers: await authHeaders() })
  if (!res.ok) throw new Error(i18next.t('error.export'))
  return res.text()
}

/** All contacts, or one address book's, as a .vcf blob. */
export async function exportVcf(addressBookId?: string): Promise<Blob> {
  const url = addressBookId ? `/api/addressbooks/${encodeURIComponent(addressBookId)}/export` : '/api/contacts/export'
  const res = await apiFetch(url, { headers: await authHeaders() })
  if (!res.ok) throw new Error(i18next.t('error.export'))
  return res.blob()
}

/** Where an import lands: an existing address book, or a new one with this name. */
export type ContactImportTarget = { addressBookId?: string; newAddressBookName?: string }

/** Uploads a .vcf file (any vCard version; its bytes as they are, the server works out the charset). */
export async function importVcf(file: Blob, target?: ContactImportTarget): Promise<ContactImportResult> {
  const params = new URLSearchParams()
  if (target?.newAddressBookName) params.set('newAddressBookName', target.newAddressBookName)
  else if (target?.addressBookId) params.set('addressBookId', target.addressBookId)
  const qs = params.toString()
  const res = await apiFetch(`/api/contacts/import${qs ? `?${qs}` : ''}`, {
    method: 'POST',
    headers: { ...(await authHeaders()), 'Content-Type': 'text/vcard' },
    body: file,
  })
  if (!res.ok) throw new Error(problemMessage(await res.json().catch(() => null), i18next.t('error.import')))
  const r = await res.json()
  return {
    imported: Number(r.imported),
    updated: Number(r.updated),
    skipped: Number(r.skipped),
    photosDropped: Number(r.photosDropped),
  }
}
