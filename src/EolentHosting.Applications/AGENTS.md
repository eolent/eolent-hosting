# AGENTS.md: the Applications module

Guidance for AI coding agents (and humans) working on this module. Read the repository's root `AGENTS.md` first; this file only adds what is specific to the module.

## What the module is

A module of an application on Eolent (ADR 0004 layout): a folder `src/EolentHosting.Applications/` with five layer projects (Domain, Contracts, Application, Infrastructure, Api) and the package project that references them, plus `tests/EolentHosting.Applications.Tests/`. Its first entity is `HostedApplication` (tenant-scoped, audited, versioned), with its operations under `/api/v1/applications`, declared in `HostedApplicationEndpoints`; `module.json` is the manifest (permissions, entities, operations) and `ApplicationsModule` registers the module's services.

The module knows what should run on the server and gets it there; people, their coding agents and the operator use it. [PRD](../../docs/prd/applications.md), [ERD](../../docs/erd/applications.md). **The PRD and the ERD come first; the code follows them.**

Rules of this module:

- **A secret's value leaves only in the operator's instructions.** Never put `ValueSecret`, plain or protected, into a response, an event, a log or an exception. The test `C1_C3_no_secret_value_is_in_...` reads every table; keep it.
- **Change a setting or secret only through `ApplicationPartsService`**, which also writes the application's row. Its version is what makes two changes at once safe.
- **A new variable that the renderer sets** goes into the reserved names of `ValueNames` first.
- **Read an uploaded archive only with `SourceArchive`**, also to unpack it for a build. It has no mode without its checks; a second reader could see another archive than the one that was checked.
- **A new kind of refusal** gets a code in `UploadErrors`, a text that says what to do, and a test with a bad archive made in `Archives`.
- **A new kind of task** is a constant in `TaskKinds`, its instructions and result in `OperatorProtocol`, and an `IOperatorTaskHandler`. The handler changes its record only; `OperatorTaskService` saves and ends what depended on it. `StartAsync` refuses with an `EolentException`, and must check again what was checked at the request.
- **Request a task with `IOperatorTasks.RequestAsync` before the commit of the record it is for**, never after it.
- **The operator's calls have no tenant.** `OperatorDispatcher` takes it from the task's row. The four queries across tenants are in `AcrossTenants`, return ids and short names only, and stay the only ones (the fourth finds whose the applications of a report are).
- **What the operator reports** (T10, T12) changes the observed state, its time and the two sizes of an application, and the server's numbers, and nothing else; the source of a build (T11) goes only to the claim of a running build, and everything else is `404` without a reason.
- **A log is stored only after `SecretText.CleanAsync`.**
- `ManifestOperationsTests` needs no database; the API tests start a PostgreSQL in Docker.

## Layout

| Project | Holds | May use |
|---|---|---|
| `EolentHosting.Applications.Domain` | entities and their rules | the kernel |
| `EolentHosting.Applications.Contracts` | what other modules may use: lookups and events | nothing |
| `EolentHosting.Applications.Application` | use cases, validators, store interfaces | Domain, Contracts, the kernel |
| `EolentHosting.Applications.Infrastructure` | the EF Core model and stores | Application, Domain, Contracts |
| `EolentHosting.Applications.Api` | `module.json`, `ApplicationsModule`, endpoints | Application, Infrastructure, Contracts |
| `EolentHosting.Applications` | the package that references the layers | |

Architecture tests (`tests/Eolent.Architecture.Tests`) and the banned-API analyzer fail a build that breaks these rules. Another module is used through its `Contracts` project only, and only if `module.json` lists it under `dependencies` (ADR 0009).

## How to add things (do it in this order)

1. **A property of an entity**: Domain (the property), Infrastructure (`HostedApplicationModel`: type, length, index), Application (the validator and the DTOs), Api (the response record and the endpoint). Update the PRD requirement and the ERD first.
2. **A new entity**: run `eolent entity add <Entity> --module Applications --field name:string:required ...` (MCP tool `add_entity`; it writes the files of all layers, the registration, the endpoint mapping, the permissions and the manifest, and runs the tests; `--dry-run` shows the steps; `--json` for an agent), then `eolent migrations add <Name>` (MCP tool `add_migration`). A field that takes one of a fixed list the code relies on (a status) is `--field 'status:string:values=Open|InProgress|Closed:default=Open'`: the server refuses another code and a create without it takes the default. Renaming or removing such a value needs a migration that updates the rows. A list a tenant manages (a category, a priority) is an entity of its own with a reference to it instead. Every entity also gets API tests (`<Entity>ApiTests`) over the module's test host (`tests/EolentHosting.Applications.Tests/ApplicationsApiHost.cs`: the module in a real pipeline with two tenants, an administrator in each and a user with no grants): tenant B can neither read, list nor change a row of tenant A, a person without the permission is refused, and a reference to a row of another tenant is refused. The entity name in `module.json` must match the class name; a tenant-scoped entity must implement `ITenantScoped`.
3. **An operation**: declare it once with `EolentOperation` in `HostedApplicationEndpoints`, add its permission to `module.json`, then run the module's tests with `EOLENT_UPDATE_MANIFESTS=1` (they rewrite `operations`), build, and run them again.
4. **An event**: add it to `module.json` (`events`, direction `publishes`, with `entity`), and create it through `IOutbox.Publish` inside the use case so it is saved with the change.
5. **A permission or feature**: only in `module.json`, with the module's PascalCase prefix; check it with `RequirePermission` on the endpoint.
6. **A background job**: run `eolent job add Applications <Name> [--cron "<fields>" --time-zone <zone> --calendar workingDays:CZ] [--tenancy host]` (MCP tool `add_job`): it writes the job's class in the Application layer, registers it and adds it and its run permission to `module.json`. Write the work in the class through the module's services and the unit of work, safe to run again for the same occurrence (an interrupted attempt runs again); a `perTenant` job gets its tenant from the scheduler and never loops over tenants. The host needs the jobs module (`AddEolentJobs()`, `MapEolentJobs()`).

## Rules that are easy to break

- Never use `Guid.NewGuid()` for an entity or an event; use `IIdGenerator`.
- Never write `TenantId` yourself, and never use `IgnoreQueryFilters()` outside tests (the Infrastructure layer bans it).
- Never set `Version` yourself; the data layer does. A change endpoint must call `CheckIfMatch` before it looks at the body.
- Do not reference another module's tables, entities or Infrastructure. Use its `Contracts` lookups, and keep only its ids in your tables.
- A document that must not change after it is issued takes a snapshot of what it needs from other modules (ADR 0009, rule 4).
- The module ships no migrations: the application owns them (`docs/data-layer.md`).

## What the platform does for you (so you do not write it again)

- **Idempotency**: `.Idempotent()` on an endpoint makes the platform read the `Idempotency-Key`, replay the stored response for a repeat, and refuse a reused key with another body. The claim is saved in the same transaction as the work, which is why a use case must save through `IUnitOfWork.CommitAsync`: an idempotent endpoint whose use case saves any other way is not protected (the platform logs a warning).
- **Concurrency**: `.RequiresIfMatch()` and `.EmitsETag()` declare the contract; the endpoint calls `CheckIfMatch` and `SetETag`, the data layer sets `Version`.
- **Tenant isolation, audit and the outbox** come from the data layer and the unit of work.

## Tests

`dotnet test tests/EolentHosting.Applications.Tests`. Docker must run: the API tests (`ApplicationsApiTests`) share one PostgreSQL and each has a database of its own; `NamesTests` has the rules that need none. Name each test after the PRD requirement it checks.
