#!/usr/bin/env bash
# Does this version take over a database the previous one made, with everything in it?
#
# Starts the previous release (a Docker image), fills it through its API, stops it, starts this
# checkout's build on the same data, and compares: every event, task, contact and CalDAV resource
# must be there, unchanged, and the account must still be able to sign in. CI runs it for both
# databases; it is the check behind "existing databases must keep working on update".
#
# Needs docker, curl, jq and a Release build of the server (dotnet build -c Release).
#
# Usage: ./deploy/test-upgrade.sh <previous image> [sqlite|postgres]
set -euo pipefail

old_image="${1:?usage: test-upgrade.sh <previous image> [sqlite|postgres]}"
database="${2:-sqlite}"
repo="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
name="upgrade-test-$$"
port=$((20000 + RANDOM % 20000))
base="http://127.0.0.1:$port"
export JWT_SIGNING_KEY='upgrade-test-key-0123456789-0123456789'
new_pid=

cleanup() {
    [ -n "$new_pid" ] && kill "$new_pid" 2>/dev/null || true
    docker rm -f "$name" "$name-db" >/dev/null 2>&1 || true
    docker network rm "$name" >/dev/null 2>&1 || true
    rm -rf "$work"
}
trap cleanup EXIT

fail() { echo "FAILED: $*" >&2; exit 1; }

wait_ready() {
    for _ in $(seq 60); do
        curl -fsS "$base/ready" >/dev/null 2>&1 && return
        sleep 1
    done
    [ -f "$work/new.log" ] && tail -n 40 "$work/new.log" >&2 || docker logs "$name" >&2
    fail "$1 didn't start"
}

api() { # method path [json]
    curl -fsS -X "$1" "$base$2" -H "Authorization: Bearer $token" ${3:+-H 'Content-Type: application/json' -d "$3"}
}

login() {
    token=$(curl -fsS -X POST "$base/api/auth/login" -H 'Content-Type: application/json' \
        -d '{"email":"upgrade@example.com","password":"Upgrade1#test"}' | jq -r .accessToken)
}

# Everything the account holds, in an order and form that doesn't depend on the version.
# (New fields may appear; the ones the previous version had must read the same.)
snapshot() {
    local year; year=$(date +%Y)
    api GET "/api/events?from=$year-01-01T00:00:00Z&to=$((year + 1))-01-31T00:00:00Z" \
        | jq -S '[.[] | {id, title, description, location, start, end, allDay, recurrence, timeZone, calendarId, categoryId, reminders, attendees, seriesMasterId}] | sort_by(.start, .id)'
    api GET "/api/tasks?includeDone=true" | jq -S '[.[] | {id, title, due, status, priority, parentId, calendarId}] | sort_by(.id)'
    api GET /api/calendars | jq -S '[.[] | {id, name, eventCount, defaultCategoryId}]'
    # (Releases before 0.5.7 have no contacts to compare.)
    [ -z "$has_contacts" ] || api GET /api/contacts | jq -S '[.[] | {id, fullName, email}] | sort_by(.id)'
    local calendar
    for calendar in $(api GET /api/calendars | jq -r '.[].id' | tr -d -); do
        # A client that synced with the previous version must find the same resources, unchanged.
        curl -fsS -u 'upgrade@example.com:Upgrade1#test' -X PROPFIND -H 'Depth: 1' "$base/dav/calendars/$calendar/" \
            -H 'Content-Type: application/xml' -d '<d:propfind xmlns:d="DAV:"><d:prop><d:getetag/></d:prop></d:propfind>' \
            | sed 's|</d:response>|\n|g' | sed -nE 's|.*<d:href>([^<]*\.ics)</d:href>.*<d:getetag>([^<]*)</d:getetag>.*|\1 \2|p' | sort
    done
}

docker network create "$name" >/dev/null
db_env=(-e DATABASE_PROVIDER=Sqlite)
if [ "$database" = postgres ]; then
    db_port=$((port + 1))
    docker run -d --name "$name-db" --network "$name" -p "127.0.0.1:$db_port:5432" -e POSTGRES_PASSWORD=pg postgres:17-alpine >/dev/null
    for _ in $(seq 60); do docker exec "$name-db" pg_isready -h 127.0.0.1 -U postgres >/dev/null 2>&1 && break; sleep 1; done
    db_env=(-e DATABASE_PROVIDER=Postgres -e "POSTGRES_CONNECTION=Host=$name-db;Database=calendarit;Username=postgres;Password=pg")
    docker exec "$name-db" createdb -U postgres calendarit
fi

echo "==> previous version: $old_image on $database"
mkdir "$work/data"
docker run -d --name "$name" --network "$name" -p "127.0.0.1:$port:80" -v "$work/data:/data" \
    -e "PUID=$(id -u)" -e "PGID=$(id -g)" -e JWT_SIGNING_KEY -e API_RATE_LIMIT_PER_MINUTE=0 -e AUTH_RATE_LIMIT_PER_MINUTE=1000 \
    "${db_env[@]}" "$old_image" >/dev/null
wait_ready "the previous version"
"$repo/deploy/seed.sh" --base-url "$base" --email upgrade@example.com --password 'Upgrade1#test' >/dev/null
login
# What the demo data doesn't have: guests, an edited and a deleted occurrence, contacts.
day=$(date +%Y-%m-01)
series=$(api POST /api/events "{\"title\":\"Upgrade series\",\"start\":\"${day}T09:00:00Z\",\"end\":\"${day}T10:00:00Z\",\"timeZone\":\"Europe/Vienna\",\"recurrence\":\"FREQ=DAILY;COUNT=5\",\"attendees\":[{\"email\":\"guest@example.org\"}],\"reminders\":[{\"minutesBefore\":15,\"channel\":\"Email\"}]}" | jq -r .id)
second=$(date -d "$day +1 day" +%Y-%m-%d)
third=$(date -d "$day +2 days" +%Y-%m-%d)
api PUT "/api/events/$series/occurrence?occurrence=${second}T09:00:00Z" "{\"title\":\"Edited\",\"start\":\"${second}T11:00:00Z\",\"end\":\"${second}T12:00:00Z\",\"timeZone\":\"Europe/Vienna\"}" >/dev/null
api DELETE "/api/events/$series?occurrence=${third}T09:00:00Z" >/dev/null
has_contacts=
api POST /api/contacts '{"givenName":"Ann","familyName":"Rossi","emails":[{"value":"ann@example.org"}]}' >/dev/null 2>&1 && has_contacts=1
snapshot > "$work/before"
[ "$(wc -l < "$work/before")" -gt 200 ] || fail "the previous version wasn't filled"
docker stop "$name" >/dev/null

echo "==> this version"
app="$repo/core/calendarITCore/calendarITCore/bin/Release/net10.0"
cd "$app"
if [ "$database" = postgres ]; then
    export DATABASE_PROVIDER=Postgres POSTGRES_CONNECTION="Host=127.0.0.1;Port=$db_port;Database=calendarit;Username=postgres;Password=pg"
else
    export DATABASE_PROVIDER=Sqlite
fi
APPDATA_PATH="$work/data" ASPNETCORE_URLS="$base" ASPNETCORE_ENVIRONMENT=Production API_RATE_LIMIT_PER_MINUTE=0 \
    dotnet calendarITCore.dll > "$work/new.log" 2>&1 &
new_pid=$!
wait_ready "this version"
grep -q 'Database upgraded' "$work/new.log" || echo "    (nothing to migrate)"
login
snapshot > "$work/after"
diff -u "$work/before" "$work/after" || fail "the data changed in the upgrade"

if [ "$database" = sqlite ] && grep -q 'Database upgraded' "$work/new.log"; then
    copy=$(find "$work/data" -name '*.before-upgrade-*' | head -n 1)
    [ -n "$copy" ] || fail "no copy of the database was kept"
fi
# And it can be written to.
api PUT "/api/events/$series" "{\"title\":\"Changed after the upgrade\",\"start\":\"${day}T09:00:00Z\",\"end\":\"${day}T10:00:00Z\",\"timeZone\":\"Europe/Vienna\",\"recurrence\":\"FREQ=DAILY;COUNT=5\"}" \
    | jq -e '.title == "Changed after the upgrade" and (.attendees | length) == 1' >/dev/null || fail "an event from before can't be changed"
if grep -E ' (ERR|FTL|ERROR|FATAL) ' "$work/new.log"; then fail "errors in the log"; fi
echo "OK: $(wc -l < "$work/before") lines of data came through on $database"
