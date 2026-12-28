# Translating 24seven

The web app, the Android app and the server (emails, notifications, error messages) each have their own language files.

## The web app

The files are in [`web/src/i18n/locales`](../web/src/i18n/locales), one per language. `en.json` is the original.

1. Copy `en.json` to `<code>.json`, using the language's code (`fr`, `pt-BR`, `zh-Hans`), and translate the values. Leave out what you don't know: missing texts show in English.
2. Add the language to [`web/src/i18n/languages.ts`](../web/src/i18n/languages.ts), with its name in the language itself and `complete: false`. If you like, draw its flag in [`Flag.tsx`](../web/src/components/Flag.tsx); without one it gets a globe.
3. Run `npm test` in `web/`. It tells you about unknown keys and lost placeholders.
4. Start the app ([how](development.md)) and pick your language in **Settings → General → Language**, in the profile menu or on the sign-in screen.

Set `complete: true` once every text is translated. The app then uses the language for everyone whose browser asks for it, and the tests make sure no text is missing. Until then, only people who pick it see it.

In the texts:

- Keep `{{names}}` in double braces and tags like `<b>…</b>` as they are. You can move them to where they fit in the sentence.
- Keys ending in `_one` and `_other` are singular and plural. Use the endings your language needs: `_zero`, `_one`, `_two`, `_few`, `_many`, `_other`.
- Names of days and months come from the browser and need no translation.
- German uses the informal "du".

### Use a text in the code

Add it to `en.json`, then:

```tsx
const { t } = useTranslation()
t('auth.signIn')
t('tasks.open', { count })                  // tasks.open_one, tasks.open_other
<Trans i18nKey="activation.activated" values={{ email }} components={{ b: <b /> }} />
```

- Write whole sentences with placeholders. Don't join pieces: word order differs between languages.
- Outside a component, use `i18next.t(…)` when the text is needed, not when the file is loaded.
- Format dates and numbers with `dateLocale()` from `web/src/i18n`, never with `undefined`.

## The Android app

The files are in [`android/app/src/main/res`](../android/app/src/main/res): `values/strings.xml` is the English original, `values-de/strings.xml` the German one.

1. Copy `values/strings.xml` to `values-<code>/strings.xml` (`values-fr`, `values-pt-rBR`) and translate the texts. Leave out `app_name` and what you don't know: missing texts show in English.
2. Run `./gradlew testFossDebugUnitTest --tests '*TranslationsTest'` in `android/`. It tells you about unknown names and lost placeholders.
3. Once every text is translated, add the language to `complete` in [`TranslationsTest.kt`](../android/app/src/test/java/org/hyperstarit/twentyfourseven/TranslationsTest.kt), so none goes missing later.

The language appears in **Settings → Appearance** by itself, and phones set to it use it right away.

In the texts:

- Keep placeholders such as `%1$s` and `%2$d`. You can move them to where they fit in the sentence.
- Write an apostrophe as `\'` and a double quote as `\"`.
- `<plurals>` need the quantities your language has: `one`, `few`, `many`, `other`.
- `date_short_day` is a date pattern, not a text: `EEE d MMM` is "Mon 5 Dec".

In the code, use `str(R.string.name)` or `plural(R.plurals.name, count)`. Both work outside the UI too.

## The server

The files are in [`core/calendarITCore/CalendarIT.Application/Locales`](../core/calendarITCore/CalendarIT.Application/Locales), one per language. `en.json` is the original.

1. Copy `en.json` to `<code>.json`, with the same code as in the web app, and translate the values. Leave out what you don't know: missing texts show in English.
2. Run `dotnet test --filter "FullyQualifiedName~TextsTests"` in `core/calendarITCore/`. It tells you about unknown keys and lost placeholders.
3. Once every text is translated, add the language to `Finished` in [`TextsTests.cs`](../core/calendarITCore/CalendarIT.Tests/TextsTests.cs), so none goes missing later.

The server uses the language by itself: it answers in the one the app is shown in, and writes emails and notifications in the one the account last signed in with or picked.

In the texts:

- Keep `{{names}}` and, in the `validation` texts, `{0}` and `{1}`.
- `\n` is a line break. Emails are plain text: keep their lines under 80 characters.
- `reminder.dateFormat` is a [date pattern](https://learn.microsoft.com/dotnet/standard/base-types/custom-date-and-time-format-strings), not a text: `dddd, d MMMM yyyy` is "Tuesday, 1 September 2026".

In the code, use `Texts.Get("quota.events", ("count", 20000))`. Work that isn't done for a request needs the account's language around it: `using var language = Texts.In(user.Language);`. Logs, operator commands and errors only an app developer can cause stay English and are written in the code.
