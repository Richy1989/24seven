import { useEffect, useRef, useState } from 'react'
import { Trans, useTranslation } from 'react-i18next'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from './api/client'
import { getProfile } from './api/profile'
import { confirmEmail, getAuthConfig, requestPasswordReset, resendActivation, resetPassword } from './api/password'
import { dateLocale } from './i18n'
import { getVisibleCalendars, getVisibleCategories, saveVisibleCalendars, saveVisibleCategories } from './prefs'
import { getTokens, onTokensChangedElsewhere, setTokens, tokenChange, type AuthTokens } from './auth/authStorage'
import { signOut } from './auth/session'
import { clearEventClipboard } from './lib/eventClipboard'
import { getNotifyMode } from './push/webPush'
import { startLocalReminderPoller, stopLocalReminderPoller } from './push/localReminders'
import CalendarView from './CalendarView'
import { ClockProvider, useHour12 } from './clock'
import { WeekStartProvider } from './weekStart'
import { ThemeProvider } from './theme'
import { formatTime } from './lib/dates'
import SearchBar from './SearchBar'
import ProfileMenu from './ProfileMenu'
import { LanguagePicker } from './components/LanguagePicker'
import SettingsPage from './SettingsPage'
import ContactsPage from './ContactsPage'
import BackupReminder from './components/BackupReminder'
import Logo from './Logo'
import { NARROW_QUERY, useMediaQuery } from './lib/useMediaQuery'
import './App.css'

type Mode = 'login' | 'register'

/**
 * The reset link lands on /reset-password?email=…&token=…. There's no router here, so the
 * parameters are read straight off the URL once, before anything renders.
 */
function readResetRequest(): { email: string; token: string } | null {
  if (window.location.pathname !== '/reset-password') return null
  const params = new URLSearchParams(window.location.search)
  const email = params.get('email')
  const token = params.get('token')
  return email && token ? { email, token } : null
}

/** The confirmation link lands on /confirm-email?email=…&token=…, signed in or not. */
function readConfirmRequest(): { email: string; token: string } | null {
  if (window.location.pathname !== '/confirm-email') return null
  const params = new URLSearchParams(window.location.search)
  const email = params.get('email')
  const token = params.get('token')
  return email && token ? { email, token } : null
}

/** Drops the token from the address bar so it isn't left in history or copied by accident. */
function clearResetUrl() {
  window.history.replaceState(null, '', '/')
}

export default function App() {
  useTranslation() // the whole app is drawn again when the language changes
  // All hooks must run unconditionally and in a stable order — keep them above any
  // early return, or the hook count changes between logged-out/in renders and React throws.
  const [tokens, setAuth] = useState<AuthTokens | null>(getTokens())
  // null = calendar screen; otherwise the settings page, opened on that section.
  const [settingsSection, setSettingsSection] = useState<'general' | 'calendars' | 'categories' | 'users' | null>(() => {
    const section = new URLSearchParams(window.location.search).get('settings')
    return section === 'general' || section === 'calendars' || section === 'categories' || section === 'users' ? section : null
  })
  // The contacts page instead of the calendar (?contacts in the address, so a reload stays there).
  const [contactsOpen, setContactsOpen] = useState(() => new URLSearchParams(window.location.search).has('contacts'))
  const openContacts = (open: boolean) => {
    setContactsOpen(open)
    const url = new URL(window.location.href)
    if (open) url.searchParams.set('contacts', '')
    else url.searchParams.delete('contacts')
    window.history.replaceState(null, '', url)
  }
  // A search pick sets this; CalendarView watches it and jumps to that day. The bumping
  // counter lets picking the same date twice re-trigger the navigation.
  const [focus, setFocus] = useState<{ date: string; n: number } | null>(null)
  const isNarrow = useMediaQuery(NARROW_QUERY)
  // Which calendars/categories are shown: null = all. Persisted locally so the choice sticks.
  const [visibleCals, setVisibleCals] = useState<string[] | null>(getVisibleCalendars())
  const [visibleCats, setVisibleCats] = useState<string[] | null>(getVisibleCategories())
  const { data: profile } = useQuery({
    queryKey: ['profile'],
    queryFn: getProfile,
    enabled: !!tokens,
    // The admin's badge of waiting sign-ups stays current without a reload.
    refetchInterval: (query) => (query.state.data?.isAdmin ? 5 * 60_000 : false),
  })
  // Arriving on a confirmation link shows its outcome first, whoever is signed in.
  const [confirmRequest, setConfirmRequest] = useState(readConfirmRequest)

  const queryClient = useQueryClient()

  // Every cached query belongs to whoever was signed in. Dropping the cache whenever the account
  // changes is what stops the next person at this browser from briefly seeing the last one's
  // calendar (queries aren't keyed by user, and stay "fresh" for half a minute).
  const signedIn = (t: AuthTokens) => {
    queryClient.clear()
    setTokens(t)
    setAuth(t)
  }

  /** Drops everything this tab holds of the account that was signed in. */
  const forgetAccount = () => {
    stopLocalReminderPoller()
    clearEventClipboard()
    queryClient.clear()
  }

  const signedOut = () => {
    forgetAccount()
    setAuth(null)
  }

  const logout = () => {
    void signOut() // revokes the session server-side; local state goes right away
    signedOut()
  }

  // The listeners below are registered once; the refs keep them calling the latest of these.
  const signedOutRef = useRef(signedOut)
  signedOutRef.current = signedOut
  const forgetAccountRef = useRef(forgetAccount)
  forgetAccountRef.current = forgetAccount
  const tokensRef = useRef(tokens)
  tokensRef.current = tokens

  // If the refresh token has also expired, session.ts clears storage and fires this —
  // drop back to the login screen instead of leaving a dead session.
  useEffect(() => {
    const onExpired = () => signedOutRef.current()
    window.addEventListener('auth-expired', onExpired)
    return () => window.removeEventListener('auth-expired', onExpired)
  }, [])

  // Signing in or out in one tab does the same in the others. Another tab's refresh just swaps
  // the pair in; a different account (a sign-out and someone else's sign-in may arrive as one
  // late event in a background tab) first drops everything cached of the previous one.
  useEffect(
    () =>
      onTokensChangedElsewhere((next) => {
        const change = tokenChange(tokensRef.current, next)
        if (change === 'signedOut') signedOutRef.current()
        else if (change === 'switched') {
          forgetAccountRef.current()
          tokensRef.current = next
          setAuth(next)
        } else if (change === 'refreshed') {
          tokensRef.current = next
          setAuth(next)
        }
      }),
    [],
  )

  // While signed in on a browser that fell back to local notifications, poll for due reminders
  // and show them. Push-mode browsers are served by the backend job and don't poll.
  useEffect(() => {
    if (!tokens || getNotifyMode() !== 'local') {
      stopLocalReminderPoller()
      return
    }
    startLocalReminderPoller()
    return () => stopLocalReminderPoller()
  }, [tokens])

  // The profile's look; undefined while signed out or loading, so the cached one stays.
  const serverAppearance = profile
    ? { theme: profile.theme, accentColor: profile.accentColor, highlightColor: profile.highlightColor }
    : undefined

  if (confirmRequest) {
    return (
      <ThemeProvider>
        <ConfirmEmailScreen
          request={confirmRequest}
          onDone={() => {
            clearResetUrl()
            setConfirmRequest(null)
            void queryClient.invalidateQueries({ queryKey: ['profile'] })
          }}
        />
      </ThemeProvider>
    )
  }

  if (!tokens) {
    return (
      <ThemeProvider>
        <AuthGate onAuthenticated={signedIn} />
      </ThemeProvider>
    )
  }

  if (settingsSection) {
    return (
      <ThemeProvider serverAppearance={serverAppearance}>
      <ClockProvider serverUse24Hour={profile?.use24HourClock ?? null}>
        {/* No `?? null` here: undefined means "profile still loading", which the provider has to
            tell apart from a stored null ("follow my locale") so it doesn't clear the cache. */}
        <WeekStartProvider serverWeekStart={profile?.weekStart}>
          <SettingsPage
            initialSection={settingsSection}
            onBack={() => {
              setSettingsSection(null)
              const url = new URL(window.location.href)
              url.searchParams.delete('settings')
              window.history.replaceState(null, '', url)
            }}
            onLogout={logout}
          />
        </WeekStartProvider>
      </ClockProvider>
      </ThemeProvider>
    )
  }

  if (contactsOpen) {
    return (
      <ThemeProvider serverAppearance={serverAppearance}>
        <ContactsPage onBack={() => openContacts(false)} />
      </ThemeProvider>
    )
  }

  // The header's pieces: their own bar on a phone, the calendar's toolbar on a desktop.
  const brand = (
    <div className="brand">
      <Logo />
      <span className="brand-word">
        24<b>seven</b>
      </span>
    </div>
  )
  const search = <SearchBar onPick={(date) => setFocus((f) => ({ date, n: (f?.n ?? 0) + 1 }))} />
  const profileMenu = (
    <ProfileMenu
      email={profile?.email}
      avatarUrl={profile?.avatarDataUrl}
      pendingAccounts={Number(profile?.pendingAccounts ?? 0)}
      // With accounts waiting, Settings opens where the admin deals with them.
      onOpenSettings={() => setSettingsSection(Number(profile?.pendingAccounts ?? 0) > 0 ? 'users' : 'general')}
      onOpenContacts={() => openContacts(true)}
      onLogout={logout}
    />
  )

  return (
    <ThemeProvider serverAppearance={serverAppearance}>
    <ClockProvider serverUse24Hour={profile?.use24HourClock ?? null}>
    <WeekStartProvider serverWeekStart={profile?.weekStart}>
    <div className={'app' + (isNarrow ? '' : ' is-merged')}>
      {isNarrow && (
        <header className="app-header">
          {brand}
          <div className="header-search">{search}</div>
          <div className="header-actions">
            <LiveDateTime />
            {profileMenu}
          </div>
        </header>
      )}
      <main className="app-main">
        {profile?.email && <BackupReminder userKey={profile.email} />}
        <section className="calendar-shell">
          <CalendarView
            focus={focus}
            toolbarStart={isNarrow ? undefined : brand}
            searchSlot={isNarrow ? undefined : search}
            toolbarEnd={
              isNarrow ? undefined : (
                <span className="cal-topbar-app">
                  <LiveDateTime />
                  {profileMenu}
                </span>
              )
            }
            serverView={profile?.defaultView ?? null}
            visibleCalendarIds={visibleCals}
            onChangeVisible={(ids) => {
              setVisibleCals(ids)
              saveVisibleCalendars(ids)
            }}
            onManage={() => setSettingsSection('calendars')}
            visibleCategoryIds={visibleCats}
            onChangeVisibleCategories={(ids) => {
              setVisibleCats(ids)
              saveVisibleCategories(ids)
            }}
            onManageCategories={() => setSettingsSection('categories')}
            onOpenContacts={() => openContacts(true)}
          />
        </section>
      </main>
    </div>
    </WeekStartProvider>
    </ClockProvider>
    </ThemeProvider>
  )
}

// Live weekday + date + ticking clock, on the right of the header. Kept in its own
// component so the per-second tick re-renders only this span, not the calendar below it.
function LiveDateTime() {
  const hour12 = useHour12()
  const [now, setNow] = useState(() => new Date())
  useEffect(() => {
    const id = setInterval(() => setNow(new Date()), 1000)
    return () => clearInterval(id)
  }, [])

  const date = now.toLocaleDateString(dateLocale(), { weekday: 'long', month: 'short', day: 'numeric' })
  const time = formatTime(now, hour12, true)

  return (
    <span className="eyebrow">
      <span>{date}</span>
      <time className="clock">{time}</time>
    </span>
  )
}

function AuthGate({ onAuthenticated }: { onAuthenticated: (t: AuthTokens) => void }) {
  const { t } = useTranslation()
  // Arriving on a reset link replaces the sign-in form until it's dealt with.
  const [resetRequest, setResetRequest] = useState(readResetRequest)
  const [forgot, setForgot] = useState(false)
  // Signed up, waiting for activation: how it will happen ('email' or 'admin').
  const [pending, setPending] = useState<string | null>(null)
  const { data: authConfig } = useQuery({ queryKey: ['auth-config'], queryFn: getAuthConfig })
  const registrationEnabled = authConfig?.registrationEnabled ?? true
  const [mode, setMode] = useState<Mode>('login')
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [confirm, setConfirm] = useState('')
  // Held back until the field is left (or submit is attempted) so the mismatch warning doesn't
  // sit there accusing you of a typo while you're still typing the second password.
  const [confirmBlurred, setConfirmBlurred] = useState(false)

  const mutation = useMutation({
    mutationFn: async (): Promise<AuthTokens | { activation: string }> => {
      const body = { email, password }
      if (mode === 'login') {
        const { data, error } = await api.POST('/api/auth/login', { body })
        if (error || !data) {
          throw new SignInError(
            extractError(error) ?? t('common.somethingWentWrong'),
            !!(error as { activationRequired?: unknown } | undefined)?.activationRequired,
          )
        }
        return data
      }
      const { data, error, response } = await api.POST('/api/auth/register', { body })
      if (error || !data) {
        throw new SignInError(extractError(error) ?? t('common.somethingWentWrong'))
      }
      // 202: the account exists but waits for activation; only the server's first account signs in at once.
      if (response.status === 202) return { activation: (data as { activation?: string }).activation ?? 'admin' }
      return data as AuthTokens
    },
    onSuccess: (data) => {
      if ('activation' in data) setPending(data.activation)
      else onAuthenticated(data)
    },
  })
  const activationRequired = mutation.error instanceof SignInError && mutation.error.activationRequired

  // An instance with sign-up closed shouldn't offer a tab that can only fail.
  const isLogin = mode === 'login' || !registrationEnabled
  const mismatch = !isLogin && confirm.length > 0 && confirm !== password
  const showMismatch = mismatch && confirmBlurred

  if (resetRequest) {
    return (
      <ResetPasswordForm
        request={resetRequest}
        onDone={() => {
          clearResetUrl()
          setResetRequest(null)
        }}
      />
    )
  }

  if (forgot) {
    return <ForgotPasswordForm onBack={() => setForgot(false)} />
  }

  if (pending) {
    return (
      <ActivationPending
        email={email}
        byEmail={pending === 'email'}
        onBack={() => {
          setPending(null)
          setMode('login')
          setPassword('')
          setConfirm('')
          mutation.reset()
        }}
      />
    )
  }

  // Switching tabs starts a clean form: a half-typed confirmation (and any stale error) has
  // nothing to do with the mode you just moved to.
  const switchTo = (next: Mode) => {
    setMode(next)
    setConfirm('')
    setConfirmBlurred(false)
    mutation.reset()
  }

  return (
    <div className="auth">
      <form
        className="auth-card"
        onSubmit={(e) => {
          e.preventDefault()
          if (mismatch) {
            setConfirmBlurred(true) // surface the reason nothing happened
            return
          }
          mutation.mutate()
        }}
      >
        <div className="auth-head">
          <Logo />
          <span className="eyebrow">{t('auth.tagline')}</span>
          <h1 className="auth-title">{isLogin ? t('auth.welcomeBack') : t('auth.createYourAccount')}</h1>
        </div>

        {registrationEnabled && (
          <div className="segmented" role="tablist">
            <button type="button" role="tab" aria-selected={isLogin} className={isLogin ? 'active' : ''} onClick={() => switchTo('login')}>
              {t('auth.logInTab')}
            </button>
            <button type="button" role="tab" aria-selected={!isLogin} className={!isLogin ? 'active' : ''} onClick={() => switchTo('register')}>
              {t('auth.registerTab')}
            </button>
          </div>
        )}

        <div className="form">
          <div className="field">
            <label htmlFor="email">{t('auth.email')}</label>
            <input
              id="email"
              type="email"
              autoComplete="email"
              placeholder={t('auth.emailPlaceholder')}
              value={email}
              required
              onChange={(e) => setEmail(e.target.value)}
            />
          </div>
          <div className="field">
            <label htmlFor="password">{t('auth.password')}</label>
            <input
              id="password"
              type="password"
              autoComplete={isLogin ? 'current-password' : 'new-password'}
              placeholder={isLogin ? t('auth.passwordPlaceholder') : t('auth.newPasswordPlaceholder')}
              value={password}
              required
              minLength={8}
              onChange={(e) => setPassword(e.target.value)}
            />
          </div>

          {/* Typed twice when registering: a typo in a password you can't see would otherwise
              lock you out of the account you just made. Login has nothing to confirm. */}
          {!isLogin && (
            <div className="field">
              <label htmlFor="password-confirm">{t('auth.confirmPassword')}</label>
              <input
                id="password-confirm"
                type="password"
                autoComplete="new-password"
                placeholder={t('auth.confirmPasswordPlaceholder')}
                value={confirm}
                required
                aria-invalid={showMismatch}
                aria-describedby={showMismatch ? 'password-confirm-error' : undefined}
                onChange={(e) => setConfirm(e.target.value)}
                onBlur={() => setConfirmBlurred(true)}
              />
              {showMismatch && (
                <p id="password-confirm-error" className="field-error" role="alert">
                  {t('auth.passwordMismatch')}
                </p>
              )}
            </div>
          )}

          {mutation.isError && <p className="error">{(mutation.error as Error).message}</p>}
          {activationRequired && authConfig?.emailConfirmationAvailable && <ResendActivationButton email={email} />}

          <button className="btn-primary" type="submit" disabled={mutation.isPending}>
            {mutation.isPending ? (isLogin ? t('auth.signingIn') : t('auth.creatingAccount')) : isLogin ? t('auth.signIn') : t('auth.createAccount')}
          </button>

          {isLogin && (
            <button type="button" className="link-button" onClick={() => setForgot(true)}>
              {t('auth.forgotPassword')}
            </button>
          )}
        </div>

        <p className="auth-foot">{t('auth.footer')}</p>
        <LanguagePicker compact />
      </form>
    </div>
  )
}

/** A failed sign-in; `activationRequired`: the password was right, the account just isn't active yet. */
class SignInError extends Error {
  readonly activationRequired: boolean

  constructor(message: string, activationRequired = false) {
    super(message)
    this.activationRequired = activationRequired
  }
}

/** Mails the activation link again; one click, then it says it went. */
function ResendActivationButton({ email }: { email: string }) {
  const { t } = useTranslation()
  const resend = useMutation({ mutationFn: () => resendActivation(email) })
  return (
    <>
      <button type="button" className="link-button" onClick={() => resend.mutate()} disabled={resend.isPending || resend.isSuccess}>
        {resend.isSuccess ? t('activation.resent') : resend.isPending ? t('common.sending') : t('activation.resend')}
      </button>
      {resend.isError && <p className="error">{(resend.error as Error).message}</p>}
    </>
  )
}

/** After signing up: the account exists, and this is how it gets activated. */
function ActivationPending({ email, byEmail, onBack }: { email: string; byEmail: boolean; onBack: () => void }) {
  const { t } = useTranslation()
  return (
    <div className="auth">
      <div className="auth-card">
        <div className="auth-head">
          <Logo />
          <h1 className="auth-title">{byEmail ? t('activation.checkEmailTitle') : t('activation.almostThereTitle')}</h1>
        </div>
        <div className="form">
          {byEmail ? (
            <p>
              <Trans i18nKey="activation.linkSent" values={{ email: email }} components={{ b: <b /> }} />
            </p>
          ) : (
            <p>
              <Trans i18nKey="activation.waitingForAdmin" values={{ email: email }} components={{ b: <b /> }} />
            </p>
          )}
          {byEmail && <ResendActivationButton email={email} />}
          <button className="btn-primary" type="button" onClick={onBack}>
            {t('auth.backToSignIn')}
          </button>
        </div>
      </div>
    </div>
  )
}

/** Activates the account from the mailed link, once, and says how it went. */
function ConfirmEmailScreen({ request, onDone }: { request: { email: string; token: string }; onDone: () => void }) {
  const { t } = useTranslation()
  const mutation = useMutation({ mutationFn: () => confirmEmail(request.email, request.token) })
  const { mutate } = mutation
  useEffect(() => {
    mutate()
  }, [mutate])

  return (
    <div className="auth">
      <div className="auth-card">
        <div className="auth-head">
          <Logo />
          <h1 className="auth-title">
            {mutation.isSuccess ? t('activation.activatedTitle') : mutation.isError ? t('activation.expiredTitle') : t('activation.activating')}
          </h1>
        </div>
        <div className="form">
          {mutation.isSuccess && (
            <p>
              <Trans i18nKey="activation.activated" values={{ email: request.email }} components={{ b: <b /> }} />
            </p>
          )}
          {mutation.isError && <p className="error">{(mutation.error as Error).message}</p>}
          <button className="btn-primary" type="button" onClick={onDone} disabled={mutation.isPending}>
            {t('common.continue')}
          </button>
        </div>
      </div>
    </div>
  )
}

/** Asks for a reset link. Always reports success — whether that address has an account here
 *  is not something an unauthenticated screen should reveal. */
function ForgotPasswordForm({ onBack }: { onBack: () => void }) {
  const { t } = useTranslation()
  const [email, setEmail] = useState('')
  const mutation = useMutation({ mutationFn: () => requestPasswordReset(email) })

  return (
    <div className="auth">
      <form
        className="auth-card"
        onSubmit={(e) => {
          e.preventDefault()
          mutation.mutate()
        }}
      >
        <div className="auth-head">
          <Logo />
          <span className="eyebrow">{t('recovery.eyebrow')}</span>
          <h1 className="auth-title">{t('recovery.requestTitle')}</h1>
        </div>

        {mutation.isSuccess ? (
          <div className="form">
            <p className="auth-note">
              <Trans i18nKey="recovery.linkSent" values={{ email: email }} components={{ b: <strong /> }} />
            </p>
            <p className="field-hint">
              {t('recovery.noEmailHint')}
            </p>
            <button type="button" className="btn-primary" onClick={onBack}>
              {t('auth.backToSignIn')}
            </button>
          </div>
        ) : (
          <div className="form">
            <div className="field">
              <label htmlFor="forgot-email">{t('auth.email')}</label>
              {/* eslint-disable-next-line jsx-a11y/no-autofocus */}
              <input
                id="forgot-email"
                type="email"
                autoComplete="email"
                placeholder={t('auth.emailPlaceholder')}
                value={email}
                required
                autoFocus
                onChange={(e) => setEmail(e.target.value)}
              />
            </div>

            {mutation.isError && <p className="error">{(mutation.error as Error).message}</p>}

            <button className="btn-primary" type="submit" disabled={mutation.isPending}>
              {mutation.isPending ? t('common.sending') : t('recovery.sendLink')}
            </button>
            <button type="button" className="link-button" onClick={onBack}>
              {t('auth.backToSignIn')}
            </button>
          </div>
        )}
      </form>
    </div>
  )
}

/** Sets a new password from an emailed link. */
function ResetPasswordForm({
  request,
  onDone,
}: {
  request: { email: string; token: string }
  onDone: () => void
}) {
  const { t } = useTranslation()
  const [password, setPassword] = useState('')
  const [confirm, setConfirm] = useState('')
  const [confirmBlurred, setConfirmBlurred] = useState(false)
  const mismatch = confirm.length > 0 && confirm !== password
  const showMismatch = mismatch && confirmBlurred

  const mutation = useMutation({
    mutationFn: () => resetPassword(request.email, request.token, password),
  })

  return (
    <div className="auth">
      <form
        className="auth-card"
        onSubmit={(e) => {
          e.preventDefault()
          if (mismatch) {
            setConfirmBlurred(true)
            return
          }
          mutation.mutate()
        }}
      >
        <div className="auth-head">
          <Logo />
          <span className="eyebrow">{t('recovery.eyebrow')}</span>
          <h1 className="auth-title">{t('recovery.chooseTitle')}</h1>
        </div>

        {mutation.isSuccess ? (
          <div className="form">
            <p className="auth-note">
              {t('recovery.changed')}
            </p>
            <button type="button" className="btn-primary" onClick={onDone}>
              {t('recovery.goToSignIn')}
            </button>
          </div>
        ) : (
          <div className="form">
            <p className="auth-note">
              <Trans i18nKey="recovery.settingFor" values={{ email: request.email }} components={{ b: <strong /> }} />
            </p>
            <div className="field">
              <label htmlFor="reset-password">{t('recovery.newPassword')}</label>
              {/* eslint-disable-next-line jsx-a11y/no-autofocus */}
              <input
                id="reset-password"
                type="password"
                autoComplete="new-password"
                placeholder={t('auth.newPasswordPlaceholder')}
                value={password}
                required
                minLength={8}
                autoFocus
                onChange={(e) => setPassword(e.target.value)}
              />
            </div>
            <div className="field">
              <label htmlFor="reset-confirm">{t('auth.confirmPassword')}</label>
              <input
                id="reset-confirm"
                type="password"
                autoComplete="new-password"
                placeholder={t('auth.confirmPasswordPlaceholder')}
                value={confirm}
                required
                aria-invalid={showMismatch}
                aria-describedby={showMismatch ? 'reset-confirm-error' : undefined}
                onChange={(e) => setConfirm(e.target.value)}
                onBlur={() => setConfirmBlurred(true)}
              />
              {showMismatch && (
                <p id="reset-confirm-error" className="field-error" role="alert">
                  {t('auth.passwordMismatch')}
                </p>
              )}
            </div>

            {mutation.isError && <p className="error">{(mutation.error as Error).message}</p>}

            <button className="btn-primary" type="submit" disabled={mutation.isPending}>
              {mutation.isPending ? t('common.saving') : t('recovery.setPassword')}
            </button>
            <button type="button" className="link-button" onClick={onDone}>
              {t('common.cancel')}
            </button>
          </div>
        )}
      </form>
    </div>
  )
}

function extractError(error: unknown): string | undefined {
  if (error && typeof error === 'object' && 'errors' in error) {
    const errors = (error as { errors?: unknown }).errors
    if (Array.isArray(errors) && errors.length > 0) return String(errors[0])
  }
  return undefined
}
