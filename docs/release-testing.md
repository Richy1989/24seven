# Testing before a release

CI covers logic. What broke in 0.5.7 broke where Android hands something back to the app (an alarm,
a button, a file), or where another program writes its files differently. So before a release:

## Files and repeats: add a case, don't guess

- `testdata/ics-vectors.json`: calendar files as other programs write them, and broken ones.
  `IcsVectorsTests` (server) and `IcsVectorsTest` (app) must read each the same. A file someone
  reports goes in here first. `UPDATE_ICS_VECTORS=1 dotnet test --filter IcsVectors` records what
  the server makes of it — review the diff. `"app"` holds an answer that differs on purpose.
- `testdata/recurrence-vectors.json`: the same for repeat rules.
- A new alarm, notification button or receiver action gets a test in `ReminderSchedulerTest` that
  *delivers* it (`fireAlarm`, `press`), not one that only checks it was set.

## On a device or emulator

Install the previous release, sign in, then update: the data is still there.

| Do | Expect |
|---|---|
| Reminder rings with the app closed; Snooze; restart the phone | It rings again at the snoozed minute |
| "Keep reminding me" task: Snooze, **offline**, app in the background | Back after 30 minutes without opening the app |
| Postpone one meeting of a series after its reminder rang | Rings again before the new time |
| Reminder weeks ahead | An alarm for it is set |
| Today's briefing with the phone locked | On the lock screen at its time; Dismiss takes it down |
| Notifications refused, then allowed | Settings says they are off; later reminders ring |
| Open an .ics from Files: before any account, with one, twice, and over 1,000 entries | Offered after signing in; one app instance; says it is cut off |
| "Add to calendar" in another app: before any account, and while writing an appointment | 24seven is offered; the form is filled in and has a calendar; the one being written stays, the new one follows |
| Write half an appointment, tap a reminder | The text is still there |
| Widget: ‹ ›, month name, a day; then rotate | Opens that day and stays on the day you went to |
| Change the phone's time zone | Reminders keep their moment |
| Server off for some minutes, then on | Synced within about two minutes of opening the app |
| Phone's calendar app: hide a 24seven calendar, rename an open-ended appointment | Stays hidden; keeps its open end |
| CalDAV account on a server that isn't ours (Radicale): change a title | Only the title changed in the resource |

Not covered by an emulator, so on a real phone now and then: UnifiedPush, contacts in the phone's
Contacts app, several accounts, invitations, a night in Doze.
