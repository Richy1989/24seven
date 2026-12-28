# Translating 24seven

The web app and the Android app each have their own language files. Texts that come from the server, such as emails and some error messages, are still in English ([#22](https://github.com/Richy1989/24seven/issues/22)).

## The web app

The files are in [`web/src/i18n/locales`](../web/src/i18n/locales), one per language. `en.json` is the original.

1. Copy `en.json` to `<code>.json`, using the language's code (`fr`, `pt-BR`, `zh-Hans`), and translate the values. Leave out what you don't know: missing texts show in English.
2. Add the language to [`web/src/i18n/languages.ts`](../web/src/i18n/languages.ts), with its name in the language itself and `complete: false`.
3. Run `npm test` in `web/`. It tells you about unknown keys and lost placeholders.
4. Start the app ([how](development.md)) and pick your language in **Settings → General → Display**.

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
