# AGENTS.md

Guidance for AI coding agents (and humans) working in this solution. It is an application built on [Eolent](https://github.com/eolent/eolent), the open-source modular framework for multi-tenant business applications. The specification, the architecture decisions (ADRs), and the product and data designs (PRDs and ERDs) of Eolent live in that repository; **when this code and the specification disagree, the specification wins.**

## This repository

- **Status:** first build. The plan is [docs/plans/first-build.md](docs/plans/first-build.md). The build journal is [docs/building-on-eolent.md](docs/building-on-eolent.md): add an entry with every change that adds code.
- **Scope:** one team running its own Eolent applications on one server. Read [docs/modules.md](docs/modules.md) first; a feature outside that scope does not belong here.
- **Order of work:** requirements (`docs/prd/`), then data design (`docs/erd/`), then code, then tests that name the requirement they check.
- **Never write** the name of a client, a private host, an internal address or a private plan. The "Leak check" fails a pull request that does. Requirement ids must not start with `O` or `P`.
- **Komodo** is GPL-3.0. Call its HTTP API only; never copy its code or its client types.
- Sign off commits (`git commit -s`).

## Layout

```
EolentHosting.slnx                    the solution
Directory.Build.props             shared settings (warnings are errors: the layer rules are enforced through them)
Directory.Packages.props          every package version, only here; the Eolent packages share one version
src/EolentHosting.Host/               the host: wiring of modules, tenancy, authorization, data, audit, localization
src/EolentHosting.<Module>/           one folder per module, five layer projects each (added with the eolent-module template)
src/EolentHosting.Operator/           the operator, a process of its own (not a module): it uses the Contracts of `Applications` and nothing else of the Console; a program (`dotnet run --project src/EolentHosting.Operator`, settings are `OPERATOR_*` variables); the renderer, its own archive reader and the claim loop are here
src/EolentHosting.Login/             the login page, a platform service and a host of its own (not a module): sign-in by e-mailed code on the identity provider's session API; read docs/login.md before changing it
tests/EolentHosting.Architecture.Tests/   the architecture rules applied to this solution
```

## The `eolent` command line and its MCP server

`eolent module add`, `eolent entity add` and `eolent migrations add` (all with `--dry-run` and `--json`) do the scaffolding; do not copy files by hand. `.mcp.json` registers `eolent mcp`, the development-time MCP server, for agent clients that read it: tools to list the modules and manifests, search the documents, and run those commands. It starts the server with `dnx Eolent.Cli@<the Eolent version of this application> --yes mcp`, so no global tool is needed (the .NET SDK runs it) and the server matches the packages the application builds against; its `env` turns on NuGet's package signature check (`DOTNET_NUGET_SIGNATURE_VERIFICATION=true`), which is otherwise skipped on some platforms, for the download of the tool by `dnx`; the server does not pass the variable on to the programs it starts (restores, builds, tests), which run as they would from your shell. When you raise `EolentVersion` in `Directory.Packages.props`, raise the version in `.mcp.json` and `eolentVersion` in `eolent.json` with it (`eolent.json` at the root marks the stack, `dotnet`, and the Eolent version of this application for tools such as the Claude plugin). When the packages come from a local feed and that version is not on nuget.org, run `eolent mcp` from an installed tool instead. The tool beside each command:

| Command | MCP tool |
|---|---|
| `eolent new <Name> [--tenancy single\|multi] [--auth oidc\|own] [--here] [--web]` | `new_application` (`tenancy`, `auth`; `here`: make the application in the folder the server was started in, which may hold hidden files such as `.git` and the files of a repository (`README`, `LICENSE` and the like, not changed; an existing `README.md` is kept) and nothing else, instead of a subfolder named `<Name>`) |
| `eolent module add <Name> --entity <Entity> [--field ...] [--ui]` | `add_module` (`fields` for the first entity's fields) |
| `eolent entity add <Entity> --module <Module> [--field ...] [--ui]` | `add_entity` |
| `eolent migrations add <Name>` | `add_migration` |
| `eolent migrations apply` | `apply_migrations`, **only** when the server is started with `eolent mcp --allow-database` (off by default: without it the tool is not in the list; ask the person to run the command) |
| `eolent web add` | `add_web_project` |
| `eolent web sync` | `sync_web_client` |

A guide that names a command means the tool beside it, with the same options (`dryRun` is `--dry-run`).

**The kernel's types** (`IGrantStore`, `MapEolentAccess`, `ConflictRetry`, `TenancyOptions.FixedTenantId`, `EolentPreconditions.RetriesOnConflict` ...) are documented too: `search_docs` with the type or member name finds the section of the API reference that the tool ships (`read_doc` returns it), from the version that is installed. The same text is the XML documentation beside each package's assembly (`~/.nuget/packages/eolent.<name>/<version>/lib/<framework>/*.xml`). The reference covers the kernel packages only (`Eolent.Kernel*` and `Eolent.Architecture`), not the module packages or the tool: a type that is not in the results may still exist outside them or need a shorter query, so try the bare type name once before concluding that it is absent, and never write a replacement for a kernel type before that.

**The web kit** (`AuthSession`, `createClientFor`, `parseError`, `useChange`, `useAsk` ... of the `@eolent/*` packages) is documented the same way once the web project's packages are installed (`npm install` in `web/`): `search_docs` with the name finds the section of that package's `README.md` (`read_doc` returns it; the paths are `eolent-docs/kit/<package>.md`). Without the packages installed there is nothing to search, so install them first; the `.d.ts` files in `node_modules/@eolent/*` are the exact signatures.

## Add a module

```bash
dotnet new install Eolent.Templates
dotnet new eolent-module -n Billing --entity Invoice --plural Invoices --prefix EolentHosting --external true
dotnet restore
```

(`eolent module add Billing --entity Invoice --field name:string:required --field total:decimal` does all of this, wires the host and gives the first entity its fields; the MCP tool is `add_module`. `--external true` means a module with the application's own prefix, outside the `Eolent.` namespace: its projects are `EolentHosting.Billing.*` and use the Eolent packages. Without it the module is one of the eolent-dotnet repository itself, with the prefix `Eolent`.)

It creates `src/EolentHosting.Billing/` and `tests/EolentHosting.Billing.Tests/` and adds them to the solution. Then: reference `EolentHosting.Billing` from `src/EolentHosting.Host`, add `using EolentHosting.Billing.Api;`, `modules.AddModule(new BillingModule());` and `app.MapEolentBilling();` to `Program.cs` where it says so, and read the module's own `AGENTS.md`. Commit the `packages.lock.json` files that the restore creates.

Keep a module's `AGENTS.md` within 8 KiB and this file within 22 KiB: some agents (OpenAI Codex) read at most 32 KiB of `AGENTS.md` files together and silently drop the rest. **The file as generated is at most 18 KiB, so at least 4 KiB of the 22 are for your own rules** (the template's CI fails a version that leaves less); put them where an agent reads them first, and a longer reference part into `docs/agents/` beside this guide, named from it and listed in its `llms.txt`.

Write the PRD and the ERD of a module before its code (the hub's `docs/prd/` and `docs/erd/` show how) and name tests after the PRD requirement they check.

## Health, logs and telemetry

`/health/live` (the process answers) and `/health/ready` (the database answers and no migration is pending) need no token and show only a status and reason codes. In Production the console logs JSON (`appsettings.Production.json`) and every line written during a request carries its `TraceId`, the one the problem details quote. Telemetry is off until `OTEL_EXPORTER_OTLP_ENDPOINT` is set (then traces and metrics of requests, outgoing HTTP calls and the database are exported over OTLP; `OTEL_SERVICE_NAME` renames the service).

## Database, migrations and the image

The application owns its migrations. `eolent migrations add Initial` (MCP tool `add_migration`, name `Initial`) writes the first one (it needs the `dotnet-ef` tool; `Microsoft.EntityFrameworkCore.Design` is a design-time reference of the host and the files it writes are generated code to the analyzers); commit them and the `packages.lock.json` files. `eolent migrations apply` (MCP tool `apply_migrations`, only with `eolent mcp --allow-database`) or `dotnet run --project src/EolentHosting.Host -- --migrate` applies them and exits (0 when the schema is current, 1 with the reason). In Development the host applies the migrations itself as soon as there is one and builds the tables from the model while there is none: **a database that the model made cannot be migrated**, drop it once after adding the first migration. The `Dockerfile` builds the image (`docker build -t eolenthosting-host .`; unprivileged user, port 8080, Production). `deploy/compose.yaml` runs the application on one machine (`postgres`, `migrate`, `host` and `caddy`, the only public service), and `deploy/` has the backup, restore and restore-drill scripts. The step by step guide is [DEPLOYMENT.md](DEPLOYMENT.md); the services, `deploy/.env`, `COMPOSE_PROFILES`, the web service and the backup and restore commands are in [docs/agents/deployment.md](docs/agents/deployment.md).

## A host that issues its own tokens

A new application whose accounts are its own (a table of accounts, a password, a token the host signs itself) starts with `eolent new <Name> --auth own`. To change **this** application to its own tokens, follow [docs/agents/own-tokens.md](docs/agents/own-tokens.md) (six steps: authentication, no identity module, the signing key, the first tenant, a development token, the conformance suite).

## The deployment mode

This application is a **single deployment** (hub ADR 0017; `eolent new --tenancy single`, the default): one organisation runs it, and all of its data belongs to one **built-in tenant** whose id is `Eolent:Tenancy:BuiltInTenantId` in `appsettings.json`, generated when the application was made. **Keep that id**: the rows of every tenant-scoped table carry it, so a changed id hides the data written so far (and moving to a multi deployment later keeps it as the first tenant's id). There is no tenants module, no tenant resolution (`X-Eolent-Tenant` and the host name are ignored) and no host principal: every signed-in person is a user of the built-in tenant, and a token needs no `tenant_id` claim (one that names another tenant is refused). Operations meant for host operators answer 404 and are not in the API description. Modules are written as for any Eolent application, tenant-scoped (`ITenantScoped`), so the same code runs in a multi deployment. The application can become one later and keep its data ("From one organisation to many tenants" in [DEPLOYMENT.md](DEPLOYMENT.md)); the other direction is not supported.

## Packages, lock files and the licence list

The `Eolent.*` packages come from nuget.org and the `@eolent/*` web kit from npm, all at this application's Eolent version. **Commit the `packages.lock.json` files** that `dotnet restore` writes (the image restores in locked mode). Packages you build yourself, a restore that fails with `NU1403` and the licence list of what you ship: [docs/agents/packages.md](docs/agents/packages.md).

## Rules (the architecture tests fail a pull request that breaks them)

- A module has five projects: Domain, Contracts, Application, Infrastructure, Api. Layers depend inward only (Domain and Contracts on nothing, Application on Domain and Contracts, Infrastructure on those, Api on Application, Infrastructure and Contracts).
- A module uses another module through its **Contracts** project only, and lists it under `dependencies` in its `module.json` (ADR 0009). Never read another module's tables, never put a foreign key across modules.
- Each layer bans namespaces (Domain: no EF Core, no ASP.NET Core, no HTTP; Application: no EF Core, no ASP.NET Core; and so on): see the `BannedSymbols.txt` files of the `Eolent.Architecture` package. The compiler reports a banned namespace used in an expression as `RS0030`; the architecture tests also check the compiled types.
- A module's data is tenant-scoped (`ITenantScoped`) unless its manifest says otherwise; never write `TenantId` yourself and never bypass the tenant filter.
- Entities that are changed need a version (`IVersioned`) and endpoints that change them check `If-Match`; creating endpoints that may be repeated are idempotent. The module template shows all of it.

## Configure before the host runs

- **Authentication**: set `Authentication:Authority` and `Authentication:Audience` (appsettings or environment) to your identity provider. The host validates its bearer tokens and fails at startup without them. The provider's `sub` can be any string: the identity module maps `(iss, sub)` to the person's principal in the built-in tenant, and the kernel sees the principal's id as `sub`. **The provider needs no tenant claim**: a token with no `tenant_id` is a user of the built-in tenant; one whose `tenant_id` names another tenant, and an agent token, get no access. The claim names are `Identity:Claims` (defaults `iss`, `sub`, `tenant_id`, `email`, `email_verified`, `name`).
- **The tenant** is built in: `Eolent:Tenancy` in `appsettings.json` (`Mode` `Single`, `BuiltInTenantId`, `BuiltInTenantName`, the name the web project's header shows). See "The deployment mode" above.
- **Users and roles**: the identity module keeps them in the database (`/api/v1/users`, `/api/v1/roles`); there are no host operators (`/api/v1/host/...` answers 404). The first administrators come from `Identity:Bootstrap:TenantAdministrators` (a list of e-mail addresses; `ADMINISTRATOR_EMAIL` in the deployment kit): at startup each is **invited** with the administrator role unless a person with that address exists already, so a restart never gives the role back to someone who lost it. The person signs in at the identity provider with that address, **verified**, and is bound to the invitation (an unverified address never binds); later users are invited by an administrator (`POST /api/v1/users`). `Identity:Bootstrap:HostOperators` is refused here. `Identity:AutoProvision` (off in `appsettings.json`, on in `appsettings.Development.json`: it is safe there only because the host accepts the one provider named in `Authentication:Authority`, and in a single deployment **anybody who can sign in at that provider** gets a user, so do not point a development host at a provider that other people can register at) lets a person with a valid token and no invitation in as a user with no role, at most `Identity:AutoProvisionLimitPerMinute` (60) per minute per instance; leave it off in production. **`Identity:Seed` and `Identity:Issuers` are for tests and samples and the host refuses to start with them in Production.** Feature overrides are in memory; settings are kept in the database by the settings module (`/api/v1/settings`, `/api/v1/host-settings`), and a secret setting (`valueType` `secret`) is encrypted with the key ring of `Eolent:DataProtection` and never returned by the API.
- **Database**: `APP_CONNECTION` is the PostgreSQL connection string. The host creates the tables from the model for development; an application owns migrations (`docs/data-layer.md` in the eolent-dotnet repository).

## The web project

`eolent new <Name> --web` (tool `new_application` with `web`; or `eolent web add`, tool `add_web_project`, in an existing application) creates `web/` with `@eolent/web` (run through npx; Node.js 22.18 or later): a Vite and React application on the Eolent kit (`@eolent/*`) that signs the person in at your identity provider (authorization code with PKCE) and shows the modules registered in `web/src/modules/index.ts`. Its typed client comes from the host's OpenAPI description: run `eolent web sync` (tool `sync_web_client`) after changing an endpoint and commit `web/openapi/v1.json`. Screens for an entity: `eolent entity add <Entity> --module <Module> --field name:type ... --ui` (also `module add ... --ui`), then `eolent web sync`, `npm run typecheck` and `npm test` in `web/`. **The platform screens (users, roles, the audit log, tenants) are in it from the start**: do not write your own. The settings, the generated screens and forms, the header and the platform client are in [docs/agents/web-project.md](docs/agents/web-project.md).

**Sign in in production** (the settings of the web project, the public client at your provider, scopes, refresh tokens and their rotation, where the tokens live) and the **known gotchas with identity providers** (JWT access tokens, the audience, `tenant_id`, `email_verified`, invitations): [docs/agents/sign-in.md](docs/agents/sign-in.md). Read it before you connect a provider other than the reference one, or when a sign-in answers 401.

## Run it locally

You need a PostgreSQL database and an identity provider; the quickest is the **reference identity provider** (a local ZITADEL, for local use only). The host runs with `ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/EolentHosting.Host` (listens on http://localhost:5000). The commands, the first sign-in and how to use your own provider: [docs/agents/run-locally.md](docs/agents/run-locally.md).

## Checks

```bash
dotnet format --verify-no-changes   # the layout, usings and naming of .editorconfig (the build fails on layout and naming); `dotnet format` fixes what it reports
dotnet build
dotnet test
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/EolentHosting.Host -- --manifests=check   # manifest operations match the endpoints; needs no database; Development because a Production host refuses the empty signing key
```
