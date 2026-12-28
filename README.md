<p align="center">
  <img src="docs/icon/corner-store.svg" width="88" height="88" alt="" />
</p>

<h1 align="center">24seven</h1>

<p align="center"><strong>A self-hosted calendar for the web and Android.</strong><br />
Appointments, tasks and contacts on your own server, and on your phone even when it's offline.</p>

<p align="center">
  <a href="https://f-droid.org/packages/org.hyperstarit.twentyfourseven/"><img src="https://f-droid.org/badge/get-it-on.svg" alt="Get it on F-Droid" height="80" /></a>
</p>

<p align="center">
  <a href="https://github.com/Richy1989/24seven/releases/latest">Download the APK</a> &nbsp;·&nbsp;
  <a href="#host-your-own">Host your own</a> &nbsp;·&nbsp;
  <a href="docs/self-hosting.md">Server guide</a>
</p>

<picture>
  <source media="(max-width: 600px)" srcset="docs/readme-cover-compact.webp" />
  <img src="docs/readme-cover.webp" width="100%" alt="The same calendar on two screens. The browser shows November in Corner Store, and the Android agenda shows Wednesday’s team standup in Daylight." />
</picture>

## What it does

- **Appointments** that repeat the way you need, with changes to one occurrence, all following ones or the whole series.
- **Tasks** with subtasks, due dates and priorities, next to your appointments.
- **Reminders** in the browser, on your phone or by email.
- **Invitations** by email: invite guests, see their replies and answer the ones you get.
- **Contacts** with pictures, and `.vcf` import and export.
- **Sync** with other apps over CalDAV and CardDAV, such as DAVx⁵, iOS and Thunderbird.
- **Your data stays yours**: `.ics` import and export, calendar subscriptions, and a backup of your account in one file.

<table>
  <tr>
    <td width="50%" valign="top"><a href="docs/screenshots/web-week-daylight.png"><img src="docs/screenshots/web-week-daylight.png" alt="Daylight week view with DevConf spanning three days above timed appointments" /></a></td>
    <td width="50%" valign="top"><a href="docs/screenshots/web-agenda-midnight.png"><img src="docs/screenshots/web-agenda-midnight.png" alt="Midnight agenda beside a task panel with overdue items and a release checklist" /></a></td>
  </tr>
</table>

## Android app

The app keeps your calendar on the phone. Change something on the train, and it syncs when you're back online. It has a month widget, can show your appointments in the phone's own calendar, and contains no Google libraries.

<table>
  <tr>
    <td width="33%" valign="top"><a href="docs/screenshots/android-month-corner-store.png"><img src="docs/screenshots/android-month-corner-store.png" alt="Android month calendar in Corner Store with work and personal appointments" /></a></td>
    <td width="33%" valign="top"><a href="docs/screenshots/android-agenda-daylight.png"><img src="docs/screenshots/android-agenda-daylight.png" alt="Android agenda in Daylight, showing event times, locations and calendars" /></a></td>
    <td width="33%" valign="top"><a href="docs/screenshots/android-tasks-graphite.png"><img src="docs/screenshots/android-tasks-graphite.png" alt="Android tasks in Graphite with two subtasks under the release checklist" /></a></td>
  </tr>
</table>

1. Install it from [F-Droid](https://f-droid.org/packages/org.hyperstarit.twentyfourseven/) or [download the APK](https://github.com/Richy1989/24seven/releases/latest). It needs Android 14 or newer.
2. Sign in to your **24seven server**, or choose **CalDAV server** to use it with Nextcloud, Radicale, Baïkal, iCloud (with an app-specific password) or another CalDAV server.
3. Optional: for instant updates from a 24seven server, connect a UnifiedPush app such as ntfy under **Settings → Instant updates**. Without it, the app syncs every 15 minutes.

## Host your own

You need Docker Compose and a reverse proxy that serves HTTPS.

Save this as `docker-compose.yml`, with your own address:

```yaml
services:
  app:
    image: richy1989/24seven:latest
    restart: unless-stopped
    ports:
      - "127.0.0.1:8080:80"
    volumes:
      - data:/data
    environment:
      PUBLIC_BASE_URL: https://calendar.example.com

volumes:
  data:
```

Then start it with `docker compose up -d`.

Point your proxy at `http://127.0.0.1:8080`, open your address and register straight away: **the first account becomes the admin**.

[`docker-compose.image.yml`](docker-compose.image.yml) is the same setup with more options, such as server email and closing sign-up. The [server guide](docs/self-hosting.md) covers PostgreSQL, Unraid, sign-up, email, backups and updates.

## Development

[Run it locally with demo data](docs/development.md) · [Architecture notes](ARCHITECTURE.md) · [Report a problem](https://github.com/Richy1989/24seven/issues)

## License

24seven is free under the [MIT license](LICENSE). If it makes your week easier, you can [buy Richy a coffee](https://buymeacoffee.com/spaceelephant).
