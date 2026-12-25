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

## Entry 3: uploads

- **What Eolent gave for free:** permissions, the size settings, error codes with texts that take arguments, the audit entry of an upload, the tenant filter, and the unique violation as an exception of its own, which makes "the same content twice at once" three lines.
- **What we had to write:** receiving a large body to a folder, and the reader of the archive. .NET's own tar reader is not safe for archives from outside: it reserves as much memory as the header of an extended attribute asks for, before a limit of ours could apply.
- **Gaps**, none filed yet:
  - Eolent has nothing for files: no storage, no upload operation. `Idempotent()` would read the whole body into memory, so a large upload needs its own way to be repeatable (here the checksum).
  - The deployment kit's `backup.sh` knows the database and the key ring only, so the volume of the uploads is not in a backup. The Console's own backup (backups PRD, B9) covers it later.
  - `eolent.json` is not a description of where things are: the host's project and the migrations are found by the template's convention.
  - The generated `ManifestOperationsTests` fails when the shell has `ASPNETCORE_ENVIRONMENT=Development` (which `dotnet run` needs here), because ASP.NET Core then validates services that the test does not register.

## Entry 4: the task queue, releases and deployments

- **What Eolent gave for free:** the version check that decides between two claims, the retry of a lost race (`ConflictRetry`), events saved with the change they tell about, the scheduler with a history of its runs and a screen for it, the decryption of secrets, and operations without a tenant for the operator's API. The test that lets eight operators claim at once needs a real PostgreSQL, which every test has.
- **What we had to write:** the queue itself. Eolent's jobs run inside the application; work that another process fetches, confirms and reports is something else. Also the rules of deployments, the operator's API with its credential, and taking secrets out of logs.
- **Gaps**, none filed yet:
  - A question across tenants (what can be claimed on this server?) has no supported way: the filter cannot be lifted outside tests, so three small queries are raw SQL.
  - `IUnitOfWork` gives no consistent view of several reads. A row and its record, read one after the other, can come from before and after another process's change. The race tests found it; the queue now asks whether the row changed before it believes an error.
  - `.Idempotent()` saves its claim through the request's own unit of work, so such an operation cannot use `ConflictRetry` and answers "try again" instead.
  - A test run that needs a Docker image pulls it anonymously from Docker Hub, which refuses the shared addresses of CI runners when it is busy (two reruns of one pull request failed this way). `PostgreSqlTestServer` takes an image name, so the mirror is set here; the kit could read it from the environment, and the template's CI could use a mirror from the start.
  - A job that runs every minute writes a row per run. They are kept for a week here instead of 30 days.

## Entry 5: the renderer (B6a)

- **What Eolent gave for free:** the layer rules that make the operator a separate project, the Contracts project that holds the types both processes share, and the analyzers, which found two real mistakes in the first version (a class with one static method, a name that ends in `Stack`).
- **What we had to write:** all of it. Eolent has no notion of a second process that does a module's work on a server, and none of a boundary that must refuse what its own caller says. The renderer has its own copy of the rules for names, a strict reader of instructions, a closed model of what the file can hold, and a writer that quotes every text. Its tests are golden files plus one test for each refusal.
- **A mistake the tests found:** the first version put the web container's variables into the environment of an application that has no web project.
- **Gaps**, none filed yet:
  - The architecture rules know hosts and modules but not a second process; the rule that the operator uses only the Contracts is a test of this solution.
  - A host project that is not an ASP.NET application (a worker) has no template.


## Entry 6: the Console's half of the operator's work (B6b1)

- **What Eolent gave for free:** the tenant filter and the system actor that the dispatcher already used, `ConflictRetry` for the report, the check constraints in the model, and the manifest test that found the new operation at once.
- **What we had to write:** the source endpoint (a stream that holds its scope until the answer is sent) and the report. A report names applications, not tenants, so the fourth query across tenants finds whose they are; the server's numbers are written wherever an application of the report is and in the built-in tenant.
- **Gaps**, none filed yet:
  - A host-wide row (the server's memory) has no home: every table is tenant-scoped, so the row is written once per tenant. A single deployment has one, which is what this product is.
  - `Results.Stream` disposes the stream, but not the scope that opened it; a stream wrapper does it.

## Entry 7: the operator process (B6b2)

- **What Eolent gave for free:** nothing at run time: the operator is not an Eolent application. The Contracts project (the types of the internal API) and the layer rules that keep the operator apart from the Console are what it stands on.
- **What we had to write:** the process (one loop that claims, sends heartbeats and reports while a worker does the task), its own copy of the archive reader (the Console's cannot be referenced, by rule), the scrubber that takes secret values out of every log before it leaves, and the interface to the engine that B7 fills.
- **A mistake the tests found:** none in the process; the first run of the end-to-end tests showed that the list of tasks is newest first, which the test had assumed otherwise.
- **Gaps**, none filed yet:
  - A second process in the solution has no template: no Dockerfile, no health endpoint, no signal handling beyond what `Program.cs` does by hand.
  - The two archive readers are one file written twice. The hostile archives are shared by the tests, which is what keeps them equal; a shared package of the product would be the other way, and it would let the Console's code into the process that holds the key to the servers.

## Entry 8: the database and login (B7a)

- **What Eolent gave for free:** the new limit on the application is one property, one validator rule, one check constraint and one migration (`eolent migrations add`); the manifest check told us the operation text had to be refreshed.
- **What we had to write:** `PostgreSqlDatabases` in the operator (login and database made idempotently, size, read-only switch that ends the open sessions only when the state changes, drop), the Console's answer to a report (`readOnly`, `warning`, T15) and the loop that applies it. The operator now uses `Npgsql`, which is not an Eolent package, so the architecture rule about packages still holds.
- **A thing the tests found:** every login can connect to the server's default databases (`postgres`, `template1`). That is how PostgreSQL ships; closing them is a step of the server scripts (B7c), not of one application.
- **Gaps**, none filed yet:
  - A program that connects as the application's own login can switch `default_transaction_read_only` back for its session. A8 says so: it stops an accident, not an attack.

## Entry 9: the Komodo client and the first half of the engine adapter (B7b1)

- **What Eolent gave for free:** nothing: the operator is not an Eolent application. The wire was checked against a running engine, which is what gave the notes in `docs/plans/komodo-wire.md`; the documentation page and the server disagree about the body of a request.
- **What we had to write:** `KomodoClient` (one POST per call, the update polled until it is complete) and `KomodoEngine` for build (builder made once, one build at a time, the digest read from the build's log, cancel and the time limit stop the build at the engine too), start, stop, prune and observe; the process picks it by `OPERATOR_KOMODO_URL`.
- **A mistake the tests found:** the clean-up took a name that has a digest (`repo@sha256:...`) for a tag. The engine also lists one name per image although it has several tags and the list lags behind by seconds, so prune now deletes all three tags of every release it names and does not trust the list for tags.
- **Gaps**, none filed yet:
  - The digest is read from the build tool's log (`exporting manifest list`). The builder of our own with `--load` may print another line: checked on the server in B7c.
  - The web project's build arguments and the system's own Dockerfiles (U7) are B8's; the adapter only passes the folder and the Dockerfile's name.

## Entry 10: the deployment half of the engine adapter (B7b2)

- **What Eolent gave for free:** nothing at run time (the operator is not an Eolent application); the history table of migrations (`public.__eolent_migrations`) gave the migration step its evidence, as the trial said.
- **What we had to write:** `DeployAsync` (database and login, the file and the environment into the stack, the migration as a step of its own with the history read before and after, the start, the confirmation through the host's own `/health/ready`, and the release before put back when nothing was migrated), the environment-file writer, `IReadiness` and the reading of the history in `IDatabases`.
- **A thing a real engine showed:** it cuts an environment line at a white space followed by `#`, quotes or not. Such a value is refused with a code and without the value in the message. Every other value tried came back unchanged; the writer's rules are in `docs/plans/komodo-wire.md`.
- **Gaps**, none filed yet:
  - The address from the operator to `/health/ready` is a template in the operator's configuration (`OPERATOR_READINESS_URL`); how an application's container is reached depends on where the operator runs: B7c.
  - The interruption (D6) is the time from the start to the first ready answer, which counts the confirmation's polling interval too.

## Entry 11: the system's own files (B8, U7)

- **What Eolent gave for free:** the layout that makes it possible. Every Eolent application has one host project named `<Prefix>.Host` below `src` and a web project in `web/`, so the system's Dockerfile needs one word from the upload (the host's folder and assembly name), and the rest is the same for all of them. The Dockerfile, the web Dockerfile, the Caddyfile and the start script are the ones of this application's own template.
- **What we had to write:** `SystemFiles` in the operator: after the source is unpacked and before anything is built it writes the system's `Dockerfile`, `.dockerignore`, `nuget.config` and (with a web project) `web/Dockerfile`, `web/.dockerignore`, `web/Caddyfile` and `web/scripts/start-web.sh`; it removes `deploy/`, every other `nuget.config` and every `.npmrc`; it names the files of the upload that were not the same (`BuildResult.DifferedFiles`). The host's project name goes into a Dockerfile, so only letters, digits, `.`, `-`, `_` are accepted; none or several host projects refuse the source.
- **A decision:** the system's Caddyfile trusts the private ranges as proxies, which the trial of the engine showed is needed for the client's address and `https` to arrive through two proxies. This holds only while the network of an application holds no client we do not trust: each application has a network of its own (the renderer's rule), so a later deployment on a shared network must not inherit the assumption. The authority of the sign-in provider in the policy comes from the Console's settings through the renderer, not from the upload.
- **Gaps**, none filed yet:
  - The Console does not store `DifferedFiles` yet: it is in the result of the build task, and showing it with a deployment (U7) is the next slice.
  - The Dockerfile has the .NET 10 SDK image and the web image Node 24 hard-coded, as in the application template; a newer Eolent version may need other bases (decide with the version policy).

## Entry 12: remove (B8, A5)

- **What Eolent gave for free:** the permission and operation machinery (`module.json` operations are checked against the endpoints), the unique index on the short name that only holds while `RemovedAt` is null (so the name is free exactly when the removal has finished, as A5 says), and the task queue with its handlers.
- **What we had to write:** the permission `Applications.Applications.Remove` and `POST /actions/remove` with the short name typed again (a wrong one is a validation error); `DeploymentService.RemoveAsync` marks the application removed at once (nothing about it changes any more) and queues `application.remove`; the handler sets `RemovedAt` when the task succeeded and publishes `applications.application.removed`; the operator's `RemoveAsync` takes the stack with its volumes, every image and the database with its login. The same request twice adds nothing.
- **Gaps**, none filed yet:
  - The last backup before a removal (A5, backups B3) is the point where a module puts a task before the removal; the `backups` module does not exist yet, so the step is skipped as D3 allows.
  - The engine calls for removing are read from its documentation, not tried: `komodo-wire.md` item 8 and `TRIAL.md` of the deployment repository have to confirm them on the server.
  - A deployment that waits or runs when the removal is asked for is not cancelled; its tasks end in a failure because the application is removed (`Applications.Applications.Removed`).

## Entry 13: rollback needs a confirmation, and the release says what the system did not use (B8, D7, U7)

- **What Eolent gave for free:** the migration history the operator already reads (`latestMigration` of a release is the database's latest migration after its first successful deployment, R3), the error catalogue with its two-language-ready texts, and the entity migration command.
- **What we had to write:** `confirmMigrations` in the body of a deployment of an earlier release. The release being deployed is compared with the running one by `latestMigration`; when they differ the Console answers `409 Applications.Deployments.MigrationsNewer` (with the three migration names in the text) unless the body confirms, and the confirmation is recorded on the deployment (`migrationsConfirmedAdditive`). A release that was never deployed has no recorded migration and so asks for the confirmation too. `Release.DifferedFiles` stores what the operator reported after the system's own build files were used (U7) and the release response shows it.
- **A choice:** the comparison is of the two recorded migration ids as text, not of their order: the Console cannot know whether a different id is older or newer, and either way the person confirms. The system never migrates a database back.
- **Gaps**, none filed yet:
  - The confirmation is a flag, not a list of what the newer migrations did: showing it needs the migration names between the two, which the Console does not have.

  - **A removal that failed** leaves the application wanted removed with `RemovedAt` empty, its short name held and a failed task on record. The operator's action is to ask again: the same remove request (with the name typed) queues a new removal task once none is open, and every step of it checks what is left (volumes, images, database, login) instead of depending on an earlier attempt.

## Entry 14: step B8 is done (the whole deployment)

- **What is there:** build with the system's own files, migrate, start, confirm, roll back (D3 to D7), start, stop and remove (A4, A5); each has a test that names its requirement (`TaskQueueTests`, `OperatorProcessTests`, `KomodoEngineTests`, `SystemFilesTests`).
- **What is not proven:** every call to the engine (the removal calls most of all). The acceptance is against a stand-in that answers as the engine's documentation says: it checks the Console, the operator and the order and content of the calls, not that a real engine accepts them; the first run on a real server (B7c's trial) confirms or corrects `docs/plans/komodo-wire.md`, items 1 to 8.
- **Gaps carried on:** the last backup before a removal (D3, waits for the backups module), waiting deployments are not cancelled by a removal (they refuse to start instead), the rollback confirmation is a flag without the list of newer migrations.

## Entry 15: step B9a (the Console half of the addresses)

- **What is there:** two kinds of operator tasks (`routing.apply`, `domains.check`) and their handlers; the table of addresses (`RoutingHandler.Table`, N1, N3, N5: tested without a database); `RoutingRequests`, which queues a routing task after a deployment, start, stop or removal ends and when an own domain is removed or becomes active, and a check when one is added; the job `Applications.Domains.Check` every 5 minutes; `ApplicationDomain.Seen` and `NotSeen`.
- **A choice:** the handlers get the queue through `IServiceProvider` inside `RoutingRequests`, because the queue needs every handler and three of them need to ask it for a task (a cycle in the container otherwise).
- **The tests of the queue** pass over a routing task (they finish it and go on) unless a test asks for it: a change of what runs now always asks the proxy for something, and those tests are about other things. `N1_a_deployed_application_asks_the_proxy...` checks that it does.
- **Gaps carried on:** the operator does not know these kinds yet (B9b), so a routing task stays unclaimed on a server whose operator is older; a domain that is active is not looked at again (the hourly look and the return to pending after 24 hours, N3); no way for a person to choose the primary address yet.
- **Older operators:** an operator from before B9b does not know the two new task kinds: it claims them and fails them with `Operator.Task.Unsupported`, so a pending domain adds a failed row every 5 minutes until the operator is updated. Update the operator before the Console on a server that has domains.

## Entry 16: step B9b (the operator half of the addresses)

- **What is there:** `CaddyfileWriter` (the table into the proxy's file; every name is checked first, so no instruction can write a directive of its own, F2), `CaddyAdmin` (the proxy's admin API, **over a unix socket** so that no container of the applications' network can reach it), `DnsDomainChecker` (a host leads here when one of its A or AAAA records is an address of this server), and the two task kinds in `TaskRunner`. Each service of an application is also known in its network as `<application>-<service>`, which is how the proxy reaches it (the golden files of the renderer changed for this and were read).
- **Settings of the operator:** `OPERATOR_PROXY_SOCKET`, `OPERATOR_SERVER_ADDRESSES` (comma separated), `OPERATOR_CONSOLE_HOST` with `OPERATOR_CONSOLE_UPSTREAM`, and `OPERATOR_ACME_EMAIL`. Without the first two a routing or check task fails with `Operator.Proxy.NotConfigured`.
- **A choice:** the file always holds the Console's own address (`Write` refuses to write one without it, and a routing task of an operator that does not know the Console's address fails with `Operator.Proxy.NotConfigured`), and the admin socket is written into every file, because a configuration that leaves either out would take it away from the proxy. A redirect must go to a host that an application serves (no chain, not the Console); a table the writer refuses fails the task with `Operator.Proxy.Refused`. Settings that are not an IP address stop the operator at start with a message that says so.
- **Gaps carried on:** nothing proves yet that a real Caddy takes this file (B9c does, on the server); the admin socket's file mode `0666` is safe only because the folder it is in is reachable by the operator's group alone: the server setup (`06-proxy.sh` of the deployment repository) makes `/run/eolent-proxy` owned by root, group `eolent-ops`, mode `0750` (and again at every boot through tmpfiles), and nothing else may change that.

## Entry 17: the switch for own domains

- **What:** the setting `Applications.OwnDomains` (on by default). When it is off, adding a domain to an application is refused with `Applications.Domains.NotAllowed` (409); the application's address under the root domain is not touched. The dev hosting turns it off, production leaves it on.
- **Why:** own names are not part of the dev offer; only the address under the root domain is.
- **Gaps carried on:** domains that exist when the switch is turned off stay and are served until they are removed; the screen (B11) should hide the option when the setting is off.

## Entry 18: each application's web container names its own host

- **Found on the trial server (2026-12-18):** on a network that applications share, a service name is every application's: the Console's web container asked for `host` and was answered by the test application's host (404 on the API). Any two applications on the shared network would have had the same problem.
- **Fix:** the web container gets `HOST_UPSTREAM=<application>-host:8080` (reserved name), and the web Caddyfile uses `{$HOST_UPSTREAM:host:8080}`; the default keeps a lone stack as it was. The Console's own web Caddyfile (`web/Caddyfile`) has the same line, and the Console's deployment sets `HOST_UPSTREAM` to its host's container name.
- **Gap carried on:** the host's own address for the database is `apps` (one shared PostgreSQL), which is unique; a second shared service with a bare name would need the same care. The per-application network (F7) removes the whole class.

## Entry 19: step B8a, slice 1: the command line's configuration

- **What:** `GET /api/v1/cli/configuration` (no token; not in the API description) answers the authority, audience, client id and scopes for `eolent login`, from the configuration (`Authentication:Authority`, `Authentication:Audience`, `Applications:Cli:ClientId`, `Applications:Cli:Scope`), and 404 until the client id is set. The deployment kit passes `CLI_CLIENT_ID` and `CLI_SCOPE`.
- **Why configuration, not a setting:** a setting belongs to a tenant and nobody is signed in at this call.
- **Gap carried on:** the test host resolves tenants and needs a tenant header; on the trial server (a single deployment) the call has to be tried with no header at all before `login` relies on it.

## Entry 20: egress block, slice E1 (the Console half)

- **What:** an application has `egress` (`open` or `closed`, one column and a check constraint, migration `AddEgress`); a new one takes the setting `Applications.Egress.Default` (open unless changed; a value that is not a mode closes it, so a typo cannot open an application). The task kind `egress.apply` carries the whole list of allowed hosts, made when the task is claimed: the installation's list plus the host of the sign-in authority of each running closed application whose authority is the installation's own identity provider (an application's authority is its own setting, so any other host would let a stranger open a hole in the block; other hosts are listed by an administrator). It is asked for after a closed application's deployment succeeds and when the list changes. `DeployInstructions` gets `Egress` (default `open`), for the operator's renderer (slice E2).
- **Where it differs from the plan:** (1) the automatic sign-in host is narrower than the plan's G3 (only the installation's own issuer, see above), and the list is stored in the setting `Applications.Egress.AllowedHosts`, but the settings module has no hook that checks a value, so the list is written at `PUT /api/v1/egress/allowed-hosts`, which refuses with 400 and the position of the first bad name (`/hosts/1`) and stores nothing; the setting is then not to be edited by hand, and a bad entry that gets there anyway is reported by `GET /api/v1/egress` and never passed on. (2) A task belongs to an application, so a change of the list is asked through the first closed application that runs; with none, nothing uses the list yet and the first deployment of a closed application asks again. (3) Whether an application may reach the internet is the plan's decision and the most valuable thing a stranger could change, so it is its own endpoint with its own permission (`Applications.Egress.Manage`), and `PATCH` refuses `egress` with 400.
- **What Eolent gave for free:** the module, the manifest check (it asked for the three operations and the permission), the migration, the settings with their types and the task queue with its handlers.
- **Gap carried on:** nothing blocks anything until slices E2 (operator) and E3 (server scripts) are built; the mode is only recorded and handed on.

## Entry 21: egress block, slice E2 (the operator half)

- **What:** the operator turns an `egress.apply` task into the filter file of the egress proxy (`EgressFilterWriter`: one exact lower-case host per line, sorted; a wildcard, an uppercase letter, a port, a path, a space, an address, a name with one label, a duplicate or more than 200 names is refused and the message never quotes the name) and writes it atomically where the proxy reads it (`OPERATOR_EGRESS_FILTER`); without that setting the task fails with `Operator.Egress.NotConfigured`, with a bad name with `Operator.Egress.Refused`. The renderer puts a closed application on the closed network (`OPERATOR_CLOSED_NETWORK`, external) instead of the shared one and gives its host and web containers `HTTPS_PROXY`, `HTTP_PROXY`, `NO_PROXY` and the lower-case spellings (`OPERATOR_EGRESS_PROXY`, `name:port`); the migration container gets none. A closed application on a server with no closed network or no proxy is refused (`/egress`), so it never runs with a route out; a setting of the same name as a proxy variable is refused too. An open application renders exactly as before (the open golden files did not change).
- **Where it differs from the plan:** the operator does not tell the proxy to reload, because it has no access to the container runtime (a rule of the server setup); the proxy's container watches the file (slice E3). For the same reason the canary moved from E2 to E3, as a standing service on the closed network instead of a throw-away container started by the operator.
- **What Eolent gave for free:** nothing: the operator is not an Eolent application. The task queue, the instructions record with a default and the golden-file harness made it small.
- **Gap carried on:** still nothing closes a real application until the server setup (E3) creates the network and the proxy.

## Entry 22: egress block, slice E4 (what a build reaches)

- **What:** a written measurement of what a build can reach, from the system's own Dockerfiles: the .NET steps are fixed to two public hosts, the npm step takes its hosts from the upload's own files, and the upload's code runs at three points (MSBuild, npm install scripts, the web build script) with a route out. A command to confirm it on the server, and a proposed decision (the same proxy with a fixed second list for builds).
- **Where it differs from the plan:** the measurement on the server is not done, because it needs a session on the real server; the document says so and holds the command.
- **Gap carried on:** builds still have a route out until the build slice (E5) is built.

## Entry 23: packages come from the one public registry (dev hosting)

- **What:** NuGet was already fixed (the system's `nuget.config` and `RestoreSources`). npm was not: `npm ci` installs what the upload's lock file says, from the address it says. The operator now reads `web/package-lock.json` and `web/npm-shrinkwrap.json` (npm prefers the latter) before a build and refuses it (`Operator.Source.Refused`, reason `NpmPackageFromOtherSource`, or `NpmLockUnreadable`) when any `resolved` is not `https://registry.npmjs.org/` or a relative `file:` path below the web folder, or any `version` that is a URL or git address (lock file version 1 writes a git dependency there); a git or URL dependency in `package.json` shows up there, because `npm ci` refuses a lock that disagrees with `package.json`. The paid hosting lifts it with `OPERATOR_BUILD_SOURCES=open`; the default is strict.
- **Where it differs from the plan:** this is a check, not a network rule: the route out of a build is still open until E5. It stops the choice of source, not what an install script does once it runs.

## Entry 24: egress block, slice E5 (builds go through the proxy)

- **What:** the build steps run code of the upload (MSBuild targets, npm install scripts, the web build script) and had a route to anywhere. The operator now turns `OPERATOR_BUILD_PROXY` into the predefined proxy build arguments, and the server scripts put the builder on an internal network whose only way out is a second listener of the egress proxy with a fixed list of build hosts (nuget, the npm registry, the Alpine mirror, the base-image registries). The list is ours, not per application, and lives where the operator cannot write it.
- **Where it differs from the plan:** the list is from the files of the build, not from the measurement (E4's part two is still to run); the server half is in the private setup repository and is not run on a server yet. Closing the route stops a miner and general exfiltration; it does not stop data sent in the path of a request to a listed registry, which stays a named risk.
- **Found while building:** a build step has no resolver of the builder's own network, so the proxy is reached by a fixed address, and the two listeners are told apart by the address a connection arrived on, because a client chooses the port. `apk` over plain `http` would be refused by the proxy (only CONNECT to port 443 is let through).

## Entry 25: the login page, the page and the session flow

- **What:** `src/EolentHosting.Login`, a host of its own (listed as a host in the architecture tests, not a module): the code-by-e-mail sign-in on the identity provider's session API, with the read-back before finishing, the link that works only in the browser that asked, the same answer for every address, limits per address and per network, and the counters of [docs/login.md](login.md). The mail is a seam (`ICodeMailer`) that the next change fills with the kernel's mail module.
- **Where it differs from Eolent's usual shape:** it has no database and no module: its state (attempts, limits) is in memory because an attempt lives ten minutes, so it runs as one instance. It uses no Eolent package yet; the mail module brings the data, settings and job packages with it.
- **Found while building:** every change of a session gives it a new token (a read with the old one is refused), so the page carries the latest token; a session with only the user check is valid at the provider, which is why the page reads the session back.

## Entry 26: the login page sends its mail through the mail module

- **What:** the page queues the code and the link with `IMailSender` of the kernel's mail module, in a unit of work of its own, and the module's dispatcher sends them over SMTP to the relay. The page has a database for what the installed modules keep (mail queue, settings, job runs, audit) and the migration `Initial`; its mail settings come from its configuration and are written into the module's settings at each start.
- **Where it differs from the usual shape:** the page is not a multi-tenant application, so it runs the platform in single mode with a built-in tenant it never uses, and a grant store that grants nothing (the platform needs one to start). The audit module is installed because the settings and jobs modules record what they change.
- **What Eolent gave for free:** the queue, the retries, the idempotency key, the address guard and the reason-code-only logging.
- **Found while building:** a database made by `EnsureCreated` cannot be migrated; the page only migrates (`--migrate`).

## Entry 27: the approval gate

- **What:** `src/EolentHosting.LoginGate`, a second host: the identity provider's request target before the two approval calls. It verifies the call's signature, reads the session back with a read-only key and refuses without a confirmed e-mail code (or a staff external sign-in). Tried against a real provider: a device approved by the page after a code passes, and a device approved with a session that has only the user check is refused by the provider (`Execution failed`) and gets no token.
- **Where it differs from the usual shape:** it is not an Eolent application (no modules, no database); it is a lock, kept small enough to read in one sitting, and it shares no code with the page on purpose.


## Entry 28: the sign-up gate, part 1: the facts of a sign-up

- **What:** a sign-up form (`/signup`) that asks for the person's name, the organisation (or "individual") and the country, records the sign-up IP address and its country (DB-IP's free country list), and keeps all of it with the new account in the page's own database, next to an append-only table of records. The plain sign-in start no longer creates people.
- **Where it differs from the usual shape:** the facts are the page's own tables in `LoginContext`, not a module with a manifest: the page has no tenants and the audit module's entries are manifest-driven, so a free-form record needs a table of its own. The tables are host-level (not tenant-scoped).
- **Found while building:** creating the account and keeping its facts are two writes at two services; a failure between them must not let the person in without facts, which is what the acceptance step of the sign-in is for.

## Entry 29: the sign-up gate, part 2: blocked countries

- **What:** a blocked list (an installation setting, a JSON file the page re-reads), applied at sign-up by the stated country, the occupied Ukrainian regions and, second, the country of the IP address; a plain refusal that is counted and recorded; and a recheck of every existing account when the list changes, which holds a match fully (no sign-in).
- **Where it differs from the usual shape:** the page fails closed: without a readable list, sign-up is closed. The recheck is a background service of the page, not a job of the jobs module, because its state is one record (the list version last applied).
- **Found while building:** records written in the same instant cannot be ordered by time; the version of the list inside the record is what is compared, not the order.

## Entry 30: the sign-up gate, part 3: terms and the two statements

- **What:** terms of service from a file (none in force while it is empty), two statements confirmed one by one, stored with their exact text, the answers, the time, address, country and identity; asked again at the next sign-in when the terms, the wording or the blocked list change, and for accounts that have no facts.
- **Where it differs from the usual shape:** the acceptance is a step between the confirmed code and the end of the sign-in, inside the sign-in service, so the browser sign-in and the device approval both wait for it; the address of the person is kept in memory for the life of the attempt (it was not before) because the record of the acceptance names it.
- **Found while building:** the statements name the blocked list, so a change of the list has to ask the statements again; that is why the statements' version includes the list's version.

## Entry 31: the sign-up gate, part 4: the matching rule, the list readers and the one-time check

- **What:** a pure name-matching rule, readers for the EU, UK and OFAC lists, an index over them, a loader that refuses a missing or implausible list, and `--screen-file`, a command that checks an exported list of accounts against the lists and the blocked countries from local files only (`docs/screening.md`).
- **Where it differs from the usual shape:** nothing here touches the database or the network; the screening in the sign-up flow (the next part) is built on this unit and tested separately.
- **Found while building:** the real lists have 56,000 names between them and index in under a second; legal forms ("s.r.o.", "joint stock company") and the order of the words decide most false results, so the rule drops the first and sorts the second. The EU download needs a login, so that file is supplied by hand and its reader is tested on a fixture only.

## Entry 32: the sign-up gate, part 5: screening in the sign-up flow

- **What:** the page screens each new account's name and organisation against the lists (held fully on a possible match, no code mailed), rechecks every account when a list file changes, keeps one case per account and list entry, and a person decides with `--cases` and `--decide`; sign-up closes unless the lists are loaded and fresh and a privacy notice exists.
- **Where it differs from the usual shape:** the cases are the page's own table and the queue is a command on the page's host, not a screen of the Console: the Console is a different database and the decision must not wait for it.
- **Found while building:** an undecided case must not become a stop by itself, so the recheck holds only an exact match fully and the rest only for new deployments; a decision is keyed by account and list entry, so a later list file does not ask the same question twice.

## Entry 33: the sign-up gate, part 6: the export of the records

- **What:** `--export <user id>` and `--export-unattached` write what the gate kept about an account (or about nobody) as JSON; the retention and the append-only guarantee are written down in `docs/screening.md`.
- **Where it differs from the usual shape:** the records live in the page's database, not in the Console's audit: the audit module's entries are manifest-driven and the Console is another database, so the page keeps its own append-only table and exports it itself.
- **Found while building:** the details are stored as JSON text; the export parses them so the output is JSON, not JSON inside a string.

## The multi-tenant host (EolentHosting.HostMulti)

A second host project next to `EolentHosting.Host`: the same modules plus the tenants module, `Eolent:Tenancy:Mode` `Multi`, and the migrations of the single host followed by `AddTenants`, so a database made by the single host can be moved to it as DEPLOYMENT.md "From one organisation to many tenants" describes (the tokens must carry `tenant_id` first; `Tenants:Bootstrap` in `appsettings.json` is off and names the built-in tenant's id, slug and name to switch on at the move). It is for a service that runs one tenant per customer; the single host stays the default of the image (`docker build --build-arg HOST_PROJECT=EolentHosting.HostMulti .` builds the multi one). An architecture test keeps the two module lists equal apart from the tenants module. When the single host gets a migration, copy it to the multi host (the namespace changes) so that the two histories stay one line.

## One short name for all tenants, and clearer first-deploy messages

The short name of an application is its address (under the root domain), its container and its database login, so it is unique across all tenants (a second unique index on the short name; a second tenant's "shop" is refused as taken; both hosts have the migration). The two messages a first deployment meets now say what to do: the Eolent version message names the steps that work (the command line has no upgrade command), and the missing-settings message explains the sign-in settings. An application gets an address only when the installation has a root domain (`Applications.RootDomain`, a host setting).

## The table of addresses is the whole installation's

A routing task runs in the tenant of the application that asked, but the proxy is one for all tenants. The table was read through the tenant filter, so with two tenants a deployment of one would have dropped the routes of the other. It is now read across tenants (`IHostedApplicationStore.RoutedAsync`, raw SQL like the operator's other cross-tenant questions), and a job (`Applications.Routing.Reconcile`, every 5 minutes) asks for a routing task when the table differs from the one asked for last in this process: the first run after a start asks, and so does the first run after a root domain was set or an address changed without a deployment. Not covered yet: the egress list (`EgressList`) still reads per tenant, which matters when the egress block is switched on for several tenants.

## Hosted sign-in, step C1 (the client at the identity provider)

`SignInModes.Hosted`, two columns on the application (`SignInProjectId`, `SignInClientId`, and `SignInClientDeletedAt` for the removal step) and migration `HostedSignIn` in both hosts. `ISignInClients` (Application layer) is the contract; `ZitadelSignInClients` (Infrastructure) is the implementation with the narrow credential (`ORG_OWNER` of the dedicated organisation, read from two files named in the `SignInClients` section: `Url`, `InstanceHost`, `OrganizationId`, `ClientIdFile`, `ClientSecretFile`); without the section `UnavailableSignInClients` answers and `Hosted` is refused with 503. The project and client are made before the row is saved. Settings, refusal by hand, the default mode and the administrator come in C2, the redirect upkeep in C3, removal and the reconciler in C5. Tests use an in-memory provider (`FakeSignInClients`) and a stand-in for ZITADEL's HTTP API.

## Hosted sign-in, step C2 (settings, administrator, default mode)

`HostedApplicationService.CreateAsync` takes the creator's verified address (the Api layer reads `email` and `email_verified` from the access token; no dependency on the identity module) and writes the four identity settings from the client it made (`AddHostedSettings`), plus `ADMINISTRATOR_EMAIL` for a single-organisation application. `ApplicationPartsService` refuses by hand what `ValueNames.HostedGenerated` names in a hosted application. The default sign-in mode is `Hosted` when `ISignInClients.IsAvailable`. The test provider is off by default (`FakeSignInClients.Available`), so older tests keep their `Oidc` default.

## Hosted sign-in, step C3 (the addresses are kept in step)

`SignInUpkeep` (Application layer) and its job `Applications.SignIn.Upkeep` (every minute, per tenant, declared in `module.json`): for each application with a client (`IHostedApplicationStore.WithSignInClientsAsync`) it builds the hosts with `SignInAddresses.Hosts`, compares with `ISignInClients.GetAsync` using `SignInAddresses.Matches` (sets of exact strings, grants included) and calls `SetAddressesAsync` on a difference. A missing client is only logged here (the reconciler of C5 deals with it).

## Hosted sign-in, step C5 (removal and the reconciler)

`RemovalHandler` deletes the project of a removed hosted application and records `SignInClientDeletedAt` when it is confirmed; `SignInUpkeep` retries the removals that are not confirmed (`IHostedApplicationStore.RemovedWithClientsAsync`, tracked) and, when `GetAsync` finds no client, makes it again (`RecreateAsync`: new ids, the identity settings follow, `MarkSettingsChanged`). `SignInReconciler` and its job `Applications.SignIn.Reconcile` look at the whole organisation: the records of all tenants come from the raw-SQL question `SignInRecordsAsync` in `AcrossTenants` (no `IgnoreQueryFilters`); it reports through error logs that start with `ALERT` and the counter `eolent_signin_reconcile_findings`, and never deletes. Rows of removed applications stay (they are the record), so nothing purges them before the deletion is confirmed.

The reconcile job is declared per tenant like the others of the module, so each tenant's run reports the same findings: read the counter as a rate (any rate above zero alerts), not as a count of problems.

## Hosted sign-in, the operator

The operator accepted only the sign-in modes `Oidc` and `Own`, so the first deploy of an application of mode `Hosted` was refused at `/signInMode`. `Hosted` renders exactly as `Oidc` (the settings are the same four, written by the Console from the client it made); `ComposeRenderer` now accepts it, and a renderer test shows that the file and the environment equal those of `Oidc`.

## Routing, the proxy loses routes

A setup script that loads its own Caddyfile into the proxy replaces the routes the operator loaded, and the reconciler did not notice, because it asked only when the table changed (or once after a Console start). `RoutingMemory` now also forgets the table after fifteen minutes (`RoutingMemory.Refresh`), so the reconciler asks for the same routing task again at most that late; the operator loads the whole configuration and the proxy treats an unchanged one as nothing to do. Checked by `N1_the_reconciler_asks_for_the_table_once_after_a_start_and_again_only_when_it_changed`.

## The API description answered 500

`GET /openapi/v1.json` answered 500 on the multi-tenant Console: the conformance check of the description refuses an endpoint under `/api/v1/` that is not declared with `EolentOperation`, and `/api/v1/cli/configuration` was only excluded from the description. It is now declared (`applicationsCliConfigurationGet`, tenancy none, still anonymous) and listed in `module.json`, so the description and the manifest carry it; `ManifestOperationsTests` keeps the manifest in step. The path stays: the command line reads it.

## A removed application kept its last observed state

`HostedApplication.MarkRemoved` now also sets the observed state to `None` (nothing of it is on the server) and its time: the operator reports only what it finds, so a removed application stayed `Running` in the list for good. Checked in the removal test of the sign-in project (`observedState` is `None` after the removal task).

## Wildcard certificate for the applications' addresses

`CaddyfileWriter.Write` takes optional `WildcardSettings` (root domain, the full name of the challenge record, and the test authority's directory or null). The operator reads them from `OPERATOR_PROXY_WILDCARD_ROOT`, `OPERATOR_PROXY_CHALLENGE_DOMAIN` and `OPERATOR_PROXY_ACME_CA` (the first two go together; unset means one certificate per address, and the output is exactly what it was). With a root set, the hosts exactly one label below it are written as one site block `*.<root>` with `handle` blocks and a 404 for a name that no application has, and the block asks for its certificate by DNS-01 (`issuer acme`, `dns cloudflare {env.CF_API_TOKEN}`, `dns_challenge_override_domain`): the token is a placeholder the proxy resolves from its own environment, so it is in no file of the operator. Hosts deeper than one label, own domains and everything else keep their own blocks. Every new name is checked before it is written (domain patterns; the authority is one of the two Let's Encrypt directories or null). Checked in `ProxyTests` (`W2_...`); the rendered block was also accepted by `caddy validate` on the proxy image that has the Cloudflare module.
