# PRD: Applications

- **Module:** `applications`
- **Status:** Draft
- **ERD:** [Applications](../erd/applications.md)
- **Date:** 2026-12-15
- **Depends on:** no other module of this repository
- **Used by:** `backups` (the task queue, what an application is made of), `health` (what should run)

## 1. Purpose

`applications` knows what should run on the server and gets it there. A person or their coding agent uploads the source of an Eolent application. The module checks it, has it built into a release, and deploys the release: migrate the database, start the new version, confirm that it is ready. It keeps the application's settings, secrets and addresses, the history of releases and deployments, and the way back to an earlier release. It also owns the queue through which every module reaches the operator.

## 2. Users

| Who | What they do |
|---|---|
| Developer, or their coding agent | Uploads, deploys, follows the progress, reads why a build failed, looks at logs, rolls back |
| Administrator | Creates and removes applications; sets settings, secrets, domains and limits |
| Viewer | Sees what runs, which release, since when |
| Operator | Claims tasks, carries them out, reports (a process, not a person) |

## 3. Concepts

- **Application.** One Eolent application on this server: one host, its web project if it has one, one database, one key ring.
- **Upload.** One archive of source code, as it arrived.
- **Release.** One build of one upload, numbered 1, 2, 3 per application. It has images once it is built, and never changes after that.
- **Deployment.** One attempt to make a release the running one. A rollback is a deployment of an earlier release.
- **Setting and secret.** A named value the application gets when it starts. A secret is written and never read back.
- **Task.** One piece of work for the operator.

## 4. Requirements

### Applications

- **A1.** A person with the right creates an application with a display name and a **short name**: 2 to 40 lower-case letters, digits and hyphens, starting with a letter and not ending with a hyphen. The short name is unique among applications that are not removed, some names are reserved (`console`, `www`, `api`, `internal`, and everything that starts with `xn--`), and it never changes, because the database and the volumes are named after it.
- **A2.** When creating it the person states the application's **tenancy mode** (`single`, `multi`) and **sign-in mode** (`oidc`, `own`). They decide which settings are required (C2). They can be changed until the first deployment.
- **A3.** An application has a **wanted state** (`running`, `stopped`, `removed`) and an **observed state** that the operator last reported. Only the wanted state is changed by people. A difference is shown, and `health` turns a lasting one into a problem.
- **A4.** **Stop** keeps everything and frees memory. **Start** brings back the release that was deployed last, without building or migrating. Both are refused while nothing was deployed. The list of the application's tasks shows how they ended, as a person has no other record of it.
- **A5.** **Remove** needs the application's short name typed again and its own permission. It first makes a last backup when there is a database; if that backup fails, nothing is removed unless the person asks again without it, as a recorded decision to lose data (backups PRD, B3). Then the containers, database, login, volumes and images go. The record and its history stay. Backups, and the source of the releases they were made under, stay for their retention (backups PRD, G3). The short name is free again only when the removal has finished.
- **A6.** Each application has a **memory limit** for its host (default 512 MB), changed by an administrator. The sum of the limits is shown next to the server's memory. Exceeding it is a warning, not a refusal.
- **A7.** .NET has no sandbox: an application's code can start programs, write files and use the processor as it likes. So its **containers are limited**, and nothing in an upload changes that: no capabilities, no new privileges and no root user; at most 256 processes; one processor by default; a read-only file system, with 256 MB of temporary files in memory that count towards A6, and the key ring's folder as the only lasting place to write; logs of at most 5 files of 10 MB. An application that reaches a limit slows down or restarts; the others do not notice.
- **A8.** PostgreSQL has no size limit per database. The operator **measures** each database and key ring with its report. At 80% of the application's limit (default 5 GB, changed by an administrator) there is a warning; above it the database is switched to read-only until it is smaller or the limit is raised. This stops an accident, not a program that sets out to switch it back; the disk check of `health` is the second line.

### Settings and secrets

- **C1.** An administrator sets and clears settings and secrets by name. A secret is never returned, only whether and when it was set. Every change is in the audit log, without a secret's value.
- **C2.** The **required** settings follow from the modes of A2: for `oidc` the authority, the audience, the web client's id and scopes, and for `single` with `oidc` the first administrator's e-mail address. A deployment with a required setting missing is refused, naming it.
- **C3.** Values the system needs are **generated** and cannot be set by hand: the database password, and for sign-in mode `own` the token signing key. They are part of an export.
- **C4.** Names that the renderer uses itself (connection strings, key ring path, proxy names, the runtime's own variables) are refused as settings and secrets. Names are compared without regard to upper and lower case, because .NET configuration does the same.
- **C5.** A changed value takes effect with the next deployment. The application shows that it has **changes not yet deployed**, and a deployment of the same release (reason `settings`) applies them.
- **C6.** The authority, the web client's id and its scopes are built **into the web project** by the Eolent template, so changing one of them needs a new build. When a release is deployed whose web project was built with other values, the system makes a new release from the same upload and deploys that one. It does not silently keep the old values in the web project.

### Addresses

- **N1.** When the installation has a root domain, each application is reachable at `<short name>.<root domain>`. Without a root domain an application needs a domain of its own.
- **N2.** An administrator adds and removes **own domains**. A domain belongs to one application in the installation.
- **N3.** A new domain is **pending** until the operator has seen that it resolves to this server. Only then is it routed and a certificate requested. A name at or below the installation's root domain is refused. A pending domain says which DNS record is expected, and is checked every 5 minutes for 7 days, then on request.
- **N4.** Every address is served over HTTPS with an automatically renewed certificate. Plain HTTP redirects.
- **N5.** One address is the **primary** one; the others redirect to it. Adding, removing or choosing a domain does not restart the application.
- **N6.** The identity provider must know an `oidc` application's addresses. The system cannot do that for an `Oidc` application (it shows the exact redirect addresses to register, and shows them again when the primary address changes); for a `Hosted` one it registers them itself (S4).

### Hosted sign-in (plan HOSTING-APP-SIGN-IN-PLAN)

- **S1.** An application whose sign-in mode is `Hosted` gets a project and a public web client at the installation's identity provider, in one dedicated organisation, **before** the application row is saved. If the provider is not set up or does not answer, the answer is 503 `Applications.SignIn.Unavailable` and nothing is saved; a row that is refused afterwards (the short name is taken) deletes the project again.
- **S2.** The project is named `app-<application id>`; the call is repeatable (a retry finds the project by that name). The ids are kept on the application and shown as `signInClient` (project id and client id; there is no secret).
- **S3.** The mode `Hosted` is chosen when the application is made; it does not change to or from `Hosted` afterwards (`Applications.SignIn.Fixed`).
- **S4.** The client's redirect address is `https://<host>/callback` and its post-logout address `https://<host>` (no trailing slash), exactly, for every address of the application; its grant types are the authorization code and the refresh token; it is public (no secret) and uses PKCE. Before an address is known a name that cannot resolve stands in (`<short name>.invalid`).

- **S5.** Without a `signInMode` an application is `Hosted` when the installation can make clients, else `Oidc`.
- **S6.** A hosted application's `AUTHENTICATION_AUTHORITY`, `AUTHENTICATION_AUDIENCE` (the project id), `WEB_CLIENT_ID` and `WEB_SCOPE` are written by the system when it is made; they cannot be added, changed or cleared by hand (409 `Applications.Settings.Reserved`), as a setting or a secret.
- **S7.** `ADMINISTRATOR_EMAIL` of a hosted single-organisation application is the `administratorEmail` of the request, else the creator's own address when the token carries it verified; when neither is there it is missing and the first deployment is refused until it is set.

- **S8.** Every minute the Console compares each hosted application's client with the application's addresses (the one under the root domain and every active own domain) and sets the redirect and post-logout addresses of the client when they differ, as exact strings; a provider that does not answer is tried again at the next run.

- **S9.** When a hosted application is removed its project at the identity provider is deleted, and the application's record says when the deletion was confirmed (`SignInClientDeletedAt`); when the provider does not answer the removal still succeeds and the upkeep deletes the project later, retrying until it is confirmed.
- **S10.** A client that is gone at the provider is made again by the upkeep with a new id; the identity settings follow and the application shows an undeployed change (its web project needs a new build).
- **S11.** Every 5 minutes a reconciler compares the customers' organisation at the identity provider with the records of all tenants and alerts (error log and the counter `eolent_signin_reconcile_findings` by kind) on: a project that no application owns, a project that stayed although its deletion was confirmed, an application without a project, and any user or member besides the machine user. It never deletes an orphan itself.

### Uploads

- **U1.** A person with the right uploads one compressed archive for an application. The size limit is a setting (default 200 MB, and 1 GB unpacked).
- **U2.** The archive (`.tar.gz`) is checked **before anything is built**, as data, and **without unpacking it to the disk**: only files and folders, no link of any kind, no device; no absolute path, no parent path, no path twice, upper and lower case being the same; at most 50,000 entries; the limits of U1 counted while reading, not taken from the archive's own header. The code that unpacks it for a build is the same that checked it.
- **U3.** It must be an Eolent application this version can run: `eolent.json` at the root with the stack `dotnet` and the database `postgresql`, the host's project where its name says (`src/<name>.Host`), at least one migration, a lock file when there is a web project, and an Eolent version in the supported range (for now only the version this product is built with, see open question 1). Otherwise it is refused with the reason and what to do.
- **U4.** An archive that contains a file that usually holds secrets (`.env`, private keys, a package configuration with a password, the Git history, the backup folders of the deployment kit) is refused, naming the files. The command line leaves them out; this is the second check.
- **U5.** The same content uploaded twice (same checksum, same application) is stored once.
- **U6.** An upload is kept as long as one of its releases is kept or its source is still needed (R4). One that no kept release needs is deleted when nobody used it for a day. Files that belong to no upload, left by a crash, are deleted after a day too.
- **U7.** The files that decide **how an application is built and exposed are the system's own**, whatever the upload contains: the Dockerfiles and their ignore files, the web server's configuration and start script, the deployment folder, and the package configurations `nuget.config` and `.npmrc`, so that packages come from the public registries. The upload says which of its files are not used, and a deployment says which of them **differed** from the system's, so that nobody looks for the effect of a change that was never used. An application that needs more, such as fonts or a private package source, is not supported yet.
- **U8.** At most 4 uploads are received at once, each for at most 30 minutes, and none when the disk would have less than 1 GB left.

### Releases

- **R1.** A build makes the images of the host and, when there is one, the web project, tagged with the application and the release number. It gets no secret and no runtime setting except those of C6. It uses the files of U7. It has limits: 20 minutes by default, 2 GB of memory, two processors, one build at a time, and a build cache of at most 10 GB. **U7 and the limits do not make it a sandbox**: project files, `package.json` and their packages still run their own commands while building (modules, section 5).
- **R2.** A build that fails changes nothing that runs. The release records a stable failure code and the end of the build log, so that an agent can correct the source and upload again. A build whose task was lost (T5) counts as failed.
- **R3.** A release records its upload, the Eolent version, the digests of its images, and after its first successful deployment the **latest migration** in the database.
- **R4.** The running release, the one that ran before it, the release of a deployment that has not ended and the last 5 built ones (a setting) are kept, with images and source. Older ones lose their images and can no longer be deployed; they keep their record. A clean-up of images that did not succeed is requested again by the next daily run. Their source goes too, unless another module still needs it: `backups` keeps the source of every release that one of its kept backups was made under.

### Deployments

- **D1.** A person with the right deploys an upload or an existing release. Deploying an upload builds it first.
- **D2.** An application has **at most one deployment running and one waiting**. A newer request replaces the waiting one, which becomes `superseded`; a release that was still to be built for it is `cancelled`. Of two requests at the same moment one may be told to try again.
- **D3.** The steps are: **build** (when needed), **backup** (when the release differs from the running one and there is a database), **migrate**, **start**, **confirm**. The progress shows the step. The backup is another module's work: `applications` offers a point where a module can put a task **before** a deployment or a removal, and `backups` uses it. Without such a module the step is skipped.
- **D4.** A failed backup, build or migration stops the deployment while the old version keeps running. Migrations that had already succeeded stay applied, and the deployment says so.
- **D5.** **Confirm** waits until the host reports ready (`/health/ready`, not the engine's answer or the container's health, which are green for a host that cannot serve), at most 5 minutes. If it does not and **no migration was applied**, the previous release is started again and the deployment is `failed` with the note `restored previous`. If a migration was applied, the system does not guess: the new version stays, the deployment is `failed`, and the person decides.
- **D6.** Replacing the version means a short interruption, usually seconds. It is measured and shown with the deployment. There is no promise of zero interruption.
- **D7.** **Rollback** deploys an earlier kept release. When the database's latest migration is the one that release knows (R3), it is allowed at once. When newer migrations have been applied, the person must confirm that they only added things; the confirmation is recorded with the deployment. The system never migrates a database back.
- **D8.** A waiting deployment can be cancelled. A running one can be cancelled until the operator begins to deploy, because until then nothing that runs has changed. While it builds the operator is asked to stop, and the deployment ends when it has; if the build was faster, its release stays and nothing is started. Between the build and the deployment it ends at once, and its release stays too.
- **D9.** Each deployment records its reason (`deploy`, `rollback`, `settings`, `import`), who asked, the release before and after, the times of its steps, the outcome, and the end of its log.
- **D10.** A deployment can be followed until it ends without polling faster than once a second, and its answer is complete for a program: state, step, failure code, log end, address.

### The operator's tasks

- **T1.** Every change on the server is a **task** with a kind, an application and a server. A module stores its own record and the task in one transaction. A person can read the tasks of an application for 30 days, without their instructions.
- **T2.** At most **one task runs per application**. The order is the order of the requests.
- **T3.** A task may require another one to succeed first. If that one fails, is lost or is cancelled, this one is cancelled with the reason.
- **T4.** The operator claims one task at a time per free worker and names its server. Two claims never get the same task. The claim's answer carries the instructions, secrets included, built at that moment from the current records. They are not stored with the task. When they cannot be built (the source is gone, a secret cannot be read), the task fails with that reason and the queue goes on.
- **T5.** A running task sends a heartbeat every 15 seconds. A task without one for 2 minutes is ended as `lost` by a job; time during which the Console itself did not run does not count. A late result of a lost task is refused. The result that ended a task may be sent again, because its answer can get lost.
- **T6.** A lost task is **not repeated by itself**. Its record says that the outcome is unknown, and the next report of the operator (A3) shows what runs. Every instruction is safe to carry out again.
- **T7.** The internal API accepts only the operator's credential, at least 32 characters, configured on both sides and never in the database. Without a configured credential the internal API does not exist (404). The proxy never routes it. The credential goes into a header of its own, `X-Operator-Credential`.
- **T8.** Tasks of other modules use the same rules: the owning module builds the instructions and applies the result.
- **T9.** The operator fetches the source of a build it has claimed from the Console, with its credential and the task's claim token, and nothing else: no other upload, and not after the build has ended. It checks the checksum of the instructions and unpacks the archive with a reader of its own that accepts only files and folders below the target folder, and refuses everything else, whatever the Console has checked before.
- **T10.** The operator reports every 15 seconds what runs (A3): per application the observed state, and for the server its memory, the sum of the limits (A6) and the size of each database (A8). A report is the only way the observed state changes. It carries no log text and no value.
- **T11.** The source of a build is an endpoint of the internal API, `GET /internal/v1/operator/tasks/{taskId}/source`, with the operator's credential (T7) and the claim token in a header of its own, `X-Claim-Token`, never in the address. It answers only while that task is a running build of that claim and streams the stored archive with its checksum in a header. Anything else, another task's token included, is `404`; it never says which part was wrong. It is not a way to read any other upload.
- **T12.** The report is `POST /internal/v1/operator/report`, with the same credential, at most 1 MB: the server, per application its short name and observed state (one of the closed set), the server's total and free memory, the sum of the limits it has started, and per application the size of its database and key ring in bytes. The Console stores only the latest report of a server and for each application its state and time (A3); an application it does not know is named in the answer and ignored, never created, and the rest of the report is stored. The server's numbers are kept in `ServerReport` and an application's state, time and sizes on its own row (the ERD). A report of an older time than the stored one is ignored, and one that is more than 5 minutes ahead of the Console's clock is refused, so that a wrong clock cannot make every later report old. The server's numbers are kept where an application of the report is and in the built-in tenant of a single deployment: a report that names no application of a deployment with many tenants stores nothing. Nothing in it is shown as text to people except the numbers, the closed state and the application's short name, which people know already.
- **T15.** The answer to a report also names, as `readOnly`, the applications whose database is larger than its limit (A8, `databaseMegabytes`), and as `warning` those at 80% or more. The operator switches the databases of the first list to read-only and every other one it has switched back to writable, each time it sees the answer, so that a failed switch is repeated and a raised limit takes effect at the next report. The switch is a setting of the database, and each time it changes the operator ends the open sessions of that database, so that it holds at once and not only for connections made later. It stops an accident, not a program that sets out to undo it.
- **T13.** The operator is a process of its own with one worker: one loop claims, sends the heartbeat (T5) and reports (T10), and it does one task at a time, which runs in a worker that the loop starts and watches. The loop keeps sending heartbeats and reports for as long as the task runs, so that a long build is not taken for lost, and it sees a cancel at once. Its settings are the Console's address, the server's name, a working folder and the name of the variable that holds the credential, never the credential in a file. When the Console cannot be reached it waits 1, 2, 4 … at most 30 seconds and tries again; a result that was not accepted is sent again until it is or the task is lost (T5). A `CancelRequested` in the answer to a heartbeat stops the worker, and the loop reports `Cancelled`. A kind it does not know fails with `Operator.Task.Unsupported` and does not stop the process.
- **T14.** What the operator reports back about a failure is a code in three parts, and a log tail in which every value of the instructions' secrets is replaced by its name before anything leaves the process (C1). The codes of this step are `Operator.Render.Refused` (F3), `Operator.Source.Refused` (a bad archive or checksum, T9), `Operator.Source.Unavailable` and `Operator.Task.Unsupported`. The engine is behind an interface of the operator; its real adapter is B7.

### The renderer

The renderer is the part of the operator that turns a deployment's instructions into the Compose file of the stack. It is the boundary to the server (modules, section 4): the Console may be wrong or hostile, and the renderer must still not be able to start anything outside this section.

- **F1.** The same instructions and the same settings of the server always give the same file, byte for byte. The file is made from typed values and written by a writer that quotes every text. It is never made by filling a template with strings from the instructions.
- **F2.** The file holds a closed set: the services `host`, `web` (only when there is a web image) and `migrate` (in a profile, so that `up` does not start it); one network and one volume for the key ring, both named after the application. Nothing else can be in it: no published port, no other volume or mount, no host path, no device, no other network, no label, no command or entry point of its own, no `privileged`, `pid`, `ipc`, `network_mode` or `cap_add`. The Console cannot ask for any of them, because the instructions have no field for it; an instruction with a field the renderer does not know is refused too, naming the field (`Operator.Render.Refused`).
- **F3.** A name, an image or a number that the renderer writes is checked against its own pattern first, and the task fails with the field's name when it does not match: the short name as in A1; an image only as a digest (`sha256:` and 64 hexadecimal digits) in the repository of this application; the memory between 128 MB and 8 GB; a setting or secret name as in C2 and not reserved (C4); a value of at most 4,000 characters without a control character, a line break included, so that no value can become a second variable of the environment (a key that comes in lines, such as a PEM file, is given as one line, for example in base64). The renderer keeps its own copy of the reserved names and does not take them from the Console; a test compares it with the Console's.
- **F4.** Every container has the limits of A7, written by the renderer and not taken from the instructions except the memory of the host (A6): the user of the base image (never root), no capability, no new privileges, a read-only file system, at most 256 processes, one processor (half for the web container), no swap, temporary files in memory inside the memory limit (256 MB, or half of the limit when that is less; three folders of 16 MB for the web container), logs of at most 5 files of 10 MB, and for the host the key ring's volume as the only place to write. The web container has 128 MB. The migration step has the memory of the host.
- **F5.** **No value is in the file.** Settings and secrets reach the containers through the environment of the stack, which the renderer returns next to the file; the file only names the variables. The connection string, which holds the database password, is one of them. A test checks that no value of a test deployment, secret or not, occurs in the file.
- **F6.** The renderer writes itself what C4 reserves, and nothing else of that: the connection to the shared PostgreSQL (its host, a login and a database named after the application), the key ring's folder, the port of the host (8080), the port of the web container (8080, behind the proxy of the server), and the long names of the settings that have a short one (`AUTHENTICATION_AUTHORITY` is `Authentication__Authority`). Every other setting and secret is passed to the host under its own name. The signing key (`TOKENS_SIGNINGKEY`) is passed only when the sign-in mode is `own`, and the settings of C2 that are not secret (the identity provider, the client of the web project, the administrator) are refused as secrets. A setting that only the web container reads (`WEB_CONNECT_ORIGINS`), and those that are built into the web project (C6), are not passed to the host; without a web image they have no use and are ignored, which is not a refusal, because the same settings stay valid for a release that has one. A deployment without a setting that C2 requires is refused.
- **F7.** The renderer does not connect the application to anything outside its own network. The proxy and the shared PostgreSQL join that network, which is done by the operator when it starts the stack and not by the file, so that no instruction can name another network.

### Logs

- **L1.** A person with the right reads the last lines (at most 1,000) of the host, web or migration container. The Console has no access to the engine, so this is a request that the operator answers, normally within 5 seconds. It does not wait for a running task.
- **L2.** Every secret value of the application is replaced by the secret's name before the text leaves the operator. The Console does the same again before it stores the log of a build or a deployment. The text is deleted after 10 minutes. The audit log records who read which application's logs.

### Newer versions

- **V1.** A daily job reads the latest published Eolent version. An application whose running release is older shows it. The job can be switched off, and nothing is upgraded by itself.

### Concurrency and repeats

- **X1.** A change to an application, setting or domain needs the record's version (`If-Match`); a stale one is refused. Starting, stopping and cancelling need none: they say what is wanted, whatever the record was before. Creating an application or a deployment can be repeated safely with the same idempotency key. An upload needs none: the same content gives the same upload (U5).
- **X2.** Two requests for the same short name or domain cannot both succeed.

## 5. Lifecycles

| Entity | Transitions |
|---|---|
| Application (wanted) | `stopped` (new, nothing deployed) → `running` with the first deployment; `running` ⇄ `stopped`; either → `removed` (final) |
| Application (observed) | `none`, `starting`, `running`, `unhealthy`, `stopped`, `unknown`; set only from the operator's report; `unknown` when there was none for 3 minutes |
| Release | `waiting` → `building` → `built` or `failed`; `waiting` → `cancelled`; `building` → `cancelled`; `built` → `pruned` (R4) |
| Deployment | `waiting` → `running` → `succeeded`, `failed` or `lost`; `waiting` → `cancelled` or `superseded`; `running` → `cancelled` only until the operator begins to deploy (D8) |
| Domain | `pending` → `active`; `active` → `pending` when it no longer resolves here for 24 hours |
| Task | `queued` → `running` → `succeeded`, `failed` or `lost`; `queued` → `cancelled`; `running` → `cancelled` only for a build |

A deployment has up to three tasks: build, backup and the deployment itself. It is `running` from the claim of the first one, so its release can still be `waiting` or `building`; `step` says which. It ends when the last task ends or one fails. Its release is `built` when the build task succeeds and stays so whatever happens later.

## 6. Permissions

| Permission | Allows |
|---|---|
| `Applications.Applications.Read` | read applications, releases, deployments, domains, names of settings |
| `Applications.Applications.Create` | A1 |
| `Applications.Applications.Manage` | name, modes, limits |
| `Applications.Applications.Operate` | start, stop |
| `Applications.Applications.Remove` | A5 |
| `Applications.Deployments.Create` | upload, deploy, roll back, cancel |
| `Applications.Settings.Manage` | C1; also needed to read setting values |
| `Applications.Domains.Manage` | N2, N5 |
| `Applications.Logs.Read` | L1 |

## 7. Events

`applications.application.created`, `.started`, `.stopped`, `.removed`; `applications.release.built`, `.failed`; `applications.deployment.started`, `.succeeded`, `.failed`; `applications.domain.activated`, `.lost`.

A deployment that is `lost` is published as `.failed` with that state. Events carry ids, the short name, the release number, the state and the failure code. They never carry log text, a setting or a person.

## 8. Jobs

| Job | When | What |
|---|---|---|
| `Applications.Tasks.EndLost` | every minute | T5 |
| `Applications.Routing.Reconcile` | every 5 minutes | asks for the table of addresses when it differs from the one asked for last by this process (so after a start, a root domain that was set, an address that changed) |
| `Applications.Domains.Check` | every 5 minutes | asks the operator to check pending domains (N3) and, once an hour, active ones |
| `Applications.Releases.Prune` | daily | R4, U6, and what is older than 30 days: finished tasks and the logs of deployments |
| `Applications.Logs.Clear` | every 10 minutes | L2 |
| `Applications.Versions.Check` | daily | V1 |

## 9. Signing in from the command line

The command line signs a person in at the installation's own identity provider (OAuth device authorization, or the browser with a local address) and sends the access token like the web does. **K1.** An unauthenticated operation of the Console, `GET /api/v1/cli/configuration`, tells it the issuer, the audience, the client id and the scopes; it answers 404 until the installation's operator has set the client (`Applications__Cli__ClientId`), and holds no secret. The command line keeps that sign-in on the computer, in a file in the person's home folder that only they can read (not in the operating system's credential store: a tool started with `dnx` carries no native dependency), and renews it without asking. It must end 30 days after its last use (to be verified with the identity provider in step B8a), which is a setting of the identity provider; the documentation says which one. Disabling the person in the Console stops their deployments within the time the identity module allows (60 seconds at most), whatever the computer still holds. The tokens are never printed, logged or given to a coding agent.

An unattended caller uses a client of the identity provider. The Console issues no keys of its own.

## 10. Out of scope for v1

Deploying from a Git repository; uploading ready images; more than one host instance per application; staging; schedules for deployments; applications that are not built on Eolent; databases on another server.

## 11. Open questions

1. **Supported Eolent versions.** U3 needs a range. The first build supports the version it is built with; how many older ones is decided when the second one is released.
2. **How the operator learns that a migration was applied** (D5). It compares the latest migration before and after the step, as the backup manifest of the deployment kit does. **Confirmed by [the trial](../plans/trial-of-the-engine.md)**, with a new, an empty and a failing migration.

## 12. Enforced by

| Requirement | Check |
|---|---|
| A1, X2, N2 | Unique indexes, and data contract tests with two racing requests |
| D2, T2 | Filtered unique indexes: one running and one waiting deployment, one running task per application |
| T3 to T8, T11, T12 | Tests of the internal API with two claiming operators, a missed heartbeat, a late result, a wrong credential, the source asked with another task's token, after the end and without a token, and a report that names an unknown application or is too large |
| T15, A8 | Tests against a real PostgreSQL: a login reaches only its own database; above its limit a database refuses writes, and takes them again when it is smaller or the limit is raised; the answer to a report names the applications over 100% and at 80% |
| T9, T13, T14 | A test operator against the real Console with a recording engine: the hostile archives of U2 (the same set of archives, built by one helper that both test projects use) are refused by the operator's own reader and leave no file; a lost answer, a cancel, a Console that is down, and a secret in a log |
| U2 to U4 | A test for each kind of bad archive, with archives built by the test, that also checks that no file was left behind |
| A7, F1 to F7, R1 | Golden files of the renderer, a test for each refusal and one that no value is in the file, and on a real server an application and a build that try to exceed each limit |
| C1, C3, L2 | A test that no operation, event, log, audit entry or stored text contains a secret value, including a build that prints one |
| C6, D3 to D7 | Acceptance tests with a recorded engine; one smoke test with a real engine and a generated Eolent application |
| Renderer (modules, section 4) | Golden files, and a test that each field outside the allowlist is refused; an architecture test that the operator uses nothing of the Console but the Contracts |
| K1 | An HTTP test: 404 until the client is set, then the four values, a scope that can be configured, and no other operation opens without a token |
| N1, N3 to N6, A2 to A6, R1 to R4, D1, D8 to D10, L1, U1, U5 to U8, A8, V1, C2, C4, C5, T1, X1 | Service and HTTP tests named after the requirement |
