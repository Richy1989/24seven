import type en from './locales/en.json'

// t('…') is checked against the English texts: an unknown key fails the build.
declare module 'i18next' {
  interface CustomTypeOptions {
    defaultNS: 'translation'
    resources: { translation: typeof en }
  }
}
