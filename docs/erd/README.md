# Data designs (ERDs)

An ERD states the tables of a module, their types and keys, and which rules the database enforces and which it cannot. The requirement ids in it refer to the module's [PRD](../prd/README.md).

| ERD | Module | Status |
|---|---|---|
| [Applications](applications.md) | `applications` | Draft |
| [Backups](backups.md) | `backups` | Draft |
| [Health](health.md) | `health` | Draft |

## Conventions of every table

The ERDs list only a table's own columns. Every table also has:

| Column | Type | Meaning |
|---|---|---|
| `id` | uuid | Primary key, time-ordered (version 7) |
| `tenantId` | uuid | The tenant. Part of every unique index and of every foreign key inside the module |
| `createdAt`, `updatedAt` | timestamp (UTC) | Maintained by the platform |
| `version` | text | Concurrency token, only where the ERD says *versioned*; compared with `If-Match` |

- *Foreign key to X* means `<x>Id` to X `id`. Where both rows belong to an application, the key also contains `applicationId`, and the ERD writes it out. The tenant is **not** part of a foreign key, although the ERDs wrote it so at first: the platform sets `tenantId` only while it saves, and a key must be known before. The row a reference points at is always loaded through the platform's tenant filter first, so one of another tenant is not found.
- Codes such as states and modes are written in lower case in these documents. The database and the API have them with a capital first letter (`Running`, `Single`), as Eolent does for fixed lists.
- There are no foreign keys to another module (ADR 0009); such a column says which module it points into.
- `requestedBySubject` is the identity's subject of the person; null means a job asked. Names of people are not stored.
- Idempotency keys and their first answers are kept by the Eolent platform, not by these tables.
- Text that comes from the engine, a build or a log has every secret value of the application replaced by the secret's name **before it is stored**.
- A *protected* column holds a secret written with the platform's secret protector under a purpose that names the module, entity, property and row ([ADR 0026](https://github.com/eolent/eolent/blob/main/docs/adr/0026-secrets-that-belong-to-a-record.md)). It is registered for re-encryption and listed in the entity's `sensitiveProperties`.
