# Integration tests: Claude usage (the usage log, `GetClaudeUsage`, the `/admin/usage` page)

Pass 2027-01-02 #1 (card t_d0ce2e2d, branch idletest-2027-01-02-1). Automated in `MUD.Tests/ClaudeUsageIntegrationTests.cs` (core side, ids CU-01 to
CU-16 are the test names) and `MUD.Web.Tests/Components/Pages/ClaudeUsageWebIntegrationTests.cs` (website side, CU-30 to CU-35).

Why this feature: it was the admin surface with no row in COVERAGE.md (the admin API pass lists the rpcs it did not cover; `GetClaudeUsage` is not among
its cases). Unit tests exist (`UsageLogTests`: parsing, report, the rpc against a fake log; `UsagePageTests`: presenter, chart, markup over a fake
client), and `CoreStartupConfigurationTests` CF-10 checks that `WorldSettings:Usage:LogPath` reaches the wire. What was missing is the whole path with
nothing faked on it: a real file that a stand-in for the cron job appends to, the real `FileUsageLog`, the real `AdminApi` with a real login and role
check, the reply, and the real page rendered from that reply.

Setup, core side: the real `AdminApi` (login by `WebAuthenticate`, role check, audit store) with `WithUsageLog(new FileUsageLog(<temp file>))`; the log
file is written and appended to by the test exactly as the cron job writes it (`{"ts": .., "pct": {"session": .., "weekly_all": ..}, "resets": {..}, "queue": n}`);
timestamps are taken from the real clock because the rpc uses it. Website side: the file is read by the real `FileUsageLog`, turned into the reply by
core's own `AdminApi.Map` (the same two calls the rpc makes), and given to the real `Usage` page through `IUsageClient`; only the gRPC hop is replaced.
No Mongo, no network, nothing outside a temp directory; the live log file is never read. Sources of expected results: `specs/ADMIN_API.md` "Claude
usage" and `specs/WEB.md` "Usage page". Run: `dotnet test MUD.Tests --filter ClaudeUsageIntegrationTests` and
`dotnet test MUD.Web.Tests --filter ClaudeUsageWebIntegrationTests`.

Result of the run on 2027-01-02 (hermes at 73d8721 plus this branch): core side **16 passed**, website side **6 passed**, 0 failed, 0 skipped.
**No findings.** Two observations (CU-O1, CU-O2), no card.

## Core side

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| CU-01 | an admin reads a real log | three lines one hour, half an hour and two minutes old (the middle one with `resets` for session and `queue` 3); admin `GetClaudeUsage` | Ok, configured, 3 samples, latest = the newest line (session 30, week 62), age about 2 minutes; the session reset time and the queue count come from the NEWEST line that has them (the middle one), the week has none (0); series session min 10, max 30, current 30, points 10, 20, 30; first and last time are those of the first and last line | as expected | passed |
| CU-02 | nothing is cached | read; the job appends a line; read again | the second read shows 2 samples and the new latest | as expected | passed |
| CU-03 | a half written last line | append half of a line; read; append the rest; read | first read: Ok and 1 sample (the half line skipped, no error); second: 2 samples | as expected | passed |
| CU-04 | the job holds the file open for writing | a `FileStream` open for write with `FileShare.Read`, one line flushed; read while it is open | Ok, 1 sample | as expected | passed |
| CU-05 | the ranges | lines 20 days, 3 days and 1 hour old; ranges 24 hours, 7 days, 30 days; then a file with only a 5 day old line, range 24 hours | 1, 2, 3 samples; in the second case: 0 samples, no series, first time 0, and `latest` still the old sample (42) with an age of about 5 days | as expected | passed |
| CU-06 | a month of samples | 14,400 lines (every 3 minutes, 30 days) with one peak of 99 in the middle; range 30 days | 14,400 samples; at most 200 points (observed between 100 and 200) in time order; max 99 and the peak is among the points; min 10 | as expected | passed |
| CU-07 | a value over 100 | one line with session 103.5 | the reply says 103.5 (not clamped), in latest and in the series max | as expected | passed |
| CU-08 | mixed garbage and kinds | a byte order mark on line 1, a CRLF, an extra kind `weekly_opus` with a text value `note`, a `Traceback` line, `resets` that is a string, `queue` -4, `resets` with an invalid date, `queue` 2.5 | Ok; 3 samples; `weekly_opus` is a series (max 12.5); `note` is not; queue unknown; no reset times | as expected | passed |
| CU-09 | a log of about 6 MB | 2.5 MB of 40 day old lines then 3.6 MB of recent lines; range 30 days | Ok; at most 20,000 samples (`FileUsageLog.MaxLines`); latest is a recent line (the tail is read) | as expected | passed |
| CU-10 | no file yet, an empty file | read with no file; with an empty file | Ok, configured, no latest, queue unknown; 0 samples | as expected | passed |
| CU-11 | the log path is a directory | `GetClaudeUsage` | Failed with the fixed text `The usage log could not be read.`; neither the reply nor the core log names the path | as expected | passed |
| CU-12 | who may read | creator, player, a bad token; the admin several times | Forbidden, Forbidden, Unauthenticated; the admin still reads; no audit row | as expected | passed |
| CU-13 | read only | bytes and modified time of the file before and after two reads; the directory listing | unchanged; no other file appears | as expected | passed |
| CU-14 | no log attached | an `AdminApi` without `WithUsageLog` | Ok, `configured=false`, nothing else | as expected | passed |
| CU-15 | a sample stamped in the future (CU-O1) | lines at -500 s, +1 year, -100 s | see the observation; pinned as observed | 3 samples; latest = the future one (77), age 0; current of the series 77 | passed (observation) |
| CU-16 | a file that starts with a byte order mark (CU-O2) | BOM + 2 lines | see the observation; pinned as observed | 1 sample: the first line is lost | passed (observation) |

## Website side (real file and real core report into the real page)

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| CU-30 | the Now section, the reset lines, the queue and the charts from a real log | lines 2 h, 1 h (with resets in 95 min and 3 days, queue 4) and 2 min old, session 72, week 67; admin opens `/admin/usage` | rows `Session (5 hours)` 72% (warn bar, `width: 72%`) and `Week (all models)` 67%; `updated 2 min ago`; `Kanban Queue Items: 4`; `Resets at <day> <date> <time> <zone> (in 1 h 3x min)` and the week's `(in 7x h ...)`; two charts (`role="img"`); summary `min 20%, max 72%, now 72%`; no stale notice | as expected | passed |
| CU-31 | the stale notice | newest line 40 minutes old | `No fresh sample for 40 minutes: the usage cron job may have stopped.`, the last numbers still shown, `Kanban Queue Items: unknown` | as expected | passed |
| CU-32 | the three empty states | no file; empty file; no log configured | `No usage samples yet.` twice; `Claude usage is not configured on this host.` (and not the no samples text) | as expected | passed |
| CU-33 | only an old sample | one line 5 days old, range 24 hours | Now shows it (33%, `updated 5 days ago`); History says `No samples in this range.` and draws no chart | as expected | passed |
| CU-34 | a value over 100 on the page | lines 90 and 103.5 | `103.5%` as logged; bar `width: 100%`, level high; summary `max 103.5%` | as expected | passed |
| CU-35 | the range buttons | lines 3 days and 10 minutes old; range 24 hours, then the 7 day range | 24 h summary `min 15%, max 15%, now 15%`; after the 7 day range the core is asked for it, summary `min 5%, max 15%, now 15%`, `#us-range-7d` is `aria-pressed="true"` | as expected | passed |

## Not executed

| Id | What | Why |
|---|---|---|
| CU-40 | the real gRPC wire for `GetClaudeUsage` with a path set in the core's environment | already run by `CoreStartupConfigurationTests.CF10_UsageLogPath_ReachesTheAdminWire` (CF-10 of the start-up pass), not repeated |
| CU-41 | the live log file and the live page | never touched (rules of this pass) |
| CU-42 | the page in a browser (the 60 second refresh tick, the 360 px layout, the chart look) | the default run of `scripts/e2e/run.sh` has no Usage step (the `usage` entry in the driver belongs to the screenshot phase, not to the default run); the 53 steps that ran do not visit `/admin/usage` |
| CU-43 | the cron script (`~/.hermes/scripts/kanban_usage_gate.py`) writing the log | outside the repository |

End-to-end harness (`E2E_OUT=$HOME/.hermes/cache/scratch/e2e-out bash scripts/e2e/run.sh`), run on 2027-01-02: started and finished on its own, **53 of 55
steps passed**; the 2 failures are `map view` on both viewports, the known WE-F1 of the website pass (two rooms at one coordinate), stale or not related to
this feature; not counted against it. The live running records under `~/.local/share/mud/running/` were not changed by the run (CF-F1 fix holds).

## Observations (no card, the owner decides)

- **CU-O1.** A line stamped ahead of core's clock (clock skew on the machine that writes the log, or a typo) is sorted last, so it becomes the "latest" sample:
  the Now rows show its values with an age of 0 (the age is never negative, as specified), the stale notice can not appear, and the real newest sample is
  hidden until core's clock reaches the stamp. `specs/ADMIN_API.md` does not say what a future stamp does. A fix (ignore samples later than now plus a margin)
  is a new rule, so not a trivial fix. Confirmed by CU-15; whether it matters is a hypothesis (the cron script stamps with the same host's clock).
- **CU-O2.** A log that starts with a UTF-8 byte order mark loses its first line (the mark is not stripped, `JsonDocument` rejects the line). Harmless for a
  file a Linux script appends to, and it loses one sample at most. Confirmed by CU-16.
