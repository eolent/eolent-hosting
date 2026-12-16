# The trial of the engine (B2)

Done on 2026-12-15 with Komodo 2.4.0 and a generated Eolent 0.2.0-alpha.9 application with one module and a web project. It ran on a laptop (Docker Desktop, Docker 29, arm64), in containers of its own that were removed afterwards. **What depends on the server has to be repeated on Ubuntu** (last section).

## Answers

| Question | Answer |
|---|---|
| Does the engine build from an unpacked upload, without Git? | **Yes.** A build with `files_on_host` and an absolute `build_path` below Periphery's root directory built both images. The operator needs no access to the container runtime |
| Do the client's address and `https` pass two proxies? | **Not as generated.** The application's own proxy discards what the outer one says: the host sees `http` and the outer proxy's address. When the inner proxy trusts the private ranges, `https` and the whole chain arrive, and a forged header of the client is still dropped by the outer proxy |
| How does the operator know that a migration was applied? | **By reading the latest id and the number of rows of `public.__eolent_migrations` before and after the step.** Right for a new migration, for none and for a failing one |

## Building

- **The release number is the major version** of the Komodo build; the image is then `<name>:<number>` (Komodo also adds `<number>.0` and `<number>.0.0`). Automatic increment is off.
- **A failed build** returns the compiler's output in the log of the update, which is what an agent needs.
- **Cancelling works**: an endless build stopped about a second after `CancelBuild`. The time limit of R1 is therefore the operator's own clock and this call.
- **`--memory` on the build has no effect** with the default builder: a step that wanted 400 MB under a limit of 150 MB finished. A **builder of its own** (`docker-container` driver) with a limit on memory and processors does hold: a process that wanted more was killed. The build names it with `--builder` and `--load`. That builder is a privileged container, made once by the setup scripts; applications never are.
- **A build sees no secret of the engine** and no container socket. But Komodo replaces `[[NAME]]` in build arguments with its own stored variables, secret ones included, so `skip_secret_interp` is **always on** in everything the operator sends, and no secret of ours is kept in Komodo's variables.
- **A build can reach the engine's API**, also from a network of its own, while it could not reach the databases. The API asks for a key, but a firewall rule has to close the way.

## Deploying

- **The migration is a step of its own**: `RunStackService` on a service behind a Compose profile. `DeployStack` does not start that service.
- A failing migration makes the step fail, leaves nothing half made (PostgreSQL rolls it back), and the old version keeps answering.
- **The engine's success is not the application's.** A release whose database was behind was reported as deployed, and its container as `healthy`, while `/health/ready` answered 503. The container's health check is for liveness only. **Confirm (D5) must ask `/health/ready`.**
- **Rollback** to the release before took about 6 seconds until ready. An old release also started on a database with a newer migration that only added a table, and its migration step then changed nothing. The confirmation of D7 is Console code that does not exist yet, so it was not part of this.
- The application ran without capabilities, with `no-new-privileges` and a memory limit.

## Numbers

Measured on a fast laptop; a small server will be slower.

| | |
|---|---|
| The upload, compressed | 169 KB |
| Host image, web image | 215 MB, 89 MB |
| Build without any cache, two processors and 1 GB | host 55 s, web 17 s |
| Build of a changed host with the cache | 7 to 8 s |
| Highest memory seen in the builder (sampled, host build) | 842 MB |
| Idle: host, web | 71 MB, 52 MB |
| Idle: engine, all four containers | about 190 MB |
| Idle: shared PostgreSQL with one application | 41 MB |

**First limits from this:** 2 GB and two processors for the builder, 512 MB for a host, 128 MB for a web container. One build at a time.

## What changes

1. Applications PRD: D5 asks `/health/ready`; the open question about migrations is closed.
2. Module map: questions 1 and 2 are closed; the boundary of a build gets its own builder and the firewall rule.
3. **Eolent needs a small change:** the generated `web/Caddyfile` has no setting for trusted proxies. Nothing in Eolent reads the client's address or the scheme today, so this does not block the first build. Applications generated before the change keep their own file. *Later decision: the system uses its own `Caddyfile` for every application (applications PRD, U7), so nothing waits for this change.*
4. The renderer's networks: the proxy and the shared PostgreSQL join **each application's own network**. One common network, as in this trial, would let applications reach each other.

## Still to try on an Ubuntu server

- The client's real address: Docker Desktop shows its own gateway instead.
- The firewall rules, above all that a build and an application cannot reach the engine, and the metadata service of a provider.
- Build times and memory on the size of server we recommend.
- A limit on the disk space of builds, and clearing the builder's cache.
