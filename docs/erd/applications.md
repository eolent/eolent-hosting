# ERD: Applications

- **Module:** `applications`, tenant-scoped
- **PRD:** [Applications](../prd/applications.md)
- **Status:** Draft
- **Date:** 2026-12-15
- Columns that every table has, and the meaning of *versioned* and *protected*: [conventions](README.md#conventions-of-every-table).

## 1. Diagram

```mermaid
erDiagram
    Application ||--o{ ApplicationSetting : has
    Application ||--o{ ApplicationSecret : has
    Application ||--o{ Domain : "is reached at"
    Application ||--o{ SourceUpload : receives
    SourceUpload ||--o{ Release : "is built into"
    Application ||--o{ Release : has
    Application ||--o{ Deployment : "attempts"
    Release ||--o{ Deployment : "is deployed by"
    Application ||--o{ OperatorTask : "work for"
    OperatorTask |o--o{ OperatorTask : "requires"
    Application ||--o{ LogRequest : "is read by"
    ServerReport ||--o{ Application : "last measured"
```

## 2. Settings, not tables

`Applications.RootDomain` (empty), `Applications.MaxUploadMegabytes` (200), `Applications.MaxUnpackedMegabytes` (1024), `Applications.BuildTimeoutMinutes` (20), `Applications.DefaultMemoryMegabytes` (512), `Applications.DefaultDatabaseMegabytes` (5120, step B6), `Applications.KeptReleases` (5), `Applications.Egress.Default` (`open`; a value that is not a mode counts as `closed`), `Applications.Egress.AllowedHosts` (empty; written only through `PUT /api/v1/egress/allowed-hosts`, which checks every name), `Applications.VersionCheck` (on).

The operator's credential is configuration of the two processes, not a setting (T7). So are the engine's address and key and the database administrator's login, which only the operator has.

## 3. Tables

### Application (versioned)

The class is `HostedApplication`, and that of Domain is `ApplicationDomain`: `Application` and `Domain` are names of layers in every Eolent module.

| Column | Type | Null | Notes |
|---|---|---|---|
| `name` | text(100) | no | Display name |
| `slug` | text(40) | no | The short name (A1). Never changes |
| `server` | text(50) | no | The server it runs on. Always `main` here; a claim names its server (T4) |
| `tenancyMode` | text(10) | no | `single`, `multi` (A2) |
| `signInMode` | text(10) | no | `oidc`, `own` (A2) |
| `memoryMegabytes` | int | no | A6 |
| `egress` | text(10) | no | `open` or `closed`: whether its containers may reach the internet (egress block plan). New applications take `Applications.Egress.Default`; changed only at `PUT /api/v1/applications/{id}/egress` with the permission `Applications.Egress.Manage`; takes effect with the next deployment. |
| `databaseMegabytes` | int | no | A8; default 5120 |
| `wantedState` | text(10) | no | `running`, `stopped`, `removed` |
| `observedState` | text(10) | no | PRD section 5 |
| `observedAt` | timestamp | yes | Of the operator's last report about it |
| `databaseBytes` | bigint | yes | Size of its database in the last report (A8, T12). Added in step B6b1 |
| `keyRingBytes` | bigint | yes | Size of its key ring in the last report. Added in step B6b1 |
| `currentReleaseId` | uuid | yes | Added with Release (step B5). The running release. Foreign key `(id, currentReleaseId)` to Release `(applicationId, id)`, so only a release of this application |
| `settingsChangedAt` | timestamp | yes | Last change of a setting or secret. Later than `settingsDeployedAt` means changes not yet deployed (C5) |
| `settingsDeployedAt` | timestamp | yes | When the instructions of the last successful deployment were built |
| `removedAt` | timestamp | yes | When the removal **finished** |

Checks: the states and modes in their sets (`egress` is `open` or `closed`); `memoryMegabytes` between 128 and 16384; `databaseMegabytes` between 100 and 1048576; `removedAt` only when `wantedState` is `removed`.
Indexes: unique `(tenantId, slug)` where `removedAt is null` (A1, X2).

### ApplicationSetting (versioned)

| Column | Type | Null | Notes |
|---|---|---|---|
| `applicationId` | uuid | no | Foreign key to Application |
| `name` | text(200) | no | The name the Eolent deployment kit uses |
| `value` | text(4000) | no | |

Indexes: unique `(tenantId, applicationId, name)`.

### ApplicationSecret (versioned)

| Column | Type | Null | Notes |
|---|---|---|---|
| `applicationId` | uuid | no | Foreign key to Application |
| `name` | text(200) | no | |
| `valueSecret` | text | no | *Protected*. Eolent treats a property whose name ends in `Secret` as sensitive |
| `generated` | bool | no | True for the values of C3, which people cannot change |
| `setAt` | timestamp | no | Shown instead of the value |

Indexes: unique `(tenantId, applicationId, name)`. That no name is both a setting and a secret, in any mix of upper and lower case, is checked by the application. Every change of a value also writes the Application row, whose version lets only one of two simultaneous changes be saved; the other is refused and can be repeated.

### Domain (versioned)

| Column | Type | Null | Notes |
|---|---|---|---|
| `applicationId` | uuid | no | Foreign key to Application |
| `hostName` | text(253) | no | Lower case, punycode |
| `state` | text(10) | no | `pending`, `active` |
| `isPrimary` | bool | yes | True for the primary one, null for the others |
| `checkedAt` | timestamp | yes | |
| `checkNote` | text(300) | yes | What was found instead |
| `checksEndAt` | timestamp | yes | While pending: when the automatic checks stop (N3) |

Checks: `state` in its set; `isPrimary` is true or null.
Indexes: unique `(tenantId, hostName)` (N2); unique `(tenantId, applicationId, isPrimary)`, where nulls count as different (N5).
The address under the root domain is computed, not stored. It is the primary one while no own domain is.

### SourceUpload

| Column | Type | Null | Notes |
|---|---|---|---|
| `applicationId` | uuid | no | Foreign key to Application |
| `sha256` | text(64) | no | Of the archive (U5) |
| `bytes` | bigint | no | |
| `eolentVersion` | text(50) | no | From `eolent.json` (U3) |
| `hasWeb` | bool | no | |
| `unusedFiles` | text[] | no | The files of the upload that the system replaces by its own (U7); at most 50, folders as one entry |
| `requestedBySubject` | text(200) | yes | |
| `deletedAt` | timestamp | yes | When the file was deleted (U6, R4); the row stays |

The file is in the Console's storage under its `id`, outside the database: `Applications:UploadsPath` in the configuration. It is put there before the row is saved, so a crash can leave a file without a row, which the daily clean-up deletes, but never a row without its file. Indexes: unique `(tenantId, applicationId, sha256)` where `deletedAt is null`; unique key `(applicationId, id)` for the reference from Release.

### Release (versioned)

| Column | Type | Null | Notes |
|---|---|---|---|
| `applicationId` | uuid | no | Foreign key to Application |
| `number` | int | no | 1, 2, ... per application |
| `uploadId` | uuid | no | Foreign key `(applicationId, uploadId)` to SourceUpload `(applicationId, id)` |
| `state` | text(10) | no | `waiting`, `building`, `built`, `failed`, `cancelled`, `pruned` |
| `webSettingsDigest` | text(64) | yes | SHA-256 of the values built into the web project (C6); null without one. A deployment whose values differ needs a new release |
| `hostImageDigest`, `webImageDigest` | text(100) | yes | R3 |
| `latestMigration` | text(200) | yes | Set by its first successful deployment (R3, D7) |
| `differedFiles` | text[] | no | The files of the upload that the system did not use or changed when it built the release (U7); at most 50, `deploy/` as one entry. Added in step B8 |
| `buildStartedAt`, `buildFinishedAt` | timestamp | yes | |
| `failureCode` | text(100) | yes | |
| `buildLogTail` | text(64000) | yes | |

Checks: `state` in its set; `hostImageDigest` not null when `built` or `pruned`; `failureCode` exactly when `failed`.
Indexes: unique `(tenantId, applicationId, number)`. A unique key `(applicationId, id)` is what the references from Deployment and Application point at.

### Deployment (versioned)

| Column | Type | Null | Notes |
|---|---|---|---|
| `applicationId` | uuid | no | Foreign key to Application |
| `releaseId` | uuid | no | Foreign key `(applicationId, releaseId)` to Release `(applicationId, id)` |
| `previousReleaseId` | uuid | yes | What ran when this one started. Foreign key `(applicationId, previousReleaseId)` to the same key |
| `reason` | text(10) | no | `deploy`, `rollback`, `settings`, `import` |
| `state` | text(10) | no | `waiting`, `running`, `succeeded`, `failed`, `cancelled`, `superseded`, `lost` |
| `step` | text(10) | yes | `build`, `backup`, `migrate`, `start`, `confirm`; the last one reached |
| `requestedBySubject` | text(200) | yes | |
| `startedAt`, `finishedAt` | timestamp | yes | |
| `stepTimes` | json | no | Start and end of each step; empty at first |
| `interruptionMilliseconds` | int | yes | D6 |
| `migrationsApplied` | bool | yes | D5; null while unknown |
| `restoredPrevious` | bool | no | D5 |
| `migrationsConfirmedAdditive` | bool | no | The person's confirmation of D7: set when an earlier release that does not know the database's latest migration was deployed with `confirmMigrations`. Added in step B8 |
| `failureCode` | text(100) | yes | |
| `logTail` | text(64000) | yes | Cleared 30 days after `finishedAt` |

Checks: `state`, `reason` and `step` in their sets; `finishedAt` is not null exactly in a final state; `failureCode` exactly when `failed`; `restoredPrevious` only when `failed`.
Indexes: unique `(tenantId, applicationId)` where `state = 'running'`; unique `(tenantId, applicationId)` where `state = 'waiting'` (D2); `(tenantId, applicationId, createdAt)`. `createdAt` is when it was requested.

A deployment becomes `running` when the first of its tasks is claimed, the build and the backup included.

### OperatorTask (versioned)

| Column | Type | Null | Notes |
|---|---|---|---|
| `applicationId` | uuid | no | Foreign key to Application |
| `server` | text(50) | no | Copied from the application |
| `kind` | text(50) | no | `release.build`, `deployment.run`, `application.start`, `application.stop`, `application.remove`, `releases.prune` (R4), `domains.check`, `egress.apply`, `domains.route`; other modules register theirs (T8) |
| `subjectId` | uuid | no | The record the task is for, in the module that owns the kind. No foreign key |
| `requiresTaskId` | uuid | yes | Foreign key to OperatorTask (T3); set to null when that one is deleted |
| `state` | text(10) | no | `queued`, `running`, `succeeded`, `failed`, `cancelled`, `lost` |
| `claimToken` | uuid | yes | New for every claim; heartbeats and the result must carry it, so a late one is refused (T5) |
| `claimedAt`, `heartbeatAt`, `finishedAt` | timestamp | yes | |
| `cancelRequested` | bool | no | Told to the operator in the heartbeat's answer (D8) |
| `failureCode` | text(100) | yes | |

Checks: `state` in its set; `claimToken` and `claimedAt` not null when `running`; `finishedAt` exactly in a final state.
Indexes: unique `(tenantId, applicationId)` where `state = 'running'` (T2); `(tenantId, applicationId, createdAt)` for the list; `(server, state, createdAt)` for the claim, without the tenant because the claim works across tenants. `createdAt` is the order of the queue. Not in the audit log: the record that a task is for is.

Instructions and secrets are never stored here (T4). Finished tasks are deleted after 30 days; the owning records stay.

**The claim.** Read the oldest `queued` tasks of the server whose required task has `succeeded` and whose application has no `running` task. Then, for one after the other until one is saved, in one transaction: set it `running` with a new claim token, let its module build the instructions and change its record, and save. The version of the row makes one of two claims fail, and the unique index is the last guard, so no row is locked while instructions are built. An application whose oldest task could not be claimed is passed over until the next call, because a newer task must not overtake it.

**The end of a required task** and a new task that requires it exclude each other: the request writes the required row too.

### ServerReport

One row per server and tenant, replaced by each newer report (T12): it is written in the tenant of each application of the report and in the built-in tenant of a single deployment. Added in step B6b1.

| Column | Type | Null | Notes |
|---|---|---|---|
| `server` | text(50) | no | Unique with the tenant. Always `main` here |
| `reportedAt` | timestamp | no | The operator's own time in the report. A report of an older time than this is ignored |
| `memoryTotalBytes` | bigint | no | The server's memory |
| `memoryFreeBytes` | bigint | no | |
| `limitsMegabytes` | int | no | The sum of the memory limits of what the operator has started (A6), shown next to the memory |

It holds no text. The state, the time and the two sizes of each application are on the Application row.

### LogRequest

| Column | Type | Null | Notes |
|---|---|---|---|
| `applicationId` | uuid | no | Foreign key to Application |
| `server` | text(50) | no | |
| `container` | text(10) | no | `host`, `web`, `migrate` |
| `lines` | int | no | 1 to 1000 |
| `requestedBySubject` | text(200) | no | |
| `answeredAt` | timestamp | yes | |
| `text` | text(256000) | yes | Secrets replaced (L2); longest lines cut |
| `expiresAt` | timestamp | no | 10 minutes after the request; the row is deleted then |

It is not an OperatorTask, because it must not wait for one (L1).

## 4. Rules the database cannot enforce

| Rule | Where it is checked |
|---|---|
| No setting and secret with the same name, upper and lower case being the same | The use case, made safe by the version of the Application row |
| A pruned or failed release is not deployed (R4) | The deployment use case, again when the instructions are built |
| Required settings (C2), reserved names (A1, C4) | The use cases |
| Allowed state transitions | The domain classes |
