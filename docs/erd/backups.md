# ERD: Backups

- **Module:** `backups`, tenant-scoped
- **PRD:** [Backups](../prd/backups.md)
- **Status:** Draft
- **Date:** 2026-12-15
- Columns that every table has, and the meaning of *versioned* and *protected*: [conventions](README.md#conventions-of-every-table).

## 1. Diagram

```mermaid
erDiagram
    Backup ||--o{ RestoreDrill : "is proven by"
    Backup ||--o{ Restore : "is restored by"
    Backup |o--o{ Restore : "was made before"
    Backup |o--o| Export : "is inside"
```

`applicationId` and `releaseId` point into `applications`, with no foreign key (ADR 0009). The short name and the release number are copied, because a backup outlives its application (G3).

## 2. Settings, not tables

| Setting | Default | Requirement |
|---|---|---|
| `Backups.NightlyTime` | `02:00` | B1 |
| `Backups.TimeZone` | `UTC` | B1 |
| `Backups.RetentionDays` | 14 | G1 |
| `Backups.Dumps.Endpoint`, `.Bucket`, `.AccessKeyId` | empty | B6 |
| `Backups.Dumps.SecretAccessKey` | secret setting | B6 |
| `Backups.Keys.Endpoint`, `.Bucket`, `.AccessKeyId` | empty | B6 |
| `Backups.Keys.SecretAccessKey` | secret setting | B6 |
| `Backups.EncryptionRecipient` | empty | B8: the public key |

There are exactly two places with different duties, so they are settings and not rows. That they differ is checked when one is saved and again when a copy is prepared.

## 3. Tables

### Backup (versioned)

| Column | Type | Null | Notes |
|---|---|---|---|
| `applicationId` | uuid | no | `applications` |
| `applicationSlug` | text(40) | no | Copy |
| `releaseNumber` | int | no | Copy: the release that ran (R4) |
| `reason` | text(15) | no | `nightly`, `person`, `beforeDeployment`, `beforeRemoval`, `beforeRestore`, `export` |
| `note` | text(300) | yes | B2 |
| `requestedBySubject` | text(200) | yes | |
| `state` | text(10) | no | `waiting`, `running`, `good`, `failed`, `deleted` |
| `takenAt` | timestamp | yes | The moment of the snapshot |
| `finishedAt` | timestamp | yes | |
| `dumpBytes` | bigint | yes | |
| `dumpSha256`, `manifestSha256`, `keysSha256` | text(64) | yes | B4 |
| `latestMigration` | text(200) | yes | From the manifest |
| `tableCount` | int | yes | Only the number; the manifest itself stays a file |
| `encrypted` | bool | no | Whether the copies outside are (B8) |
| `dumpCopyState`, `keysCopyState` | text(10) | no | `none`, `copied`, `failed` |
| `dumpCopySha256`, `keysCopySha256` | text(64) | yes | Of the file as it was sent (V3) |
| `copiedAt` | timestamp | yes | When both were copied |
| `copyCheckedAt` | timestamp | yes | V3 |
| `copyCheckPassed` | bool | yes | V3 |
| `failureCode` | text(100) | yes | |
| `failureSummary` | text(500) | yes | |
| `deletedAt` | timestamp | yes | Of the files on the server; the row stays |

Checks: `state`, `reason` and the copy states in their sets; `takenAt`, the three checksums and `latestMigration` not null when `good` or `deleted`; `failureCode` exactly when `failed`.
Indexes: unique key `(tenantId, applicationId, id)`, which every reference to a backup points at, so a backup of another application can never be restored or exported; `(tenantId, applicationId, state, takenAt)` for the list and the newest good one; `(tenantId, state, takenAt)` for retention.

Files are named after `takenAt`, as the deployment kit does, in a folder per application id. Paths are not stored; the operator derives them.

### RestoreDrill

| Column | Type | Null | Notes |
|---|---|---|---|
| `backupId` | uuid | no | Foreign key `(tenantId, applicationId, backupId)` to Backup |
| `applicationId` | uuid | no | Copy, for the list |
| `state` | text(10) | no | `waiting`, `running`, `passed`, `failed`, `cancelled` (its backup failed) |
| `startedAt`, `finishedAt` | timestamp | yes | |
| `failureCode` | text(100) | yes | |
| `firstDifference` | text(500) | yes | V1. Names a table and two numbers, never a row's content. Not in events |

Checks: `state` in its set; `failureCode` exactly when `failed`.
Indexes: `(tenantId, applicationId, finishedAt)`; `(tenantId, backupId)`.

### Restore (versioned)

| Column | Type | Null | Notes |
|---|---|---|---|
| `applicationId` | uuid | no | `applications` |
| `backupId` | uuid | yes | Foreign key `(tenantId, applicationId, backupId)` to Backup; null for uploaded files (R6) |
| `uploadedFilesId` | uuid | yes | The files of R6 in the Console's storage, deleted when it ends |
| `safetyBackupId` | uuid | yes | The one made first (B3). Foreign key with `applicationId`, as above |
| `requestedBySubject` | text(200) | no | Always a person |
| `state` | text(20) | no | `waiting`, `running`, `succeeded`, `failedUnchanged`, `failedIncomplete`, `cancelled` |
| `step` | text(15) | yes | `stop`, `check`, `replace`, `keys`, `migrate`, `start`, `confirm` |
| `startedAt`, `finishedAt` | timestamp | yes | |
| `failureCode` | text(100) | yes | |
| `failureSummary` | text(500) | yes | |

Checks: exactly one of `backupId` and `uploadedFilesId` is set; `state` and `step` in their sets; `failureCode` exactly in the two failed states.
Indexes: `(tenantId, applicationId, createdAt)`; unique `(tenantId, applicationId)` where `state in ('waiting','running')`.

A backup with a waiting or running restore is not deleted by retention.

### Export (versioned)

| Column | Type | Null | Notes |
|---|---|---|---|
| `applicationId` | uuid | no | `applications` |
| `applicationSlug` | text(40) | no | Copy |
| `releaseNumber` | int | no | Copy |
| `backupId` | uuid | yes | The one inside. Foreign key with `applicationId`, as above |
| `requestedBySubject` | text(200) | no | |
| `password` | text | yes | *Protected*. Null as soon as the task has ended, whatever its outcome (E3) |
| `state` | text(10) | no | `waiting`, `running`, `ready`, `failed`, `expired` |
| `formatVersion` | int | no | 1 |
| `bytes` | bigint | yes | |
| `sha256` | text(64) | yes | |
| `readyAt`, `expiresAt` | timestamp | yes | E4 |
| `failureCode` | text(100) | yes | |

Checks: `state` in its set; `password` is null in `ready`, `failed` and `expired`; `sha256` and `expiresAt` not null when `ready`.
Indexes: `(tenantId, applicationId, createdAt)`; `(state, expiresAt)` for the job.

### Import (versioned)

| Column | Type | Null | Notes |
|---|---|---|---|
| `applicationId` | uuid | yes | `applications`: the new application, once created |
| `wantedSlug` | text(40) | no | I1 |
| `requestedBySubject` | text(200) | no | |
| `password` | text | yes | *Protected*; null when the task has ended |
| `state` | text(10) | no | `uploaded`, `waiting`, `running`, `succeeded`, `failed` |
| `formatVersion` | int | yes | I2 |
| `sourceSlug` | text(40) | yes | What the export says it was |
| `issuerChanged` | bool | yes | I5 |
| `failureCode` | text(100) | yes | |
| `failureSummary` | text(500) | yes | |
| `startedAt`, `finishedAt` | timestamp | yes | |

Checks: `state` in its set; `password` is null in `succeeded` and `failed`; `failureCode` exactly when `failed`.
Changed settings of I3 are written to the new application at once, through the Contracts of `applications`; they are not stored here. The file is deleted when the import succeeded, or after 24 hours.

## 4. Task kinds

`backup.run`, `backup.drill`, `backup.verifyCopy`, `backup.restore`, `backup.export`, `backup.import`, in the queue of `applications`. A drill requires its nightly backup's task, a restore requires its safety backup's, an export requires its backup's.

## 5. Rules the database cannot enforce

| Rule | Where it is checked |
|---|---|
| The newest good backup stays (G1) | The retention job, per application, in a serialisable transaction |
| The two places differ (B6) | When a setting is saved and when instructions are built |
| A backup of a later release is refused (R4) | The restore use case, again when the instructions are built |
| A backup with a waiting or running restore stays | The retention job, in the same transaction |
