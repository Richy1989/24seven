# Self-hosting 24seven

[Install](#install) · [Settings](#settings) · [Accounts and sign-up](#accounts-and-sign-up) · [Password recovery](#password-recovery) · [Reverse proxy](#reverse-proxy) · [Backup](#backup) · [Updating](#updating)

## Install

You need Docker Compose and a reverse proxy that serves HTTPS.

Whichever way you install, **register your own account straight away**: the first account is active at once and becomes the admin who activates everyone after it.

### Published image

[`richy1989/24seven`](https://hub.docker.com/r/richy1989/24seven) runs everything in one container: nginx on port 80, SQLite and all other state under `/data`.

1. Download [`docker-compose.image.yml`](../docker-compose.image.yml).
2. Put a `.env` next to it with at least `PUBLIC_BASE_URL=https://calendar.example.com`. The signing key is generated on first start.
3. Run `docker compose -f docker-compose.image.yml up -d`.
4. Point your reverse proxy at `http://127.0.0.1:8080` and open your HTTPS address.

### From source, with PostgreSQL

The [Compose file](../docker-compose.yml) in the repository builds the web app and API together and starts PostgreSQL.

1. Copy `.env.example` to `.env`. Generate a `POSTGRES_PASSWORD` with `openssl rand -hex 24` and a `JWT_SIGNING_KEY` with `openssl rand -base64 48`; Compose refuses to start without both. Set `PUBLIC_BASE_URL` to your public HTTPS address.
2. Run `docker compose up -d --build` from the repository root.
3. Attach your reverse proxy to the `calendarit-edge` Docker network and forward requests to `http://app:8080`. For a proxy running on the host, the Compose file also shows a loopback port mapping.
4. Open your HTTPS address.

### Unraid

Use the [standard template](../deploy/calendarit.unraid.xml) or the one [with Traefik labels](../deploy/calendarit-traefik.unraid.xml).

### Try it locally

One container with SQLite, no proxy. From the repository root:

```bash
(umask 077 && echo "JWT_SIGNING_KEY=$(openssl rand -base64 48)" > secrets/24seven-local.env)
docker build -t 24seven-local .
docker run -d --name 24seven-local --env-file secrets/24seven-local.env \
  -e APPDATA_PATH=/appdata -v 24seven-data:/appdata \
  -p 127.0.0.1:8080:8080 24seven-local
```

Open <http://localhost:8080>. Set the signing key only once, and keep that file and the volume when you recreate the container.

## Settings

Server settings are environment variables, set in `.env`. [`.env.example`](../.env.example) explains every one of them, including database selection, mail host policy, limits, log levels, container user IDs and Web Push keys.

Each user sets up the rest in the web app:

| | |
| --- | --- |
| **Calendars and colors** | Create calendars and assign category colors in **Settings**. Recoloring a category updates all its appointments. |
| **Email** | In **Settings → Email**, connect SMTP for outgoing invitations and reminders, and IMAP for incoming invitations and replies. **Outgoing mail** shows queued messages and delivery errors. |
| **Browser notifications** | Choose **Browser** for a reminder and allow notifications. This needs HTTPS or localhost. The server keeps its generated keys in `APPDATA_PATH`. |

### Operator commands

Some tasks have a command that runs inside the container:

```bash
# Published image
docker compose -f docker-compose.image.yml exec -u 1654 app dotnet /app/calendarITCore.dll <command>
# From source
docker compose exec -u 1654 app dotnet /app/calendarITCore.dll <command>
```

Use your `PUID` instead of `1654` if you set one.

| Command | What it does |
| --- | --- |
| `activate-account <email>` | Activates an account that is waiting |
| `make-admin <email>` | Makes an account an admin |
| `reset-password-link <email>` | Prints a password-reset link |

## Accounts and sign-up

Anyone who can reach the server can register until you set `DISABLE_REGISTRATION=true` and run `docker compose up -d` again (with `-f docker-compose.image.yml` for the published image).

Every account after the first has to be activated before it can sign in on the web, in the app or over CalDAV:

- **By email.** With a server mail account (`SMTP_HOST`, `SMTP_PORT`, `SMTP_USERNAME`, `SMTP_PASSWORD`, `SMTP_FROM`) and `PUBLIC_BASE_URL`, new users get an activation link.
- **By the admin.** **Settings → Users** lists who is waiting. A badge on the profile picture shows how many, and the admin gets an email at most every 15 minutes, through the server's mail account or else their own connected one.
- **By command.** `activate-account`, as above.

In **Settings → Users** the admin can also disable an account (signed out everywhere, data kept), delete it, make it an admin, or create a password-reset link to hand over.

While sign-up is open, users' mail servers must be on the public internet (`MAIL_HOST_POLICY`). Every account has storage limits (`QUOTA_*`) and a request budget (`API_RATE_LIMIT_PER_MINUTE`, default 1200 a minute).

When you update from a version without activation, existing accounts stay active and the oldest becomes the admin.

## Password recovery

Set `PUBLIC_BASE_URL` so that **Forgot your password?** can create a single-use link, valid for two hours. The server sends it through its own mail account (`SMTP_*`) when one is set, else through the user's connected mail account.

Reset links are never written to the log. If no mail account is available, the log only says so (`password-reset:no-mail`). Run `reset-password-link <email>` (see [operator commands](#operator-commands)) and hand the link over privately; it is printed to that terminal only.

## Reverse proxy

Set `FORWARDED_PROXY_HOPS` to the number of proxies in front of the API:

- `1` for a single proxy in front of the app built from source
- `2` for a single proxy in front of the published image, which has nginx inside

If anything but your proxy can reach the app's port, also set `FORWARDED_TRUSTED_NETWORKS` (e.g. `172.16.0.0/12`). Over HTTPS the app sends HSTS itself.

## Backup

**Your own account.** **Settings → General → Backup** downloads one `.zip` with all calendars (guests, reminders, tasks), subscriptions, categories and contacts, as ordinary `.ics` and `.vcf` files. Restoring adds what is missing and changes nothing else.

**The whole server.** Back up the data folder (`/data` in the published image, the `appdata` volume with Compose) and, with PostgreSQL, the database:

| | Back up | Restore |
| --- | --- | --- |
| Published image (SQLite) | Stop the container, copy `/data`, start it again. | Stop the container, put the copy back, start it. |
| From source (PostgreSQL) | `docker compose exec -T db pg_dump -U calendarit -Fc calendarit > calendarit.dump`, and copy the `appdata` volume. | With the app stopped: `docker compose exec -T db pg_restore -U calendarit -d calendarit --clean --if-exists < calendarit.dump`, and put `appdata` back. |

Keep the backup as safe as the server. The data folder holds the keys (`dataprotection-keys/`) that decrypt the mailbox passwords in the database, so whoever has both can read those passwords. Keep your `.env` (`JWT_SIGNING_KEY`, `POSTGRES_PASSWORD`) with it.

## Updating

The database is upgraded at the first start of a new version.

- **SQLite** is copied first, next to the original as `calendarit.db.before-upgrade-<date>` (the last two are kept). To go back to the previous version, stop the server and put that copy in place of `calendarit.db`.
- **PostgreSQL**: take a dump before you update.

### Database password

Earlier Compose files fell back to `changeme` when `POSTGRES_PASSWORD` was unset; now Compose stops with `set POSTGRES_PASSWORD in .env`. Postgres reads that variable only when it initializes an empty volume, so a new value in `.env` does not change the password of an existing database, and the app would fail to log in.

Either put the password the volume was created with (`changeme` if you never set one) into `.env`, or change it:

1. Start the stack with the old value.
2. Run `docker compose exec db psql -U calendarit -d calendarit -c "ALTER USER calendarit PASSWORD 'new-value'"`.
3. Put the new value in `.env` and run `docker compose up -d`.
