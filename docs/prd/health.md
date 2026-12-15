# PRD: Health

- **Module:** `health`
- **Status:** Draft
- **ERD:** [Health](../erd/health.md)
- **Date:** 2026-12-15
- **Depends on:** `applications` and `backups`, through their Contracts only
- **Used by:** nothing here; other systems through its events

## 1. Purpose

`health` tells the team that something is wrong before the users do, and keeps quiet when nothing is. It looks at each application, at the server and at the backups with a short fixed list of checks. A check that fails twice opens a problem; the problem is announced once when it opens and once when it ends. It repairs nothing.

## 2. Users

| Who | What they do |
|---|---|
| Deployer, administrator | See the open problems, take note of one, close nothing by hand |
| Administrator | Sets limits; mutes a check with a reason |
| Viewer | Sees the state of everything |
| Another system | Receives the events (a chat, a pager, a ticket system) through Eolent's webhooks |

## 3. Concepts

- **Check.** One question with the answer `ok`, `failing` or `unknown`, for one application or for the server.
- **Problem.** A check that kept failing: when it began, what was found, when it ended.
- **Report.** What the operator measured, sent every minute.

## 4. Requirements

### Checks

- **C1.** For every application that should run:

  | Check | Fails when |
  |---|---|
  | `ready` | the host does not report ready |
  | `address` | the primary address does not answer over HTTPS, asked from the server through the public name |
  | `restarts` | a container restarted 3 times or more within 15 minutes |
  | `memory` | the host used more than 90% of its limit in each of the last 10 reports |
  | `certificate` | a certificate of one of its addresses ends within 14 days |
  | `domain` | an active own domain no longer resolves to this server |

- **C2.** For every application with a database, stopped ones included:

  | Check | Fails when |
  |---|---|
  | `backup` | the newest good backup is older than 26 hours |
  | `drill` | the last drill failed, or none passed within 50 hours |
  | `copy` | storage outside the server is set, and the newest copy is older than 50 hours or its weekly check failed |

- **C3.** For the server:

  | Check | Fails when |
  |---|---|
  | `operator` | no report came for 3 minutes |
  | `disk` | a data disk is over 80% full |
  | `serverMemory` | under 5% of the memory was free in each of the last 10 reports |
  | `consoleBackup` | the Console's own newest good backup is older than 26 hours |
  | `noCopyOutside` | no storage outside the server is set (backups PRD, B6) |
  | `copyNotEncrypted` | it is set without an encryption key (B8) |

- **C4.** A new application has 26 hours before `backup` and 50 hours before `drill` and `copy` can fail. A new installation has the same 26 hours before `consoleBackup` can fail.
- **C5.** When a check cannot be answered it is `unknown`, never `ok`. While `operator` fails, all checks that depend on its reports are `unknown` and open no problem of their own: one cause, one problem.
- **C6.** While a deployment, restore, start or stop of an application runs, and for 2 minutes after, its `ready`, `address` and `restarts` are not evaluated.
- **C7.** The limits of C1 to C3 are fixed, except the disk limit, the certificate days and the age of a backup, which are settings.

### Problems

- **M1.** A check that fails in **two** evaluations in a row opens a problem. Two good ones in a row end it. These open at the first: `backup`, `drill`, `copy`, `consoleBackup`, `noCopyOutside`, `copyNotEncrypted`. They look at facts that do not flicker.
- **M2.** A check has at most one open problem. A check that fails again after its problem ended opens a new one.
- **M3.** A problem says in plain words what was found, since when, and what to look at first. It has a severity: `critical` (users are affected or data is at risk now: `ready`, `address`, `operator`, `backup`, `drill`, `consoleBackup`), `warning` (it will be soon: `restarts`, `memory`, `certificate`, `domain`, `copy`, `disk`, `serverMemory`), `notice` (a weakness in the setup: `noCopyOutside`, `copyNotEncrypted`).
- **M4.** A person can **acknowledge** a problem with a note, so that others see that someone is on it. It stays open until the check is good.
- **M5.** An administrator can **mute** a check of an application or the server with a reason and an end date, at most 90 days ahead; a `notice` can be muted without an end. A muted check is still evaluated and shown, but opens no problem. Muting ends the open one.
- **M6.** Ended problems are kept for a year.

### Telling people

- **A1.** Opening and ending a problem each publish one event. Nothing is repeated while it stays open. Eolent's webhooks deliver the events to the addresses the administrator sets.
- **A2.** Opening and ending are evaluated after each report, so a stopped application is announced within 3 minutes.
- **A3.** The start page shows the open problems, the most severe first, and says plainly when there are none and when the last report came.
- **A4.** **A dead server cannot announce itself.** An administrator can set an address outside the server that the operator calls every minute while the Console answers it. A service there raises the alarm when the calls stop. The documentation recommends it, and the setup asks for it.

### The report

- **W1.** The operator sends a report every minute over the internal API, with the rules of the applications PRD, T7. It contains measurements only: states of containers, restarts, memory, disk, the answers of `ready` and `address`, certificate dates, resolved domains, the Console's own backup. No log text and no setting.
- **W2.** Only the last report per server is kept, with the few counters that C1 and C3 need. There is no history of measurements.
- **W3.** A report older than the last one is ignored.

## 5. Lifecycles

| Entity | Transitions |
|---|---|
| Check | `unknown` (new) → `ok` or `failing`, and between the three |
| Problem | `open` → `ended`, because the check is good, was muted, or its application was stopped or removed |

## 6. Permissions

| Permission | Allows |
|---|---|
| `Health.Problems.Read` | checks and problems |
| `Health.Problems.Acknowledge` | M4 |
| `Health.Checks.Mute` | M5 |
| `Health.Settings.Manage` | C7, A4 |

## 7. Events

`health.problem.opened`, `health.problem.ended`: the problem's id, the check, the severity, the application's id and short name (none for the server), the time, and for `ended` why. No text that could hold data of an application.

## 8. Jobs

| Job | When | What |
|---|---|---|
| `Health.Checks.Evaluate` | every minute | C1 to C6 from the last report and the Contracts; also runs after each report. It must run by itself, or a silent operator would never be noticed |
| `Health.Problems.Prune` | daily | M6 |

## 9. Out of scope for v1

Charts and history; searching logs; checks written by the team; e-mail (possible once the installation has an outgoing mail server set, through Eolent's mail module); repairing anything by itself; a public status page.

## 10. Open questions

1. **`address` from inside.** Asking the public name from the server itself does not notice that the server cannot be reached from outside. A4 covers it in part. Whether some networks refuse this way back to themselves is seen in the first installation; then the check asks the proxy directly and says so.
2. **Whose is the server?** In single-tenant mode the report and the server's checks belong to the built-in tenant. In a deployment with several tenants they would belong to none of them, and a report would cover applications of more than one. Nothing here depends on that mode, so it is left open and named, not hidden.

## 11. Enforced by

| Requirement | Check |
|---|---|
| C1 to C7, M1, M3 | Table tests of the evaluation: report and records in, checks and problems out, with a clock the test controls |
| M2 | A filtered unique index, and a test with two evaluations at once |
| A1, A2 | Tests that count the events over a failing, good and failing again sequence |
| C5, A2 | An acceptance test that stops the operator, and one that stops an application |
| W1 to W3 | Tests of the internal API; a schema that has no free text |
| M4 to M6, A3, A4 | Service and HTTP tests named after the requirement |
