# Building on Eolent

The journal of how this product is built on [Eolent](https://github.com/eolent/eolent). Every change that adds code or scripts adds an entry with three parts; a change of documents only needs none.

- **What Eolent gave for free**
- **What we had to write**
- **Gaps**: what was missing, rough or surprising in Eolent

## Entry 1: the Console's skeleton

- **What Eolent gave for free:** the whole empty application, from `eolent new EolentHosting --tenancy single --web` at Eolent `0.2.0-alpha.9`: sign-in through one OpenID Connect issuer, users, roles, audit, settings and localization, the OpenAPI description, health probes, the migration step, a web project with the platform screens, a deployment kit and the architecture tests. `eolent migrations add Initial` wrote the first migration and `eolent web sync` the typed client.
- **What we had to write:** the CI workflow, the first section of `AGENTS.md`, and the plan. `eolent new --here` refuses a folder that has an `AGENTS.md` or documents already, so the application was generated elsewhere and copied in.
- **Gaps:** `eolent.json` does not say the tenancy mode or the sign-in mode, which this product needs to know about the applications it runs (module map, open question 3). The host started from another folder than its own fails with an error about a missing service (`ITenantDirectory`), because it does not find `appsettings.json`; the message does not point to the cause. Neither is filed yet.
