import { startI18n } from '.'

// Vitest: every test sees the English texts, as the app does before a language is picked.
await startI18n()
