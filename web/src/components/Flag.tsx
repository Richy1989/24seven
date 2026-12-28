import type { ReactNode } from 'react'

// Drawn here, not emoji: Windows shows flag emoji as two letters. All are 60×40.
const FLAGS: Record<string, ReactNode> = {
  en: (
    <>
      <path fill="#012169" d="M0 0h60v40H0z" />
      <path stroke="#fff" strokeWidth="8" d="m0 0 60 40M60 0 0 40" />
      <path stroke="#c8102e" strokeWidth="3" d="m0 0 60 40M60 0 0 40" />
      <path stroke="#fff" strokeWidth="13" d="M30 0v40M0 20h60" />
      <path stroke="#c8102e" strokeWidth="8" d="M30 0v40M0 20h60" />
    </>
  ),
  de: (
    <>
      <path fill="#000" d="M0 0h60v14H0z" />
      <path fill="#d00" d="M0 13.3h60V27H0z" />
      <path fill="#ffce00" d="M0 26.7h60V40H0z" />
    </>
  ),
}

/** The flag shown beside a language's name; a globe for "automatic" and languages without one. */
export function Flag({ code }: { code: string | null }) {
  const flag = code && FLAGS[code]
  return flag ? (
    <svg className="flag" viewBox="0 0 60 40" fill="none" aria-hidden="true">
      {flag}
    </svg>
  ) : (
    <svg className="flag flag-globe" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" aria-hidden="true">
      <circle cx="12" cy="12" r="9" />
      <path d="M3 12h18M12 3c5 5.5 5 12.5 0 18M12 3c-5 5.5-5 12.5 0 18" />
    </svg>
  )
}
