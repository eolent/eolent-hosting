# ERD: Health

- **Module:** `health`, tenant-scoped
- **PRD:** [Health](../prd/health.md)
- **Status:** Draft
- **Date:** 2026-12-15
- Columns that every table has, and the meaning of *versioned* and *protected*: [conventions](README.md#conventions-of-every-table).

## 1. Diagram

```mermaid
erDiagram
    Check ||--o{ Problem : "opens"
    OperatorReport {
        text server
        json content
    }
```

`applicationId` points into `applications`, with no foreign key (ADR 0009).

## 2. Settings, not tables

`Health.DiskPercent` (80), `Health.CertificateDays` (14), `Health.BackupAgeHours` (26), `Health.HeartbeatUrl` (a secret setting, because such an address usually contains a token; A4).

The outgoing call to `HeartbeatUrl` is made by the operator, after it has got the address with the answer to its report. Eolent's rule for outgoing addresses applies: no private, loopback or link-local address ([ADR 0021](https://github.com/eolent/eolent/blob/main/docs/adr/0021-webhooks-in-and-out.md)).

## 3. Tables

### Check (versioned)

| Column | Type | Null | Notes |
|---|---|---|---|
| `kind` | text(30) | no | The names of C1 to C3 |
| `applicationId` | uuid | yes | `applications`; null for a check of the server |
| `server` | text(50) | no | |
| `scopeKey` | text(60) | no | The application's id, or `server:<name>`. Makes the unique index work, because databases treat null differently |
| `state` | text(10) | no | `ok`, `failing`, `unknown` |
| `inARow` | int | no | Evaluations in a row with this state (M1) |
| `stateSince` | timestamp | no | |
| `evaluatedAt` | timestamp | no | |
| `finding` | text(300) | yes | What was found, made from measurements only |
| `mutedUntil` | timestamp | yes | M5 |
| `mutedForever` | bool | no | Only for a `notice` |
| `mutedReason` | text(300) | yes | |
| `mutedBySubject` | text(200) | yes | |

Checks: `state` in its set; `mutedReason` not null when muted; not both `mutedUntil` and `mutedForever`; `mutedForever` only when `kind` is `noCopyOutside` or `copyNotEncrypted`, the two notices (M5).
Indexes: unique `(tenantId, scopeKey, kind)`.

Rows are made by the evaluation when an application appears and deleted when its removal has finished, in the same transaction that ends their open problems with the reason `removed`.

### Problem (versioned)

| Column | Type | Null | Notes |
|---|---|---|---|
| `checkId` | uuid | yes | Foreign key to Check; set to null when the check is deleted |
| `kind` | text(30) | no | Copy |
| `applicationId` | uuid | yes | `applications` |
| `applicationSlug` | text(40) | yes | Copy: a problem outlives its application |
| `severity` | text(10) | no | `critical`, `warning`, `notice` |
| `openedAt` | timestamp | no | |
| `failingSince` | timestamp | no | The first failing evaluation |
| `finding` | text(300) | no | When it opened |
| `lastFinding` | text(300) | no | The latest |
| `acknowledgedAt` | timestamp | yes | M4 |
| `acknowledgedBySubject` | text(200) | yes | |
| `acknowledgeNote` | text(300) | yes | |
| `endedAt` | timestamp | yes | |
| `endReason` | text(10) | yes | `good`, `muted`, `stopped`, `removed` |

Checks: `severity` in its set; `endReason` exactly when `endedAt` is set; the acknowledgement's time and person both set or both null; `checkId` not null while `endedAt` is null, so an open problem always has its check.
Indexes: unique `(tenantId, checkId)` where `endedAt is null` (M2); `(tenantId, endedAt, severity, openedAt)` for the start page.

### OperatorReport (versioned)

| Column | Type | Null | Notes |
|---|---|---|---|
| `server` | text(50) | no | |
| `measuredAt` | timestamp | no | The operator's time, for the order (W3) |
| `receivedAt` | timestamp | no | The Console's time. `operator` is judged by this one, so a wrong clock on one side does not matter |
| `content` | json | no | The report of W1, checked against its schema on arrival |
| `counters` | json | no | Per container: restarts of the last 15 minutes and reports in a row over the memory limit (C1, C3) |

Indexes: unique `(tenantId, server)`: one row per server, replaced by each report (W2).

## 4. Rules the database cannot enforce

| Rule | Where it is checked |
|---|---|
| One evaluation at a time per scope | The check's `version`; the one that loses reads again. The unique index of Problem is the guarantee that only one opens |
| A mute with an end date ends at most 90 days ahead (M5) | The use case, because the database has no fixed "now" |
| No application text in `finding` | The texts are made from a fixed list with numbers, dates and names of checks |
