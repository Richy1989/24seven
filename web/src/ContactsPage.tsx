import { dateLocale } from './i18n'
import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  clearContactPhoto,
  createAddressBook,
  createContact,
  deleteAddressBook,
  deleteContact,
  exportContactVcf,
  exportVcf,
  fetchContactPhoto,
  getContact,
  importVcf,
  listAddressBooks,
  listContacts,
  renameAddressBook,
  setContactPhoto,
  updateContact,
  type AddressBookDto,
  type ContactAddress,
  type ContactDto,
  type ContactSummaryDto,
  type ContactValue,
} from './api/contacts'
import {
  ADDRESS_LABELS,
  EMAIL_LABELS,
  PHONE_LABELS,
  URL_LABELS,
  addressLines,
  derivedName,
  formatBirthday,
  fromForm,
  groupLetter,
  hasName,
  initials,
  labelText,
  matchesSearch,
  toForm,
  type ContactForm,
} from './lib/contacts'
import { shrinkImage } from './lib/shrinkImage'
import { downloadIcs as downloadBlob } from './lib/download'
import { NARROW_QUERY, useMediaQuery } from './lib/useMediaQuery'
import ConfirmDialog from './components/ConfirmDialog'
import Logo from './Logo'
import './ContactsPage.css'

type Mode = { kind: 'view'; id: string } | { kind: 'edit'; id: string } | { kind: 'new' } | null

/**
 * The contacts screen: address books on the left, the list in the middle, the contact on the
 * right (one at a time on a phone). Contacts are vCards on the server; this page edits their
 * common fields, and whatever else a phone wrote into them is kept.
 */
export default function ContactsPage({ onBack }: { onBack: () => void }) {
  const queryClient = useQueryClient()
  const isNarrow = useMediaQuery(NARROW_QUERY)
  const { data: books = [] } = useQuery({ queryKey: ['addressbooks'], queryFn: listAddressBooks })
  const { data: contacts = [], isLoading } = useQuery({ queryKey: ['contacts'], queryFn: () => listContacts() })
  const [bookId, setBookId] = useState<string | 'all'>('all')
  const [query, setQuery] = useState('')
  const [mode, setMode] = useState<Mode>(null)
  const [pendingImport, setPendingImport] = useState<File | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [toast, setToast] = useState<{ text: string; undo?: () => Promise<void> } | null>(null)
  const [dragging, setDragging] = useState(false)

  const refresh = async () => {
    await queryClient.invalidateQueries({ queryKey: ['contacts'] })
    await queryClient.invalidateQueries({ queryKey: ['addressbooks'] })
  }

  // A book that went away (deleted here or elsewhere) drops back to all contacts.
  useEffect(() => {
    if (bookId !== 'all' && books.length > 0 && !books.some((b) => b.id === bookId)) setBookId('all')
  }, [books, bookId])

  useEffect(() => {
    if (!toast) return
    const t = setTimeout(() => setToast(null), toast.undo ? 8000 : 3500)
    return () => clearTimeout(t)
  }, [toast])

  const shown = useMemo(
    () => contacts.filter((c) => (bookId === 'all' || c.addressBookId === bookId) && matchesSearch(c, query)),
    [contacts, bookId, query],
  )
  const groups = useMemo(() => {
    const map = new Map<string, ContactSummaryDto[]>()
    for (const c of shown) {
      const letter = groupLetter(c)
      map.set(letter, [...(map.get(letter) ?? []), c])
    }
    return [...map.entries()]
  }, [shown])

  const defaultBookId = bookId !== 'all' ? bookId : books[0]?.id ?? ''
  const selectedId = mode && mode.kind !== 'new' ? mode.id : null

  const pickImport = () => {
    const input = document.createElement('input')
    input.type = 'file'
    input.accept = '.vcf,.vcard,text/vcard,text/x-vcard'
    input.onchange = () => {
      const chosen = input.files?.[0]
      if (chosen) {
        setNotice(null)
        setPendingImport(chosen)
      }
    }
    input.click()
  }

  const doExport = async () => {
    try {
      const book = books.find((b) => b.id === bookId)
      downloadBlob(await exportVcf(book?.id), `${book?.name ?? 'contacts'}.vcf`)
    } catch (e) {
      setNotice((e as Error).message)
    }
  }

  const removeContact = async (c: ContactDto) => {
    // Kept whole before it goes, so Undo brings back everything, picture and phone-only fields included.
    const vcf = await exportContactVcf(c.id!)
    await deleteContact(c.id!)
    setMode(null)
    await refresh()
    setToast({
      text: `Deleted ${c.fullName}`,
      undo: async () => {
        await importVcf(new Blob([vcf], { type: 'text/vcard' }), { addressBookId: c.addressBookId })
        await refresh()
      },
    })
  }

  const showList = !isNarrow || !mode
  const showDetail = !isNarrow || !!mode

  return (
    <div
      className={'contacts' + (dragging ? ' is-dragging' : '')}
      onDragOver={(e) => {
        if ([...e.dataTransfer.items].some((i) => i.kind === 'file')) {
          e.preventDefault()
          setDragging(true)
        }
      }}
      onDragLeave={(e) => e.currentTarget === e.target && setDragging(false)}
      onDrop={(e) => {
        e.preventDefault()
        setDragging(false)
        const file = e.dataTransfer.files[0]
        if (file) {
          setNotice(null)
          setPendingImport(file)
        }
      }}
    >
      <header className="settings-header contacts-header">
        <button
          className="settings-back"
          onClick={() => (isNarrow && mode ? setMode(null) : onBack())}
          aria-label={isNarrow && mode ? 'Back to the list' : 'Back to calendar'}
        >
          <Icon d="M15 18l-6-6 6-6" />
        </button>
        <Logo />
        <h1>Contacts</h1>
        <div className="contacts-header-actions">
          <button type="button" className="btn-ghost" onClick={pickImport}>
            Import .vcf
          </button>
          <button type="button" className="btn-ghost" onClick={doExport} disabled={contacts.length === 0}>
            Export .vcf
          </button>
          <button type="button" className="btn-primary contacts-new" onClick={() => setMode({ kind: 'new' })}>
            ＋ New contact
          </button>
        </div>
      </header>

      {pendingImport && (
        <ImportPanel
          file={pendingImport}
          books={books}
          defaultBookId={defaultBookId}
          onDone={async (message) => {
            setPendingImport(null)
            setNotice(message)
            await refresh()
          }}
          onCancel={() => setPendingImport(null)}
        />
      )}
      {notice && (
        <p className="contacts-notice" role="status">
          {notice}
          <button type="button" className="link-btn" onClick={() => setNotice(null)} aria-label="Dismiss">
            ✕
          </button>
        </p>
      )}

      <div className="contacts-body">
        {isNarrow ? (
          showList && (
            <div className="field contacts-book-select">
              <select value={bookId} onChange={(e) => setBookId(e.target.value)} aria-label="Address book">
                <option value="all">All contacts ({contacts.length})</option>
                {books.map((b) => (
                  <option key={b.id} value={b.id}>
                    {b.name} ({Number(b.contactCount)})
                  </option>
                ))}
              </select>
            </div>
          )
        ) : (
          <BookNav
            books={books}
            total={contacts.length}
            selected={bookId}
            onSelect={setBookId}
            onChanged={refresh}
            onNotice={setNotice}
          />
        )}

        {showList && (
          <section className="contacts-list" aria-label="Contacts">
            <div className="contacts-search">
              <Icon d="M11 19a8 8 0 1 0 0-16 8 8 0 0 0 0 16zM21 21l-4.35-4.35" />
              <input
                type="search"
                placeholder="Search contacts"
                value={query}
                onChange={(e) => setQuery(e.target.value)}
                aria-label="Search contacts"
              />
            </div>
            <div className="contacts-scroll">
              {isLoading ? (
                <p className="contacts-empty">Loading…</p>
              ) : shown.length === 0 ? (
                <p className="contacts-empty">
                  {query ? 'No contact matches.' : 'No contacts yet. Add one, or import a .vcf file from your phone or another app.'}
                </p>
              ) : (
                groups.map(([letter, list]) => (
                  <div key={letter} className="contacts-group">
                    <h3>{letter}</h3>
                    {list.map((c) => (
                      <button
                        key={c.id}
                        type="button"
                        className={'contact-row' + (selectedId === c.id ? ' active' : '')}
                        onClick={() => setMode({ kind: 'view', id: c.id })}
                      >
                        <ContactAvatar contact={c} size={36} />
                        <span className="contact-row-text">
                          <span className="contact-row-name">{c.fullName}</span>
                          {(c.organization || c.email || c.phone) && (
                            <span className="contact-row-sub">{c.organization || c.email || c.phone}</span>
                          )}
                        </span>
                      </button>
                    ))}
                  </div>
                ))
              )}
            </div>
          </section>
        )}

        {showDetail && (
          <section className="contacts-detail" aria-label="Contact">
            {mode?.kind === 'view' ? (
              <ContactView
                key={mode.id}
                id={mode.id}
                books={books}
                onEdit={() => setMode({ kind: 'edit', id: mode.id })}
                onDelete={(c) => removeContact(c).catch((e) => setNotice((e as Error).message))}
              />
            ) : mode?.kind === 'edit' ? (
              <EditExisting
                key={mode.id}
                id={mode.id}
                books={books}
                onDone={async (saved) => {
                  await refresh()
                  setMode({ kind: 'view', id: saved ?? mode.id })
                }}
              />
            ) : mode?.kind === 'new' ? (
              <ContactEditor
                contact={null}
                books={books}
                defaultBookId={defaultBookId}
                onSaved={async (c) => {
                  await refresh()
                  setMode({ kind: 'view', id: c.id! })
                }}
                onCancel={() => setMode(null)}
              />
            ) : (
              <div className="contacts-placeholder">
                <Icon d="M20 21v-2a4 4 0 0 0-4-4H8a4 4 0 0 0-4 4v2M12 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8z" size={40} />
                <p>{contacts.length > 0 ? 'Pick a contact to see it here.' : 'Your contacts will show here.'}</p>
                <p className="settings-hint">
                  Drop a .vcf file anywhere on this page to import it. Phones and other apps sync these contacts too.
                </p>
              </div>
            )}
          </section>
        )}
      </div>

      {toast && (
        <div className="undo-toast contacts-toast" role="status" aria-live="polite">
          {toast.text}
          {toast.undo && (
            <button
              type="button"
              className="link-btn"
              onClick={() => {
                const undo = toast.undo!
                setToast(null)
                undo().then(
                  () => setToast({ text: 'Contact restored' }),
                  (e) => setNotice((e as Error).message),
                )
              }}
            >
              Undo
            </button>
          )}
        </div>
      )}
    </div>
  )
}

/* --- Address books ---------------------------------------------------------------------- */

function BookNav({
  books,
  total,
  selected,
  onSelect,
  onChanged,
  onNotice,
}: {
  books: AddressBookDto[]
  total: number
  selected: string
  onSelect: (id: string) => void
  onChanged: () => Promise<void>
  onNotice: (text: string) => void
}) {
  const [adding, setAdding] = useState(false)
  const [renaming, setRenaming] = useState<string | null>(null)
  const [name, setName] = useState('')
  const [confirm, setConfirm] = useState<AddressBookDto | null>(null)
  const fail = (e: unknown) => onNotice((e as Error).message)

  const add = useMutation({
    mutationFn: () => createAddressBook(name.trim()),
    onSuccess: async (b) => {
      setAdding(false)
      setName('')
      await onChanged()
      onSelect(b.id)
    },
    onError: fail,
  })
  const rename = useMutation({
    mutationFn: (b: AddressBookDto) => renameAddressBook(b.id, name.trim(), b.color),
    onSuccess: async () => {
      setRenaming(null)
      await onChanged()
    },
    onError: fail,
  })
  const remove = useMutation({
    mutationFn: (id: string) => deleteAddressBook(id),
    onSuccess: async () => {
      onSelect('all')
      await onChanged()
    },
    onError: fail,
  })

  const count = (n: number | string) => <span className="settings-nav-count contacts-count">{Number(n)}</span>

  return (
    <nav className="settings-nav contacts-nav" aria-label="Address books">
      <button className={navClass(selected === 'all')} onClick={() => onSelect('all')}>
        <Icon d="M17 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2M9 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM23 21v-2a4 4 0 0 0-3-3.87M16 3.13a4 4 0 0 1 0 7.75" />
        All contacts {count(total)}
      </button>
      <div className="settings-nav-divider" />
      {books.map((b) =>
        renaming === b.id ? (
          <form
            key={b.id}
            className="contacts-book-form"
            onSubmit={(e) => {
              e.preventDefault()
              if (name.trim()) rename.mutate(b)
            }}
          >
            <input autoFocus value={name} maxLength={200} onChange={(e) => setName(e.target.value)} aria-label="Address book name" />
            <button type="submit" className="link-btn" disabled={!name.trim()}>
              Save
            </button>
            <button type="button" className="link-btn" onClick={() => setRenaming(null)}>
              Cancel
            </button>
          </form>
        ) : (
          <div key={b.id} className="contacts-book">
            <button className={navClass(selected === b.id)} onClick={() => onSelect(b.id)}>
              <Icon d="M4 19.5A2.5 2.5 0 0 1 6.5 17H20V3H6.5A2.5 2.5 0 0 0 4 5.5v14zM20 17v4H6.5A2.5 2.5 0 0 1 4 18.5" />
              <span className="contacts-book-name">{b.name}</span> {count(b.contactCount)}
            </button>
            {selected === b.id && (
              <span className="contacts-book-actions">
                <button
                  type="button"
                  className="link-btn"
                  onClick={() => {
                    setName(b.name)
                    setRenaming(b.id)
                  }}
                >
                  Rename
                </button>
                <button type="button" className="link-btn contacts-danger" onClick={() => setConfirm(b)}>
                  Delete
                </button>
              </span>
            )}
          </div>
        ),
      )}
      {adding ? (
        <form
          className="contacts-book-form"
          onSubmit={(e) => {
            e.preventDefault()
            if (name.trim()) add.mutate()
          }}
        >
          <input
            autoFocus
            value={name}
            maxLength={200}
            placeholder="Address book name"
            onChange={(e) => setName(e.target.value)}
            aria-label="New address book name"
          />
          <button type="submit" className="link-btn" disabled={!name.trim() || add.isPending}>
            Add
          </button>
          <button type="button" className="link-btn" onClick={() => setAdding(false)}>
            Cancel
          </button>
        </form>
      ) : (
        <button
          type="button"
          className="side-link contacts-add-book"
          onClick={() => {
            setName('')
            setRenaming(null)
            setAdding(true)
          }}
        >
          ＋ New address book
        </button>
      )}

      {confirm && (
        <ConfirmDialog
          title="Delete address book"
          message={`Delete "${confirm.name}" and ${plural(Number(confirm.contactCount), 'contact')} in it? This cannot be undone.`}
          confirmLabel="Delete address book"
          onConfirm={() => {
            remove.mutate(confirm.id)
            setConfirm(null)
          }}
          onClose={() => setConfirm(null)}
        />
      )}
    </nav>
  )
}

/* --- Import ----------------------------------------------------------------------------- */

function ImportPanel({
  file,
  books,
  defaultBookId,
  onDone,
  onCancel,
}: {
  file: File
  books: AddressBookDto[]
  defaultBookId: string
  onDone: (message: string) => void
  onCancel: () => void
}) {
  const [target, setTarget] = useState<string>(defaultBookId || 'new')
  const [newName, setNewName] = useState(file.name.replace(/\.(vcf|vcard)$/i, ''))
  const [error, setError] = useState<string | null>(null)
  const run = useMutation({
    mutationFn: () =>
      importVcf(file, target === 'new' ? { newAddressBookName: newName.trim() || 'Imported' } : { addressBookId: target }),
    onSuccess: (r) => {
      const parts = [`Imported ${plural(r.imported, 'new contact')}`]
      if (r.updated) parts.push(`updated ${r.updated}`)
      if (r.skipped) parts.push(`skipped ${r.skipped} already there or unreadable`)
      let message = parts.join(', ') + '.'
      if (r.photosDropped) message += ` ${plural(r.photosDropped, 'picture was', 'pictures were')} too large and left out.`
      onDone(message)
    },
    onError: (e) => setError((e as Error).message || 'Import failed — is it a .vcf file?'),
  })

  return (
    <div className="io-panel contacts-import">
      <span className="io-panel-label">Import “{file.name}” into</span>
      <div className="io-import-grid">
        <div className="field">
          <label htmlFor="vcf-target">Address book</label>
          <select id="vcf-target" value={target} onChange={(e) => setTarget(e.target.value)}>
            {books.map((b) => (
              <option key={b.id} value={b.id}>
                {b.name}
              </option>
            ))}
            <option value="new">New address book…</option>
          </select>
        </div>
        {target === 'new' && (
          <div className="field">
            <label htmlFor="vcf-new-name">Name</label>
            <input id="vcf-new-name" value={newName} maxLength={200} onChange={(e) => setNewName(e.target.value)} />
          </div>
        )}
      </div>
      <p className="field-hint">
        A contact that is already here (the same card from the same app) is updated, not added twice.
      </p>
      {error && <p className="error">{error}</p>}
      <div className="io-actions">
        <button type="button" className="btn-primary" onClick={() => run.mutate()} disabled={run.isPending || (target === 'new' && !newName.trim())}>
          {run.isPending ? 'Importing…' : 'Import'}
        </button>
        <button type="button" className="btn-ghost" onClick={onCancel}>
          Cancel
        </button>
      </div>
    </div>
  )
}

/* --- One contact ------------------------------------------------------------------------ */

function ContactView({
  id,
  books,
  onEdit,
  onDelete,
}: {
  id: string
  books: AddressBookDto[]
  onEdit: () => void
  onDelete: (c: ContactDto) => void
}) {
  const { data: c, error } = useQuery({ queryKey: ['contact', id], queryFn: () => getContact(id) })
  if (error) return <p className="contacts-empty">This contact is gone.</p>
  if (!c) return <p className="contacts-empty">Loading…</p>

  const subtitle = [c.jobTitle, [c.organization, c.department].filter(Boolean).join(' · ')].filter(Boolean).join(', ')
  const book = books.find((b) => b.id === c.addressBookId)
  const birthday = formatBirthday(c.birthday)
  const values = (list: ContactValue[] | undefined, href: (v: string) => string | null) =>
    (list ?? []).map((v, i) => {
      const link = href(v.value)
      return (
        <div key={i} className="contact-field">
          <span className="contact-field-label">{labelText(v.label)}</span>
          {link ? (
            <a href={link} target={link.startsWith('http') ? '_blank' : undefined} rel="noreferrer noopener">
              {v.value}
            </a>
          ) : (
            <span>{v.value}</span>
          )}
        </div>
      )
    })

  return (
    <div className="contact-card">
      <div className="contact-hero">
        <PhotoControl contact={c} />
        <div className="contact-hero-text">
          <h2>{c.fullName}</h2>
          {c.nickname && <p className="contact-nick">“{c.nickname}”</p>}
          {subtitle && <p className="contact-sub">{subtitle}</p>}
        </div>
      </div>
      <div className="contact-actions">
        <button type="button" className="btn-primary" onClick={onEdit}>
          Edit
        </button>
        <button
          type="button"
          className="btn-ghost"
          onClick={async () => downloadBlob(new Blob([await exportContactVcf(id)], { type: 'text/vcard' }), `${c.fullName || 'contact'}.vcf`)}
        >
          Download vCard
        </button>
        <button type="button" className="btn-ghost users-delete" onClick={() => onDelete(c)}>
          Delete
        </button>
      </div>

      <div className="contact-fields">
        {values(c.phones, (v) => `tel:${v.replace(/[^\d+*#,;]/g, '')}`)}
        {values(c.emails, (v) => `mailto:${v}`)}
        {(c.addresses ?? []).map((a: ContactAddress, i) => (
          <div key={`a${i}`} className="contact-field">
            <span className="contact-field-label">{labelText(a.label)}</span>
            <span className="contact-address">
              {addressLines(a).map((l, j) => (
                <span key={j}>{l}</span>
              ))}
            </span>
          </div>
        ))}
        {values(c.urls, (v) => (/^https?:\/\//i.test(v) ? v : /^[\w.-]+\.[a-z]{2,}(\/|$)/i.test(v) ? `https://${v}` : null))}
        {birthday && (
          <div className="contact-field">
            <span className="contact-field-label">Birthday</span>
            <span>{birthday}</span>
          </div>
        )}
        {c.note && (
          <div className="contact-field">
            <span className="contact-field-label">Note</span>
            <span className="contact-note">{c.note}</span>
          </div>
        )}
        {books.length > 1 && book && (
          <div className="contact-field">
            <span className="contact-field-label">Address book</span>
            <span>{book.name}</span>
          </div>
        )}
      </div>
    </div>
  )
}

/** The picture (or initials) with a button to change it; changes save at once. */
function PhotoControl({ contact }: { contact: ContactDto }) {
  const queryClient = useQueryClient()
  const [error, setError] = useState<string | null>(null)
  const save = useMutation({
    mutationFn: async (file: File | null) =>
      file ? setContactPhoto(contact.id!, await shrinkImage(file)) : clearContactPhoto(contact.id!),
    onSuccess: async (updated) => {
      setError(null)
      queryClient.setQueryData(['contact', contact.id], updated)
      await queryClient.invalidateQueries({ queryKey: ['contacts'] })
    },
    onError: (e) => setError((e as Error).message || 'Couldn’t read that picture.'),
  })
  const pick = () => {
    const input = document.createElement('input')
    input.type = 'file'
    input.accept = 'image/png,image/jpeg,image/webp,image/gif'
    input.onchange = () => {
      const chosen = input.files?.[0]
      if (chosen) save.mutate(chosen)
    }
    input.click()
  }
  return (
    <div className="contact-photo">
      <div className="avatar-with-badge">
        <ContactAvatar contact={contact} size={88} />
        <button type="button" className="avatar-cam" onClick={pick} aria-label="Change picture" disabled={save.isPending}>
          <Icon d="M23 19a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4l2-3h6l2 3h4a2 2 0 0 1 2 2zM12 17a4 4 0 1 0 0-8 4 4 0 0 0 0 8z" size={14} />
        </button>
      </div>
      {contact.hasPhoto && (
        <button type="button" className="link-btn contact-photo-remove" onClick={() => save.mutate(null)} disabled={save.isPending}>
          Remove picture
        </button>
      )}
      {error && <p className="error">{error}</p>}
    </div>
  )
}

/** Initials, or the picture once the avatar is on screen (fetched lazily: a list can be long). */
function ContactAvatar({
  contact,
  size,
}: {
  contact: { id?: string; hasPhoto?: boolean; updatedAt?: string; fullName?: string | null; givenName?: string | null; familyName?: string | null }
  size: number
}) {
  const ref = useRef<HTMLSpanElement>(null)
  const [visible, setVisible] = useState(false)
  useEffect(() => {
    const el = ref.current
    if (!el || !contact.hasPhoto) return
    const observer = new IntersectionObserver((entries) => entries.some((e) => e.isIntersecting) && setVisible(true), {
      rootMargin: '200px',
    })
    observer.observe(el)
    return () => observer.disconnect()
  }, [contact.hasPhoto])
  const { data: url } = useQuery({
    queryKey: ['contact-photo', contact.id, contact.updatedAt],
    queryFn: () => fetchContactPhoto(contact.id!),
    enabled: !!contact.hasPhoto && visible && !!contact.id,
    staleTime: Infinity,
  })
  return (
    <span ref={ref} className="contact-avatar" style={{ width: size, height: size, fontSize: size * 0.38 }} aria-hidden="true">
      {url ? <img src={url} alt="" /> : initials(contact)}
    </span>
  )
}

/* --- Editing ---------------------------------------------------------------------------- */

function EditExisting({ id, books, onDone }: { id: string; books: AddressBookDto[]; onDone: (savedId?: string) => void }) {
  const { data: c } = useQuery({ queryKey: ['contact', id], queryFn: () => getContact(id) })
  const queryClient = useQueryClient()
  if (!c) return <p className="contacts-empty">Loading…</p>
  return (
    <ContactEditor
      contact={c}
      books={books}
      defaultBookId={c.addressBookId!}
      onSaved={(saved) => {
        queryClient.setQueryData(['contact', id], saved)
        onDone(saved.id)
      }}
      onCancel={() => onDone()}
    />
  )
}

function ContactEditor({
  contact,
  books,
  defaultBookId,
  onSaved,
  onCancel,
}: {
  contact: ContactDto | null
  books: AddressBookDto[]
  defaultBookId: string
  onSaved: (c: ContactDto) => void
  onCancel: () => void
}) {
  const [form, setForm] = useState<ContactForm>(() => toForm(contact, defaultBookId))
  // The rarely used name parts stay folded away unless the contact has them.
  const [moreName, setMoreName] = useState(
    () => !!(contact?.prefix || contact?.middleName || contact?.suffix || contact?.nickname || toForm(contact, '').shownAs),
  )
  const [error, setError] = useState<string | null>(null)
  const set = <K extends keyof ContactForm>(key: K, value: ContactForm[K]) => setForm((f) => ({ ...f, [key]: value }))

  const save = useMutation({
    mutationFn: async () => {
      const body = fromForm(form)
      return contact ? updateContact(contact.id!, { ...body, baseVersion: contact.version ?? null }) : createContact(body)
    },
    onSuccess: onSaved,
    onError: (e) => setError((e as Error).message),
  })

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && onCancel()
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [onCancel])

  const text = (key: keyof ContactForm, label: string, opts: { max?: number; placeholder?: string; wide?: boolean } = {}) => (
    <div className={'field' + (opts.wide ? ' contact-wide' : '')}>
      <label htmlFor={`cf-${key}`}>{label}</label>
      <input
        id={`cf-${key}`}
        value={form[key] as string}
        maxLength={opts.max ?? 200}
        placeholder={opts.placeholder}
        onChange={(e) => set(key, e.target.value as never)}
      />
    </div>
  )

  return (
    <form
      className="contact-card contact-editor"
      onSubmit={(e) => {
        e.preventDefault()
        setError(null)
        save.mutate()
      }}
    >
      <h2>{contact ? 'Edit contact' : 'New contact'}</h2>

      <Section title="Name">
        {moreName && text('prefix', 'Prefix', { max: 100, placeholder: 'Dr.' })}
        {text('givenName', 'First name')}
        {moreName && text('middleName', 'Middle name')}
        {text('familyName', 'Last name')}
        {moreName && text('suffix', 'Suffix', { max: 100, placeholder: 'Jr.' })}
        {moreName && text('nickname', 'Nickname')}
        {moreName &&
          text('shownAs', 'Shown as', {
            max: 500,
            wide: true,
            placeholder: derivedName(form) || 'Made from the name',
          })}
        {!moreName && (
          <button type="button" className="link-btn contact-wide contact-more" onClick={() => setMoreName(true)}>
            More name fields
          </button>
        )}
      </Section>

      <Section title="Work">
        {text('organization', 'Company', { max: 300 })}
        {text('department', 'Department', { max: 300 })}
        {text('jobTitle', 'Job title', { max: 300, wide: true })}
      </Section>

      <ValueList
        title="Phone"
        values={form.phones}
        labels={PHONE_LABELS}
        newLabel="mobile"
        inputType="tel"
        max={64}
        onChange={(v) => set('phones', v)}
      />
      <ValueList title="Email" values={form.emails} labels={EMAIL_LABELS} newLabel="home" inputType="email" max={320} onChange={(v) => set('emails', v)} />
      <AddressList addresses={form.addresses} onChange={(v) => set('addresses', v)} />
      <ValueList title="Website" values={form.urls} labels={URL_LABELS} newLabel={null} inputType="url" max={1000} onChange={(v) => set('urls', v)} />

      <Section title="Birthday">
        <div className="contact-birthday contact-wide">
          <input
            aria-label="Day"
            inputMode="numeric"
            placeholder="Day"
            maxLength={2}
            value={form.birthday.day}
            onChange={(e) => set('birthday', { ...form.birthday, day: e.target.value.replace(/\D/g, '') })}
          />
          <select aria-label="Month" value={form.birthday.month} onChange={(e) => set('birthday', { ...form.birthday, month: e.target.value })}>
            <option value="">Month</option>
            {Array.from({ length: 12 }, (_, i) => (
              <option key={i} value={String(i + 1)}>
                {new Date(Date.UTC(2000, i, 1)).toLocaleDateString(dateLocale(), { month: 'long', timeZone: 'UTC' })}
              </option>
            ))}
          </select>
          <input
            aria-label="Year (optional)"
            inputMode="numeric"
            placeholder="Year (optional)"
            maxLength={4}
            value={form.birthday.year}
            onChange={(e) => set('birthday', { ...form.birthday, year: e.target.value.replace(/\D/g, '') })}
          />
        </div>
      </Section>

      <Section title="Note">
        <div className="field contact-wide">
          <textarea aria-label="Note" rows={4} maxLength={8000} value={form.note} onChange={(e) => set('note', e.target.value)} />
        </div>
      </Section>

      {books.length > 1 && (
        <Section title="Address book">
          <div className="field contact-wide">
            <select aria-label="Address book" value={form.addressBookId} onChange={(e) => set('addressBookId', e.target.value)}>
              {books.map((b) => (
                <option key={b.id} value={b.id}>
                  {b.name}
                </option>
              ))}
            </select>
          </div>
        </Section>
      )}

      {error && <p className="error">{error}</p>}
      <div className="contact-actions contact-editor-actions">
        <button type="submit" className="btn-primary" disabled={save.isPending || !hasName(form)}>
          {save.isPending ? 'Saving…' : 'Save'}
        </button>
        <button type="button" className="btn-ghost" onClick={onCancel}>
          Cancel
        </button>
        {!hasName(form) && <span className="field-hint">Give it a name, a company, an email address or a phone number.</span>}
      </div>
    </form>
  )
}

function Section({ title, children }: { title: string; children: ReactNode }) {
  return (
    <fieldset className="contact-section">
      <legend>{title}</legend>
      <div className="contact-grid">{children}</div>
    </fieldset>
  )
}

/** A label picker: the built-in labels, or a custom one typed in. */
function LabelPicker({
  value,
  labels,
  onChange,
}: {
  value: string | null | undefined
  labels: readonly string[]
  onChange: (label: string | null) => void
}) {
  const known = !value || labels.includes(value.toLowerCase())
  const [custom, setCustom] = useState(!known)
  if (custom) {
    return (
      <input
        className="contact-label-input"
        aria-label="Label"
        value={value ?? ''}
        maxLength={64}
        placeholder="Label"
        onChange={(e) => onChange(e.target.value)}
        onBlur={() => !value?.trim() && setCustom(false)}
      />
    )
  }
  return (
    <select
      className="contact-label-select"
      aria-label="Label"
      // No label at all reads as "other", but stays none until another is picked.
      value={value ? value.toLowerCase() : 'other'}
      onChange={(e) => {
        if (e.target.value === '__custom') {
          setCustom(true)
          onChange('')
        } else onChange(e.target.value)
      }}
    >
      {labels.map((l) => (
        <option key={l} value={l}>
          {labelText(l)}
        </option>
      ))}
      <option value="__custom">Custom…</option>
    </select>
  )
}

function ValueList({
  title,
  values,
  labels,
  newLabel,
  inputType,
  max,
  onChange,
}: {
  title: string
  values: ContactValue[]
  labels: readonly string[]
  newLabel: string | null
  inputType: string
  max: number
  onChange: (values: ContactValue[]) => void
}) {
  const update = (i: number, v: Partial<ContactValue>) => onChange(values.map((x, j) => (j === i ? { ...x, ...v } : x)))
  return (
    <Section title={title}>
      {values.map((v, i) => (
        <div key={i} className="contact-value contact-wide">
          <LabelPicker value={v.label} labels={labels} onChange={(label) => update(i, { label })} />
          <input
            type={inputType}
            aria-label={title}
            value={v.value}
            maxLength={max}
            onChange={(e) => update(i, { value: e.target.value })}
          />
          <RemoveButton label={`Remove ${title.toLowerCase()}`} onClick={() => onChange(values.filter((_, j) => j !== i))} />
        </div>
      ))}
      <button
        type="button"
        className="link-btn contact-wide contact-more"
        onClick={() => values.length < 50 && onChange([...values, { value: '', label: newLabel }])}
      >
        ＋ Add {title.toLowerCase()}
      </button>
    </Section>
  )
}

function AddressList({ addresses, onChange }: { addresses: ContactAddress[]; onChange: (a: ContactAddress[]) => void }) {
  const update = (i: number, v: Partial<ContactAddress>) => onChange(addresses.map((x, j) => (j === i ? { ...x, ...v } : x)))
  const part = (i: number, key: keyof ContactAddress, label: string, wide = false) => (
    <input
      className={wide ? 'contact-wide' : undefined}
      aria-label={label}
      placeholder={label}
      maxLength={key === 'street' ? 500 : 200}
      value={addresses[i][key] ?? ''}
      onChange={(e) => update(i, { [key]: e.target.value })}
    />
  )
  return (
    <Section title="Address">
      {addresses.map((a, i) => (
        <div key={i} className="contact-address-edit contact-wide">
          <div className="contact-value">
            <LabelPicker value={a.label} labels={ADDRESS_LABELS} onChange={(label) => update(i, { label })} />
            <span className="contact-value-spacer" />
            <RemoveButton label="Remove address" onClick={() => onChange(addresses.filter((_, j) => j !== i))} />
          </div>
          <div className="contact-address-grid">
            {part(i, 'street', 'Street', true)}
            {part(i, 'extended', 'Apartment, suite, floor', true)}
            {part(i, 'postalCode', 'Postal code')}
            {part(i, 'city', 'City')}
            {part(i, 'region', 'State or region')}
            {part(i, 'country', 'Country')}
          </div>
        </div>
      ))}
      <button
        type="button"
        className="link-btn contact-wide contact-more"
        onClick={() => addresses.length < 50 && onChange([...addresses, { label: 'home' }])}
      >
        ＋ Add address
      </button>
    </Section>
  )
}

function RemoveButton({ label, onClick }: { label: string; onClick: () => void }) {
  return (
    <button type="button" className="contact-remove" onClick={onClick} aria-label={label} title={label}>
      ✕
    </button>
  )
}

/* --- Small pieces ----------------------------------------------------------------------- */

const navClass = (active: boolean) => 'settings-nav-item' + (active ? ' active' : '')

function plural(n: number, one: string, many = one + 's') {
  return `${n} ${n === 1 ? one : many}`
}

function Icon({ d, size = 18 }: { d: string; size?: number }) {
  return (
    <svg width={size} height={size} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
      <path d={d} />
    </svg>
  )
}
