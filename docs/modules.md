# Modules and design

- **Status:** Draft, written before the application exists
- **Date:** 2026-12-15
- **Related:** [PRDs](prd/README.md), [ERDs](erd/README.md)

This page says what the product is made of, what each module owns, how the parts use each other, and what protects the server. Every PRD and ERD refers to it. The rules for modules are Eolent's ([module author guide](https://github.com/eolent/eolent/blob/main/docs/module-author-guide.md), [ADR 0009](https://github.com/eolent/eolent/blob/main/docs/adr/0009-cross-module-references.md)).

## 1. Scope

**One team runs its own Eolent applications on one server.** Everyone who may deploy is trusted with the server's resources. A feature belongs here when such a team needs it to run its applications properly.

An application can be brought in from an export and taken out as one, complete, at any time. An export also starts without this product.

## 2. The parts

```mermaid
flowchart LR
    CLI[eolent command line<br/>or coding agent] -->|HTTPS| C
    B[Browser] -->|HTTPS| C
    subgraph Server
        C[Console<br/>web and API, PostgreSQL]
        W[Operator<br/>worker process]
        K[Container engine<br/>Komodo]
        X[Reverse proxy]
        D[(Shared PostgreSQL<br/>of the applications)]
        A[Applications]
    end
    W -->|internal API| C
    W -->|HTTP API| K
    W --> D
    K --> A
    K --> X
    A --> D
```

| Part | What it does | What it can reach |
|---|---|---|
| **Console** | An Eolent application (.NET API, React web, its own PostgreSQL). Records what should run, who may do what, and what happened | Its own database. **Not** the engine, the server or the applications' databases |
| **Operator** | A separate process without a public address. Asks the Console for work, does it, reports the result | The internal API, the engine, the administrator login of the shared PostgreSQL, the backup storage |
| **Backup timer of the Console** | A scheduled task of the server itself, installed by the setup scripts. Backs up the Console ([backups PRD](prd/backups.md), B9) and leaves a small result file that the operator passes on | The Console's database, key ring and uploads, read only; its own storage credential. No network port and no caller: nothing can ask it for anything |
| **Engine** | Komodo, a separate GPL-3.0 program, installed unmodified and called over its HTTP API | The container runtime |
| **Builder** | A container of its own with a limit on memory and processors, in which uploads are built. It is **privileged**, because the build tool needs that, and is made once by the setup scripts; it runs the team's own code | The internet, to fetch packages. It gets no secret and no container socket. Firewall rules **must** keep it from the engine's API, the databases and the metadata service; not yet tested on a server |
| **Reverse proxy** | The only public ports (80 and 443). Certificates | The Console's web and the applications' web containers |
| **Shared PostgreSQL** | One database and one login per application | The applications and the operator |

## 3. The modules

Three modules run in the Console. The kernel and platform modules of Eolent give the rest: sign-in, roles, settings and secrets, jobs, audit, events, webhooks, localization.

| Module | What it is for | Owns | Depends on |
|---|---|---|---|
| **applications** | What runs here: applications, their settings and addresses, uploads, releases, deployments. Also the **task queue** through which everything reaches the operator | Application, ApplicationSetting, ApplicationSecret, Domain, SourceUpload, Release, Deployment, OperatorTask, LogRequest | nothing here |
| **backups** | Copies that are proven to restore, and moving an application in or out | Backup, RestoreDrill, Restore, Export, Import | `applications`, through its Contracts |
| **health** | Knowing that something is wrong before the users say so | Check, Problem, OperatorReport | `applications` and `backups`, through their Contracts |

**Why three.** They change for different reasons. `applications` can be built and used alone. `backups` holds the most dangerous operations and the strictest rights. `health` only reads.

**Why one task queue, in `applications`.** A deployment and a restore of the same application must never run together. One queue with one rule (at most one running task per application, enforced by the database) is simpler and safer than locks between modules. `backups` puts its work in the same queue through Contracts.

### How the modules use each other

- No foreign keys across modules; an `<entity>Id` column instead (ADR 0009).
- Reads go through Contracts. What a record must keep is copied into it (an application's name in a backup).
- Two Contracts of `applications` matter most:
  - **Request a task** for an application: a kind, the id of the requesting record, and optionally another task that must succeed first.
  - **Handle a task kind**: the module that owns the kind builds the instructions when the operator claims the task, and applies the result when it ends.
- Events carry ids and states, never secrets, names of people or log text.

## 4. Console and operator

1. A person or a job asks for something. The module stores the record and a queued task in one transaction.
2. The operator asks for work over the internal API and gets one task with its instructions.
3. It carries the task out and sends a heartbeat while it runs.
4. It reports the result. The owning module updates its record and publishes its event, in the same transaction that ends the task.

The exact rules are in the [applications PRD](prd/applications.md), T1 to T8.

**The operator does not trust the Console with the server.** Instructions are a closed set of named fields (an application's name, image tags, settings, limits), never Compose text, a shell command or a path. The operator renders the Compose file itself from an allowlist of settings and refuses everything else. So a fault in the Console can do to applications what its users can do, but cannot start a privileged container or read the server's files.

**What is left.** The Console holds the applications' secrets, encrypted, and can request their removal. Whoever controls the Console completely controls the applications. That is why removal and restore ask for the name, have their own permission, and why copies of the backups should be where the Console and the server cannot delete them ([backups PRD](prd/backups.md), B7).

## 5. Security model

| Boundary | Protected by |
|---|---|
| Internet to server | The proxy's two ports are the only published ones. The internal API and the engine are not routed. Access by SSH is the server owner's |
| Console to server | Section 4 |
| Application to server | No privileged container, host path, engine socket or host network; a non-root user; a read-only file system; limits on memory, processor, processes, temporary files and logs (applications PRD, A7). .NET itself limits nothing |
| Application to application | A network per application; its own database and login; no shared volumes |
| Application to operator, engine, metadata service | Firewall rules of the setup scripts; only the shared PostgreSQL is reachable inside |
| Building an upload | With the system's own Dockerfiles and package sources (applications PRD, U7). Still runs the team's own code with network access to fetch packages, with limits on memory and time, and without any secret. The limit on memory needs a builder of its own, and a firewall rule must keep a build from the engine's API, which is not yet tested on a server ([trial](plans/trial-of-the-engine.md)). Because the builder is privileged, code that breaks out of a build step could reach the whole server. **It is not a sandbox for code from strangers** |
| Secrets | Stored with Eolent's secret protector, one purpose per record ([ADR 0026](https://github.com/eolent/eolent/blob/main/docs/adr/0026-secrets-that-belong-to-a-record.md)); never returned by an API, logged or put in an event |

## 6. Roles

| Role | Who | Gets |
|---|---|---|
| **viewer** | Anyone in the team who looks | Read applications, deployments, backups, health |
| **deployer** | Developers and their agents | Viewer, plus upload, deploy, roll back, start, stop, read logs, make a backup |
| **administrator** | Who runs the server | Everything, with settings and secrets, domains, removal, restore, export and import |

The modules declare the permissions; the roles are only bundles.

## 7. Outside the modules

- **The deployment API** that the `eolent` command line calls is the public API of `applications`. The command itself lives with Eolent.
- **The renderer** is pure code in the operator: instructions in, Compose text out. It renders the one shape of an Eolent application (host, migration step, web) and is tested with golden files.
- **The engine adapter** is one interface in the operator with one implementation, for Komodo. Its client is written from Komodo's API documentation. The first pull request that adds it shows that no Komodo code is in it.
- **The server setup scripts** turn an Ubuntu server into a host: container runtime, firewall rules, engine, proxy, shared PostgreSQL.
- **The replaceable points** have one simple implementation here and are ordinary interfaces: the rule whether a deployment may start, the choice of server for an application (here always `main`), the builder (here on the same server), and the resource profile (here one set of limits).

## 8. Tenancy

The modules are tenant-scoped like every Eolent module, and an installation runs in Eolent's single-tenant mode: every row belongs to the built-in tenant and nobody sees a tenant. The internal API has no tenant of its own; it takes the tenant from the task.

## 9. What is not here

More than one server, applications of other teams, staging with promotion, previews of pull requests, automatic upgrades, metrics history, log search. Databases other than PostgreSQL, and Eolent applications on the Kotlin backend, may come later.

## 10. Open questions across modules

1. **Building through the engine.** **Settled by [the trial](plans/trial-of-the-engine.md):** Komodo builds from the folder the operator unpacked, so the operator needs no access to the container runtime.
2. **Two proxies in a row.** An application's web container has its own proxy for the static files and the API. **Settled by the same trial:** it has to trust the private ranges, which needs a small change in Eolent's template. Nothing in Eolent reads these headers today, so it does not block.
3. **What an upload says about itself.** `eolent.json` names the stack, the Eolent version and the database, but not the tenancy mode or the sign-in mode, which decide the required settings. Until Eolent adds them, the person states them when creating the application (applications PRD, A2).
