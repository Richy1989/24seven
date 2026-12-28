# Developing 24seven

The web client uses React and Vite, the server ASP.NET Core, and the Android app Kotlin, Jetpack Compose and Room. For the design decisions, see the [architecture notes](../ARCHITECTURE.md).

## Web and server

You need the **.NET 10 SDK**, **Node.js 22.12+** and npm. From the repository root, start the API and web dev server together, then load the demo data from a second terminal.

| | Linux (Bash) | Windows (PowerShell 7) |
| --- | --- | --- |
| Start the app | `./deploy/dev.sh` | `./deploy/dev.ps1` |
| Load demo calendars and tasks | `./deploy/seed.sh` | `./deploy/seed.ps1` |

Open <http://localhost:5173> and sign in with the local demo account `test@test.com` / `Test1234#1234`.

The API listens on port `5299`. To regenerate the TypeScript API client, run `npm run gen:api` from `web/` with the API running.

## Android app

Install JDK 21 and Android SDK Platform 37.2. Connect a phone with USB debugging enabled or start an emulator, then run:

```bash
cd android
./gradlew :app:installFossDebug
```

On the emulator, enter `http://10.0.2.2:5299` as the server address to reach the local API.

## Tests

| | Run from | Command |
| --- | --- | --- |
| Server | `core/calendarITCore/` | `dotnet test` (on PostgreSQL with `TEST_POSTGRES_CONNECTION` set, else SQLite) |
| Web | `web/` | `npm test` |
| Web, in a browser | `web/` | `npm run test:e2e` (against a Release build of the server) |
| Android | `android/` | `./gradlew testFossDebugUnitTest` |
| Upgrade from an earlier release | repository root | `./deploy/test-upgrade.sh <image>` |
