# PRD: Backups

- **Module:** `backups`
- **Status:** Draft
- **ERD:** [Backups](../erd/backups.md)
- **Date:** 2026-12-15
- **Depends on:** `applications`, through its Contracts only (what an application is made of, the task queue, creating an application)
- **Used by:** `health` (the last good backup, the last passed drill)

## 1. Purpose

`backups` makes copies of every application's data and proves that they restore. It brings an application back after a mistake or a lost server. It also takes a whole application out, so that it can run elsewhere, and brings one in. The way out is a feature of equal rank: a team must be able to leave with everything, and what leaves must start without this product.

## 2. Users

| Who | What they do |
|---|---|
| Deployer | Makes a backup before something risky; sees which backups exist |
| Administrator | Restores; exports and imports; sets where copies go and how long they stay |
| Viewer | Sees when the last good backup and the last passed drill were |
| The schedule | Backs up and drills every night |

## 3. Concepts

- **Backup.** The database of one application at one moment, with a manifest, plus its key ring. The manifest holds the latest migration and the number of rows of every table, taken from the same snapshot as the dump.
- **Key ring.** The keys that decrypt the secrets inside the application's database. A dump without its key ring is half a backup; whoever has both can read those secrets. So they are kept in different places.
- **Drill.** A restore into a scratch database, compared with the manifest.
- **Restore.** Replacing the live database with a backup.
- **Export.** One encrypted file with everything of one application.

Backup, drill and restore do what the scripts of Eolent's deployment kit do (`backup.sh`, `restore-drill.sh`, `restore.sh`), with the same file formats, so a file made by one can be read by the other.

## 4. Requirements

### Backups

- **B1.** Every night each application with a database is backed up, starting at a set time (default 02:00 in the installation's time zone), stopped ones included. The application keeps running.
- **B2.** A person with the right makes a backup at any time, with a note.
- **B3.** A backup is made **before a deployment** that changes the release, **before a removal** and **before a restore**. If it fails, what was to follow does not happen. The only exception is a removal that a person with the right to remove asks for again **without a backup**: that is a decision to lose data, so it is asked as such, needs the short name typed again, and has its own audit entry with the reason the backup failed.
- **B4.** A backup is good only when the dump is complete and readable, the manifest comes from the dump's snapshot, the key ring holds at least one key, and all checksums are stored. Anything less is recorded as failed, its files are deleted, and older backups stay.
- **B5.** A backup stays on the server, the dump and the key ring in different folders with different owners.
- **B6.** An administrator can set **two storage places** outside the server (S3-compatible): one for dumps, one for key rings. They must differ in bucket and in credential; a setup where they do not is refused. Each good backup is copied to both. Without them the backups exist on this server only, and `health` says so for as long as it is true.
- **B7.** The credentials for these places need to write and read, **not delete**. The system never deletes there; the age limit is a rule of the storage itself. So neither a fault here nor an intruder on the server can delete the copies. The documentation shows the rule to set.
- **B8.** With a set **public encryption key** ([age](https://age-encryption.org)), files are encrypted before they leave the server. The private key is never on the server: the administrator keeps it, and needs it to restore from a copy outside. Without a public key the copies are sent unencrypted, and `health` shows a notice.
- **B9.** The Console itself (its database, its key ring and the stored uploads of kept releases) is backed up every night with the same formats and storage places, by a scheduled task of the server, **not by the operator**: the operator never gets access to the Console's database or keys, and the Console's recovery does not depend on the Console's queue. The operator only passes on the result file (time, outcome, checksums), so that `health` can see it.

### Drills

- **V1.** After each good nightly backup the operator restores it into a scratch database and compares it with the manifest: the checksum, a restore without an error, the latest migration, the rows of every table, and the key ring. Everything equal is **passed**. Any difference is **failed**, with the first one named.
- **V2.** The scratch database is removed in every case. The live database is never touched.
- **V3.** Once a week the newest copy **outside** the server is downloaded and its checksum compared. An encrypted copy is compared as it was sent.
- **V4.** A drill that does not fit on the disk (less free space than three times the dump) fails with that reason before it starts.

### Restore

- **R1.** A person with the right restores one good backup into its application. They type the application's short name again.
- **R2.** The steps are: backup of the present state (B3), stop, check the file, replace the database, add the key ring, migrate, start, confirm. Keys already in the key ring stay, so nothing becomes unreadable.
- **R3.** The file is checked completely **before** the present database is dropped. A failure before that point starts the application again unchanged. After that point the record says that the database is incomplete, the application stays stopped, and a restore can be repeated, also with the backup made in the first step.
- **R4.** A backup made while a **later** release was running is refused for the present one, because older code would meet a newer schema. The message names the release to deploy first.
- **R5.** The person sees, before they confirm, from when the backup is and that everything written since then is lost.
- **R6.** A backup that exists only outside the server can be restored: the administrator decrypts it on their own computer when it is encrypted, and uploads dump, manifest and key ring.

### Starting again on an empty server

- **S1.** With the copies outside the server and the private encryption key, the whole installation can be brought back on an empty server: set up the server, restore the Console, then build and restore each application. The documentation gives the steps, and each release of this product is tested by doing it.

### Export

- **E1.** A person with the right exports an application at any time. The export contains: a description (format version, application, release, Eolent version), a Compose file with its settings file, the images of the running release, its source, a backup made for the export (dump, manifest, key ring), and a readme with the steps to start it.
- **E2.** An export **starts without this product**: on a server with Docker, unpack it, set the address in the settings file, load the images, restore the backup, `docker compose up`. It uses the deployment kit's own scripts.
- **E3.** The export contains the application's secrets, so the whole file is encrypted with a **password** the person chooses, at least 12 characters. The password is held protected only until the file is written, then deleted, and it is never shown or logged. A lost password cannot be recovered; a new export can be made.
- **E4.** The file can be downloaded for 24 hours, then it is deleted. Each download is in the audit log.
- **E5.** Nothing of an application may exist that the export leaves out without saying so. The readme lists what is not inside: certificates (made anew), the identity provider's own data, backups older than the one inside, the history of deployments.

### Import

- **I1.** A person with the right imports an export file with its password. It becomes a **new** application with a short name they choose; nothing existing is changed.
- **I2.** The file is checked as strictly as an upload (applications PRD, U2 to U4), and its format version must be known.
- **I3.** The person can change settings during the import, above all the address and the **sign-in settings**. When the values built into the web project differ from the export's, the web project is built again from the source inside (applications PRD, C6). Otherwise the images are used as they are.
- **I4.** The import is a deployment with the reason `import`, whose migration step runs after the database is restored. If it fails, the new application stays, stopped, with the reason; it can be removed or tried again.
- **I5.** **People after a change of identity provider.** Eolent binds a signed-in person to the provider's issuer and subject. With another provider, a person who had signed in before is not recognised, also when the e-mail address is the same, and is refused. The import says this before it starts when the issuer differs. How the binding is released is open question 1.

### Retention

- **G1.** Backups on the server are kept for a number of days (default 14). The newest good one always stays.
- **G2.** A backup whose last drill failed is kept but marked, and does not count as the newest good one.
- **G3.** The backups of a removed application stay for their retention, with the source of the releases they were made under (applications PRD, R4). Until then an administrator can export from such a backup (the images are built again for it) and import the export as a new application. A backup is never restored into another application directly.

### Concurrency and repeats

- **X1.** Backups, restores, exports and imports are tasks of the application's queue, so none runs together with a deployment of the same application. Drills too; they may be many, so they run after all nightly backups.
- **X2.** A request can be repeated safely with the same idempotency key.

## 5. Lifecycles

| Entity | Transitions |
|---|---|
| Backup | `waiting` → `running` → `good` or `failed`; `good` → `deleted` (G1) |
| Copy outside, per place | `none` → `copied` or `failed`; a failed copy is tried again the next night together with that night's |
| RestoreDrill | `waiting` → `running` → `passed`, `failed` or `cancelled` |
| Restore | `waiting` → `running` → `succeeded`, `failedUnchanged`, `failedIncomplete` (R3); `waiting` → `cancelled` |
| Export | `waiting` → `running` → `ready` → `expired`; `running` → `failed` |
| Import | `uploaded` → `waiting` → `running` → `succeeded` or `failed` |

A lost task (applications PRD, T5) ends a backup, drill, export or import as `failed`. It ends a restore as `failedIncomplete`, the careful assumption.

## 6. Permissions

| Permission | Allows |
|---|---|
| `Backups.Backups.Read` | backups, drills, restores and their results |
| `Backups.Backups.Create` | B2 |
| `Backups.Restores.Create` | R1, R6 |
| `Backups.Exports.Create` | make and download exports; it gives access to all data and secrets of the application |
| `Backups.Imports.Create` | I1 |
| `Backups.Settings.Manage` | times, retention, storage places, encryption key |

Reading a backup file itself is not an operation of the Console. The way to the data is an export.

## 7. Events

`backups.backup.succeeded`, `.failed`; `backups.drill.passed`, `.failed`; `backups.restore.succeeded`, `.failed`; `backups.export.ready`; `backups.import.succeeded`, `.failed`. They carry ids, the short name, the outcome and the failure code; never a table name, a number of rows, a path or a password.

## 8. Jobs

| Job | When | What |
|---|---|---|
| `Backups.Nightly.Run` | daily at the set time | asks for a backup of each application, and a drill that requires it (B1, V1) |
| `Backups.Copies.Verify` | weekly | V3 |
| `Backups.Retention.Run` | daily | G1, E4 |

## 9. Out of scope for v1

Restoring to any moment between two backups; restoring single tables; copies of files an application stores outside its database; databases that the team runs elsewhere; exports on a schedule.

## 10. Open questions

1. **Releasing the binding of people when the identity provider changes (I5).** Either Eolent's identity module gets an operation "invite everyone again", which clears issuer and subject and keeps roles, or the import does it on the restored database. The first is right, because only the identity module knows its data. It has to be proposed to Eolent before the import is built, with these conditions: an administrator starts it for one named old issuer and one named new one; a person is bound again only by an e-mail address that the new issuer marks as **verified**; people with an administrator role are confirmed one by one; every new binding is in the audit log. Otherwise whoever controls an address at the new provider could take over someone's roles.
2. **Files outside the database.** Eolent has no file storage module yet. When it comes, a backup and an export must contain the files, or E5 is broken.
3. **Size.** Exports pass through the Console. From what size this needs another way is measured with the first real applications.

## 11. Enforced by

| Requirement | Check |
|---|---|
| B4, V1, V2, R2, R3 | Tests of the operator against a real PostgreSQL: a broken dump, a missing key, a changed row, a stop at each step |
| B3, X1, R4 | Service tests and the queue's contract tests |
| B5 to B8, V3 | Tests with a local S3-compatible storage, one with a credential that cannot delete |
| E1, E2, E5 | A round trip in CI: deploy a generated application, export it, start the export with Docker alone, compare with the manifest |
| I1 to I4 | The same export imported into an empty installation, once with other sign-in settings |
| E3, events | A test that the password and secrets appear in no row, log, event or audit entry after the task has ended |
| S1, B9 | A scripted test on an empty server before each release |
| B1, B2, V4, R1, R5, R6, E4, I5, G1 to G3, X2 | Service and HTTP tests named after the requirement |
