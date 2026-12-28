import { useEffect, useRef, useState, type KeyboardEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { saveLanguage } from '../api/profile'
import { getTokens } from '../auth/authStorage'
import { getLanguagePref, setLanguagePref } from '../i18n'
import { LANGUAGES } from '../i18n/languages'
import { FormIcon } from './FormIcons'
import { Flag } from './Flag'
import { Popover, type Anchor } from './Popover'

// As in App.css: the list's place is worked out before it is drawn.
const WIDTH = 290
const ROW = 38
const FRAME = 12
const MAX_HEIGHT = 360
const MARGIN = 10

const SORTED = [...LANGUAGES].sort((a, b) => a.name.localeCompare(b.name))

/**
 * The app's language: a button with its flag and name that opens the list of all of them. Each is
 * named in the language itself, so it can be found by someone who can't read the one shown.
 * `compact` (sign-in screen, profile menu) is small and names the language on screen, also while
 * it is picked automatically.
 */
export function LanguagePicker({ compact = false }: { compact?: boolean }) {
  const { t, i18n } = useTranslation()
  const [pref, setPref] = useState(getLanguagePref)
  const [list, setList] = useState<{ anchor: Anchor; height: number } | null>(null)
  const button = useRef<HTMLButtonElement>(null)
  const listRef = useRef<HTMLDivElement>(null)

  const nameOf = (l: (typeof LANGUAGES)[number]) => (l.complete ? l.name : t('display.languageInProgress', { language: l.name }))
  const shown = LANGUAGES.find((l) => l.code === (compact ? i18n.language : pref))
  const automatic = t('display.languageAutomatic')

  function open() {
    const r = button.current!.getBoundingClientRect()
    const wanted = Math.min(MAX_HEIGHT, (LANGUAGES.length + 1) * ROW + FRAME)
    const below = window.innerHeight - r.bottom - 6 - MARGIN
    const above = r.top - 6 - MARGIN
    const up = below < wanted && above > below
    const height = Math.min(wanted, up ? above : below)
    const x = Math.max(MARGIN, Math.min(r.left, window.innerWidth - WIDTH - MARGIN))
    setList({ anchor: { x, y: up ? r.top - 6 - height : r.bottom + 6 }, height })
  }

  // The picked one has the focus, so the arrow keys go on from it.
  useEffect(() => {
    if (list) listRef.current?.querySelector<HTMLElement>('[aria-selected=true]')?.focus()
  }, [list])

  function close() {
    setList(null)
    button.current?.focus()
  }

  async function pick(code: string | null) {
    close()
    setPref(code)
    await setLanguagePref(code)
    if (getTokens()) void saveLanguage() // signing in tells the server too
  }

  function onKey(e: KeyboardEvent) {
    const rows = [...listRef.current!.querySelectorAll<HTMLElement>('[role=option]')]
    const at = rows.indexOf(document.activeElement as HTMLElement)
    let to: HTMLElement | undefined
    if (e.key === 'ArrowDown') to = rows[Math.min(at + 1, rows.length - 1)]
    else if (e.key === 'ArrowUp') to = rows[Math.max(at - 1, 0)]
    else if (e.key === 'Home') to = rows[0]
    else if (e.key === 'End') to = rows[rows.length - 1]
    else if (e.key.length === 1 && e.key !== ' ' && !e.ctrlKey && !e.metaKey && !e.altKey) {
      // A letter goes to the next language starting with it.
      const letter = e.key.toLowerCase()
      to = [...rows.slice(at + 1), ...rows.slice(0, at + 1)].find((r) => r.textContent!.toLowerCase().startsWith(letter))
    } else return
    e.preventDefault()
    to?.focus()
  }

  const option = (code: string | null, name: string) => (
    <button
      key={code ?? 'auto'}
      type="button"
      role="option"
      aria-selected={pref === code}
      className={'language-option' + (pref === code ? ' active' : '')}
      lang={code ?? undefined}
      onClick={() => void pick(code)}
    >
      <Flag code={code} />
      <span>{name}</span>
    </button>
  )

  return (
    <>
      <button
        ref={button}
        type="button"
        className={'language-button' + (compact ? ' is-compact' : '')}
        aria-haspopup="listbox"
        aria-expanded={list !== null}
        aria-label={`${t('display.language')}: ${shown ? shown.name : automatic}`}
        onClick={open}
      >
        <Flag code={shown?.code ?? null} />
        <span>{shown ? nameOf(shown) : automatic}</span>
        <FormIcon name="chevron" />
      </button>
      {!compact && shown && !shown.complete && <p className="field-hint">{t('display.languageInProgressHint')}</p>}
      {list && (
        <Popover anchor={list.anchor} onClose={close} className="language-list">
          <div ref={listRef} role="listbox" aria-label={t('display.language')} style={{ height: list.height }} onKeyDown={onKey}>
            {option(null, automatic)}
            {SORTED.map((l) => option(l.code, nameOf(l)))}
          </div>
        </Popover>
      )}
    </>
  )
}
