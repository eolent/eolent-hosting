# Building on Eolent

The journal of how this product is built on [Eolent](https://github.com/eolent/eolent). Every change that adds code or scripts adds an entry with three parts; a change of documents only needs none.

- **What Eolent gave for free**
- **What we had to write**
- **Gaps**: what was missing, rough or surprising in Eolent

## Entry 1: the Console's skeleton

- **What Eolent gave for free:** the whole empty application, from `eolent new EolentHosting --tenancy single --web` at Eolent `0.2.0-alpha.9`: sign-in through one OpenID Connect issuer, users, roles, audit, settings and localization, the OpenAPI description, health probes, the migration step, a web project with the platform screens, a deployment kit and the architecture tests. `eolent migrations add Initial` wrote the first migration and `eolent web sync` the typed client.
- **What we had to write:** the CI workflow, the first section of `AGENTS.md`, and the plan. `eolent new --here` refuses a folder that has an `AGENTS.md` or documents already, so the application was generated elsewhere and copied in.
- **Gaps:** `eolent.json` does not say the tenancy mode or the sign-in mode, which this product needs to know about the applications it runs (module map, open question 3). The host started from another folder than its own fails with an error about a missing service (`ITenantDirectory`), because it does not find `appsettings.json`; the message does not point to the cause. Neither is filed yet.

## Entry 2: applications, settings, secrets, domains

- **What Eolent gave for free:** the module's five layers, the first entity with list, paging, search and version checks, permissions, the audit log with secrets left out, idempotent creation, the outbox, per-record encryption with key rotation (`RecordSecret`), typed error codes with texts, the OpenAPI description and the typed web client, and a PostgreSQL per test.
- **What we had to write:** the rules of the requirements, the nested addresses (`/applications/{id}/settings`), the constraints of the tables, and the tests. The generated tests were replaced by tests on PostgreSQL, because most rules here are about two requests at once.
- **Gaps**, none filed yet:
  - `eolent module add Applications --entity Application` generates code that does not compile, because `Application` is also the name of a layer; `Domain` would be the same. The command should refuse such names.
  - A foreign key cannot contain the tenant, because `TenantId` is set only while saving, so the database itself does not refuse a reference to another tenant's row.
  - `eolent entity add` makes only top-level addresses; a part that exists only with its parent is written by hand.
  - The generator names the id in the address `hostedapplicationId`, all in lower case after the first word.
