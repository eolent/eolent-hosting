# Plan: the first build

- **Status:** In progress
- **Date:** 2026-12-15
- **Goal:** a generated Eolent application is uploaded, built, migrated and started on one server, gets its address with a certificate, and can be rolled back.
- **Builds on:** the [module map](../modules.md), the PRD and ERD of [`applications`](../prd/applications.md). `backups` and `health` follow in their own plans.

## Steps

One pull request each; the next starts when the one before is merged, except where "after" says otherwise.

| Step | Content | Done when | After |
|---|---|---|---|
| **B1** | The Console generated from the Eolent template (single tenant, web project), with CI | it builds, migrates on PostgreSQL, answers ready, refuses a call without a token | — |
| **B2** | **The trial** of the open questions in the module map, section 10, on a real engine. Findings are written into the module map; no product code | the three questions below have an answer | — |
| **B3** | Application, settings, secrets, domains: rules, API, data (A1 to A3, A6, C1 to C5, N1, N2, X1, X2). **Done** | an application can be described completely; no secret comes back from any operation | B1 |
| **B4** | Uploads: receiving, storing and checking an archive (U1 to U5, U8), and which of its files will not be used (U7). **Done** | every kind of bad archive is refused and leaves no file behind | B3 |
| **B5** | The task queue and the internal API (T1 to T8), with releases and deployments as records (R1 to R4, D1, D2, D8 to D10), deleting uploads no release needs (U6), and start and stop (A4), which are tasks. **Done** | two test operators never get the same task; a lost one is ended; a late result is refused | B3 |
| **B6a** | The **renderer** (F1 to F7) in the operator's project, with golden files, and its own review for security. **Done** | instructions become a Compose file and the environment next to it; each field outside the allowlist is refused; every container has the limits of A7; no value is in the file | B2, B5 |
| **B6b1** | The Console's half (a migration adds `ServerReport` and the sizes of an application): the **source endpoint** (T9, T11) and the **report endpoint** with what it stores (T10, T12), and the observed state and sizes shown to people (A3, A6, A8). Test data from a fake operator. **Done** | the source of a build comes only to the operator that holds its running task, and never after the task ended; a report changes the observed state and nothing else; a report that names an unknown application is stored without it and the answer names it; a state outside the closed set or a body over 1 MB is refused; the server's memory is shown next to the sum of the limits and each database's size next to its limit (the switch to read-only is B7) | B6a |
| **B6b2** | The operator **process** (T13, T14): the Operator project becomes a program with a claim loop, heartbeat, report, its own safe unpacker and the engine behind an interface that a test fills with a recording fake. **Done** | a test operator against the real Console claims, heartbeats, fetches and unpacks the source of a build, renders a deployment and reports; a bad archive, a wrong checksum and a refused render each fail the task with their own code (`Operator.Source.Refused`, `Operator.Render.Refused`, tested against the constants); a cancel stops it; a lost answer is repeated; no log line or reported text contains a secret value | B6b1 |
| **B7a** | The application's **database and login** in the operator (A5, A8): make them idempotently with a generated password, change the password, measure the size of each database and key ring, switch a database to read-only above its limit and back, drop them. The Console's answer to a report names the databases above their limit (T12). **Done** | against a real PostgreSQL: a second run changes nothing, a login reaches only its own database, a database above its limit refuses writes and takes them again when it is smaller or the limit is raised, and a removed application leaves neither database nor login | B6b2 |
| **B7b1** | The Komodo client (`KomodoClient`, one method per call of [the wire notes](komodo-wire.md)) and the first half of `KomodoEngine` (the operator's `IEngine`): build with the builder of its own and the unpacked folder (R1), read the digest from the log, cancel, start, stop, prune, observe what runs. Calls go to the HTTP API only. **Done** | every call the adapter makes has a recorded request that a test compares with the wire notes; a failed build returns the compiler's output and a cancelled one ends `Cancelled`; `skip_secret_interp` is on in everything it sends; no Komodo code or client type is in the repository | B7a |
| **B7b2** | The second half: **deploy** (the migration as a step of its own, the latest migration read from the database before and after, start, confirm through `/health/ready`, restore the previous release when no migration was applied, D5 to D7). **Done** | a migration that applied is reported as such; a failing one leaves the old version answering; a host that answers 503 is not confirmed; the environment reaches the container unchanged for values with quotes, spaces and `$` | B7b1 |
| **B7c** | The **server setup scripts**, in the private deployment repository (container runtime, firewall rules, the builder with its limits, engine, proxy, shared PostgreSQL, the operator's service and the Console's backup timer), and the trial of what depends on a real server (the list at the end of the trial document) The scripts are written (private repository, pull request open); **not yet run on a server**: that run and the trial are the open part. | on a fresh Ubuntu server the scripts bring up the engine, the proxy and the database; an application and a build that try to exceed each limit slow nobody else; a build and an application cannot reach the engine's API; the trial's numbers are repeated there | B7b2 |
| **B8** | The whole deployment: build with the system's own files (U7), migrate, start, confirm, roll back; start, stop, remove (D3 to D7, A5) **Done** (A5 remove #26, D7 confirmation and U7 storage #27, U7 system files #25; acceptance through the operator process tests with a stand-in engine). Every engine call is checked only against a stand-in that answers as the engine's documentation says (the wire notes mark what a real run has to confirm; the removal calls are the least certain); the backup before a removal (D3) waits for the backups module. | the acceptance tests of the PRD pass with a recorded engine | B4, B7a, B7b1, B7b2 |
| **B8a** | `login` and `deploy` of the `eolent` command line and its tool server, in the Eolent repository: pack the folder without secrets and local databases, upload, follow, return the address or the build error | a coding agent on a laptop puts an application online and repairs a failed build without help | B8 |
| **B9** | Addresses: checking a domain, routing, certificates, redirects (N3 to N6). Plan: [b9-addresses.md](b9-addresses.md), three slices: **B9a** the Console half (**done**), **B9b** the operator half (**done**), **B9c** the server | an own domain gets a certificate on a real server | B8 |
| **B10** | Logs (L1, L2) with the `logs` command of the command line and its tool server, and the notice of newer Eolent versions (V1) | a secret printed by an application does not reach the Console | B8 |
| **B11** | The screens: applications, a deployment followed live, settings, domains | a person does everything above without the API | B8 |
| **B12** | One end-to-end check in CI with a real engine: generate an application, upload, deploy, change, deploy, roll back | it runs every night | B9, B11 |

The step "backup" of a deployment (D3) is skipped until the `backups` module exists. The Console says so on every deployment that applies a migration, and the first release waits for it.

The other half of R4 is missing too: `backups` keeps the source of releases that its kept backups were made under, but the daily clean-up asks no other module before it deletes a source. The plan of `backups` has to add that question to the Contracts of `applications` before its first backup is kept.

## The trial (B2)

**Done on 2026-12-15**; the answers, the numbers and what is left for a real server are in [the trial of the engine](trial-of-the-engine.md).

| Question | What is tried | If the answer is no |
|---|---|---|
| Can the engine build from a folder that holds an unpacked upload, with no Git repository, no secret, and a limit on time and memory? | A generated application, unpacked by hand, built by Komodo into tagged images | The operator starts the builder itself. It would then need access to the container runtime, so the module map's table of what each part can reach changes and is reviewed first |
| Do the client's address and `https` arrive correctly through two proxies? | The application's web container behind the outer proxy; the application's audit log and links | The outer proxy routes `/api` straight to the host |
| How does the operator know that a migration was applied? | The latest migration is read before and after the migration step, with additive, failing and empty migrations | The migration step reports it itself, which is a change in Eolent |

The trial also measures memory and build time of one generated application, idle and building, because the limits of A6 and R1 are guesses.

## Choices made here

- **Two processes, one repository.** The Console is `src/EolentHosting.Host`, the operator will be `src/EolentHosting.Operator`. They share the types of the internal API, which are in the Contracts project of `applications`: the layer rules of Eolent do not let a module use a project that is no layer of it. An architecture test will forbid the operator to reference anything else of a module, and the Console to reference the engine client.
- **The name `EolentHosting`** is a working name in projects and namespaces. Renaming it before the first release is mechanical; after it, it is a breaking change.
- **PostgreSQL only**, for the Console and for the applications.

## Risks

- **Komodo's behaviour differs from its documentation.** B2 comes early for that reason, and everything above the adapter runs against a recorded engine in tests.
- **The renderer is the boundary to the server.** It gets its own review for security when B6a is ready, apart from the normal one.
- **The operator holds the key to the servers.** It is the one process that must not trust the Console: it unpacks with its own reader, checks every digest, name and value before it writes anything (B6a) and sends no secret back (B6b2).
- **Unpacking archives** is a known source of holes. B4 treats an archive as hostile although the team is trusted.
