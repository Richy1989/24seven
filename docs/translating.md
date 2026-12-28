# Translating 24seven

The web app's texts are being moved into language files, one screen at a time. Texts that haven't been moved yet are always in English. The Android app and the server's emails will follow ([#22](https://github.com/Richy1989/24seven/issues/22)).

## Add or improve a language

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

## Use a text in the code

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
