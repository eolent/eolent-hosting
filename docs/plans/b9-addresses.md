# B9: addresses, certificates and redirects (N1 to N6)

Written 2026-12-17, with the first real server running. Three slices, each with its own pull request.

## The design in four lines

1. **The Console decides, the operator does.** The Console makes the whole table of addresses (`RoutingInstructions`: host, application, upstream `web` or `host`, and the primary address a host only redirects to) **when the operator claims the task**, so a task that runs late is still right. The operator turns the table into a Caddyfile and gives it to the proxy's admin API (`POST /load`). A table that the proxy refuses fails the task; the proxy keeps what it had.
2. **One task kind per job.** `routing.apply` (the table) and `domains.check` (does an own domain lead to this server). Both are ordinary tasks of the queue (T1 to T8): they are claimed, serialized per application, and visible in the list of an application's tasks.
3. **When it is requested.** A routing task is requested when an application's deployment, start, stop or removal ends and when an own domain is removed or becomes active; a waiting one is enough (it builds the table at the claim). A check is requested when an own domain is added and every 5 minutes (job `Applications.Domains.Check`) for the domains that are pending and still inside their 7 days (N3).
4. **The address of an application** is `<short name>.<root domain>` (N1) plus its active own domains (N2, N3). The primary address is the chosen own domain; without one the address under the root domain; without a root domain the first own domain (N5). All others redirect to it with 308.

## Slices

| | What | Done when |
|---|---|---|
| **B9a** | The Console half: the two kinds, the table (`RoutingHandler.Table`), the check handler that makes a domain active, the triggers, the 5-minute job | the table of a running application, an active own domain, the redirects to the primary one and the check that activates a domain are tested; the queue's other tests are unchanged |
| **B9b** | The operator half: DNS check of a host against the server's own addresses (`OPERATOR_SERVER_ADDRESSES`, A and AAAA), the Caddyfile from the table, the call to the admin API (`OPERATOR_PROXY_ADMIN`), a network alias `<application>-<host or web>` so that the proxy reaches a container by name | the same table gives the same Caddyfile; a bad host name or application name never reaches it; a refused file fails the task |
| **B9c** | The server: the proxy gets the admin API on the loopback address only, `--resume`, and joins the applications' network; the Console moves behind the proxy too; a real certificate for an address under the root domain and for an own domain | a deployed test application answers on HTTPS at its address with a valid certificate; an own domain gets one after its DNS record is set |

## Decisions

- **Certificates:** the proxy asks for one per host name (HTTP-01), as soon as a host is in the table. A wildcard certificate (DNS-01) needs a DNS provider's API; it is not needed while the number of applications is small, and a later step can add it without changing the table.
- **Not in this plan:** the choice of a primary own domain by a person (the table already honours `isPrimary`; the endpoint comes with B11's screens), the hourly look at active domains and their return to pending after 24 hours (N3, later in B9), and what to register at the identity provider (N6: the addresses are shown by the screens, B11).
- **The per-application network (PRD F7)** is not part of B9: the proxy reaches applications through the one shared network of the trial until the helper that joins networks exists (see `TRIAL.md`).

## Rules the table relies on

- The Console is a single deployment: one tenant owns the whole server, so the table of a routing task is the server's whole table. A multi deployment would have to build it across tenants first.
- The operator runs one task at a time, so applies happen in claim order and a table made at claim time is never overwritten by an older one. An operator that ran tasks at the same time would need an order of its own.

