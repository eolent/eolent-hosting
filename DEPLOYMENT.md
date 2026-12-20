# Deploying EolentHosting

This is the reference deployment: **one machine with Docker**, PostgreSQL, the host, and Caddy in front of them with HTTPS and the web project. It is what `deploy/` sets up. What the checks of the Eolent repository run on a generated application is: the first migration, the images, the start of the stack in order, readiness, the proxy and the web project (plain http), a backup taken while the application writes, the restore drill, and the recovery after the database volume is deleted. What they do **not** run, and you should try once on your machine before you rely on it: a real domain and its certificate, the cron example, an upgrade and a rollback, signing in at your identity provider. It is not high availability: a restart of the host is a short outage, and there is one database. That is the right size for a first deployment and for many small ones. See "What this does not cover" at the end.

## What you need

- **A machine** running Linux with Docker Engine and the Compose plugin (`docker compose version` works), ports 80 and 443 reachable from the internet, and a few gigabytes of disk. A small virtual server is enough to start.
- **A domain name** that points at the machine (an `A` or `AAAA` record). Caddy gets and renews the certificate by itself; for that it must be able to answer on port 80 and 443.
- **An identity provider** of yours (ZITADEL, Keycloak, Entra ID, ...). It is not part of this setup: the reference provider of `deploy/reference-idp` in the Eolent repository is for local use only. What the application needs from it is in "Sign in in production" of [docs/agents/sign-in.md](docs/agents/sign-in.md): JWT access tokens, `email` and `email_verified`, the audience of your API, a public client for the web project (authorization code with PKCE, `offline_access`) with the redirect URI `https://<your domain>/callback` and the post-logout redirect URI `https://<your domain>`.
- **On your own machine**, once, before the first deployment: the first database migration.

## 1. The first migration (your machine)

The application owns its migrations. Nothing creates the database schema in Production until you have one:

```bash
dotnet tool install --global dotnet-ef        # once
eolent migrations add Initial                  # writes src/EolentHosting.Host/Migrations/PostgreSql
git add -A && git commit -m "The first migration"
```

Commit the `packages.lock.json` files too (they come from `dotnet restore`; the image restores in locked mode). Every later change of an entity needs a migration of its own (`eolent migrations add <Name>`).

## 2. Put the application on the machine

Clone your repository on the machine (or copy it), then go to the deployment folder:

```bash
git clone <your repository> app && cd app/deploy
cp .env.example .env
chmod 600 .env
```

The Eolent packages come from nuget.org and the web kit from npm, so the build needs nothing prepared. Only if you build the packages yourself from code that is not released: put the `.nupkg` files in a folder `.nuget-feed` next to the solution and let `nuget.config` name it (`<add key="local" value="./.nuget-feed" />`); the `Dockerfile` copes with that folder.

## 3. Fill in `deploy/.env`

`.env` holds secrets. It is not committed (`.gitignore`) and should be readable by you only.

| Variable | What to put | Where it comes from |
|---|---|---|
| `SITE_ADDRESS` | the domain, for example `app.example.com`; `:80` is plain http, for a test | your DNS |
| `WEB_CONNECT_ORIGINS` | optional, for the web project: the https origins of outside services that its screens call from the browser, space-separated, no wildcard and no path (`https://maps.example.com`); added to `connect-src` of the Content-Security-Policy. The web image checks the value when it starts (`scripts/start-web.sh`) and exits with status 1, naming the value, on one that is not an origin (`https://host` or `https://host:port`, or `http://localhost` for a test); it applies each value that passes to `connect-src`. A `command:` in `compose.yaml` that replaces the image's own command skips the check and leaves `connect-src` without the origins. Empty: the screens call this site only | you |
| `POSTGRES_PASSWORD` | a long random password, **hexadecimal only** (`openssl rand -hex 24`): it goes into a connection string | you |
| `AUTHENTICATION_AUTHORITY` | the **https** issuer of your identity provider | the provider |
| `AUTHENTICATION_AUDIENCE` | the id of your API at the provider (the `aud` the tokens carry) | the provider |
| `WEB_CLIENT_ID`, `WEB_SCOPE` | the web client's id, and its scopes: `openid profile email`, the scope that puts the audience into the access token, and `offline_access` | the provider |
| `ADMINISTRATOR_EMAIL` | the **verified** e-mail address of the first administrator (see step 5); required, `docker compose up` refuses to start without it | you |
| `OPERATOR_CREDENTIAL` | what the operator proves itself with to the Console, at least 32 characters (`openssl rand -hex 32`). Empty: the internal API does not exist (404) | you |
| `COMPOSE_PROFILES` | `web` (the public service with the web project); remove the line if the application has no `web/` folder | |
| `OUTBOX_RETAIN_DELIVERED` | how long the host keeps the events it has delivered before it deletes them (`7.00:00:00`, seven days, when empty; `0` keeps them for ever) | you |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | where to send traces and metrics, or nothing | your collector |
| `OTEL_SERVICE_NAME` | the service name in the telemetry (the application's name when empty) | you |

## 4. Start it

```bash
docker compose up -d --build
docker compose ps
```

What happens, in this order: `postgres` starts and becomes healthy; `migrate` (the host image run with `--migrate`) applies the migrations and exits; only then `host` starts; `caddy` serves the web project, gets the certificate and proxies `/api` and `/openapi` to the host. Only `caddy` is published.

Check it:

```bash
docker compose ps                                                           # migrate: exited (0); the others: running (healthy)
docker compose exec host wget -qO- http://localhost:8080/health/ready       # {"status":"ready"}
curl -I https://app.example.com/                                            # 200, with a certificate
curl -s -o /dev/null -w '%{http_code}\n' https://app.example.com/api/v1/me/access   # 401: the API needs a token
```

`/health/ready` is deliberately not reachable from outside (Caddy does not route `/health`); you read it inside the network, as above. When the host is not ready the body is a status and reason codes (`database_unreachable`, `migrations_pending`, `not_ready`), and the log of the host says why.

If `migrate` does not finish, read its log (`docker compose logs migrate`): the reason is the first thing it prints (no migration yet, a database that was made from the model, a database that does not answer).

## 5. The first administrator and the first sign-in

Set `ADMINISTRATOR_EMAIL` **before the first start**. The host invites that address with the administrator role at its start, unless a person with that address exists already (so a restart never gives the role back). The person signs in at your identity provider with that address, **verified**, and is bound to the invitation: they become the administrator. An unverified address never binds. Anyone else needs an invitation from that administrator (`POST /api/v1/users`) before they can sign in: nobody signs themselves in (`Identity:AutoProvision` is off).

There is no tenant to create and no host operator: the application's data belongs to its built-in tenant (`Eolent:Tenancy:BuiltInTenantId` in `appsettings.json`, chosen when the application was made; keep it), and your identity provider needs no `tenant_id` claim.

## 6. Upgrades and rollbacks

```bash
cd app && git pull
cd deploy
# change APP_VERSION in .env to a new tag (for example the date), then:
docker compose up -d --build
```

`migrate` runs first and applies the new migrations; then the host is replaced. **While the new image builds and `migrate` runs, the old host keeps serving against the schema as it is being changed**, so a migration that the old code cannot live with (a column it still reads is dropped, a required column is added) fails requests during that window: split such a change over two upgrades (add first, remove later). **The host is down for the few seconds of its restart.** Take a backup before an upgrade (step 7).

The `Dockerfile` sets `PGGSSENCMODE=disable`: without it the Alpine image crashed now and then at its first database call (exit code 139; the cause was confirmed on arm64). As a precaution, keep it if you change the image or deploy the application another way.

To go back to the previous code, check out the previous tag (`git checkout <previous tag>` in `app/`), set `APP_VERSION` in `.env` to that tag, and run `docker compose up -d --build` in `deploy/` (Compose builds from whatever is checked out, so a rollback that only changes `APP_VERSION` would build the new code under the old tag). **Migrations only go forward, and the old code then runs against the newer schema.** That is safe only if the migrations since that tag were **additive** (a new table, a new nullable column, a new index). If one of them dropped, renamed or changed what the old code reads or writes, the rolled-back host fails its requests: restore the backup you took before the upgrade (`restore.sh`) **with** the previous version instead, and accept that what was written since the backup is lost. `restore.sh` runs `migrate` with the image of the version that is checked out and tagged in `.env`, so do the checkout and set `APP_VERSION` first, then `docker compose build`, then `restore.sh`.

### Which version runs, and what is pending

Every build carries the commit it was made from: the host image has the label `org.opencontainers.image.revision` and its assembly's informational version ends in `+<commit>` (`deploy/compose.yaml` passes `SOURCE_REVISION`; by hand it says `unknown`), and the operator's build has a `VERSION` file. On the hosting server:

```bash
sudo eolent-hosting-status      # the Console and the operator: commit and date; the latest main; the commits pending; a failed one
```

It exits 0 when everything is up to date and 1 when commits are pending or a deployment failed.

### Automatic upgrades (the hosting server)

`deploy/auto-update/` installs a systemd timer that checks `main` every 5 minutes and deploys a new commit by itself, the Console (compose in `/srv/eolent-hosting/console`) and the operator (a self-contained build in `/opt/eolent-hosting/operator`, built in a container of the .NET SDK). The server pulls with a read-only **deploy key** (made by the installer; add its public half at GitHub, Settings, Deploy keys, no write access). Install once, from a copy of the folder:

```bash
sudo bash install.sh        # makes the key, clones to /srv/eolent-hosting/src, installs the timer, runs the first update
```

A new commit is deployed only when the **hosted applications are idle**: no deployment or operator task of an application is waiting or running in the Console, and the containers of the hosted applications (the Compose projects `eolent-<application>`) together use at most `MAX_APP_CPU` percent of one core (default 2). The load of the server itself does not count. Otherwise the run says why it waits (`journalctl -u eolent-hosting-update`) and the next run tries again. A commit that changes nothing a part is built from (documentation only) restarts nothing.

An upgrade does: a backup (`backup.sh`, into `/var/backups/eolent-hosting`; a failed backup stops it; `BACKUP=0` skips it), the Console (`docker compose up -d --build`, wait up to 5 minutes for a healthy host), then the operator (build, stop, replace, start; the previous build is kept in `operator.prev`). A commit that fails is remembered and not tried again; the **code** goes back to the last good commit. Migrations only go forward and the data is never restored by the script: read the rollback paragraph above, and restore by hand when a migration broke the data. Settings are in `/etc/default/eolent-hosting-update` (`BRANCH`, `MAX_APP_CPU`, `BACKUP`, `HEALTH_WAIT`, the paths). Pause it with `sudo systemctl stop eolent-hosting-update.timer`. Each run writes `eolent_update.prom` for the node exporter's textfile collector (`eolent_update_last_check_timestamp_seconds`, `eolent_update_failed`, `eolent_update_behind`; `PROM_DIR`), which the alerts of the monitoring setup read: a failed commit, a stopped timer and main left undeployed for a day each raise one.

## 7. Backups, and proof that they can be restored

Run these in `deploy/` (with `bash`, because the files may not be executable after generation).

```bash
bash backup.sh                      # deploy/backups/app-<time>.dump, .counts (the manifest) and .sha256; deploy/key-backups/app-<time>.keys.tar (the key ring); 14 days kept
bash restore-drill.sh               # restores the newest dump into a scratch database: PASS or FAIL
```

- **`backup.sh`** takes a consistent dump while the application runs: the dump and the row counts of the manifest come from one snapshot. `--to <folder>` and `--keep <days>` change the folder and the retention; the time stamp in the file name orders the dumps.
- **The uploaded source archives are not in the backup** (volume `uploads`, `Applications:UploadsPath`). Without them the applications keep running, but an earlier release can only be built again after the source was uploaded again. Copy the volume yourself until the Console has its own backup.
- **The key ring is half of the backup.** Secrets that the application stores (secret settings, webhook signing secrets) are encrypted with the Data Protection keys on the volume `keys` (`Eolent:DataProtection:KeysPath`), which is kept apart from the database on purpose: a dump alone does not reveal them. `backup.sh` copies the key ring at each backup into **a folder of its own**, `deploy/key-backups` (`--keys-to`), never next to the dumps; the drill FAILs without the copy, and `restore.sh` adds it back to the volume before the host starts (keys already there stay; `--keys-from` names another folder) and refuses a dump without its copy unless you say `--without-keys` (a dump from before the key ring was backed up). Copy the two folders off the machine to **different places with different access**: whoever holds a dump and its key ring can read the secrets. To make the key copies harmless on their own, set `Eolent:DataProtection:CertificatePath` (and `CertificatePassword`) so the key files are encrypted with a certificate that you keep in a third place. **A dump without its key ring restores every row but no secret**: the operators would have to set each secret again. Never delete a key from the volume by hand.
- **`restore-drill.sh`** is the proof. It restores into a scratch database next to the live one (the live data is never touched) and says PASS only when the checksum, the restore, the latest migration and the row count of every table match the manifest and the key ring is there. **A backup that was never restored is a hope: run the drill after every backup.**
- **Schedule them.** For example, in `/etc/cron.d/app-backup` (a backup every night and the drill right after). Both write to a log, and the `||` part prints one line **only when something failed**, which is the one thing cron mails (to the address in `MAILTO`, if the machine can send mail) or you see in a monitoring of cron's output:

  ```
  MAILTO=you@example.com
  30 2 * * *  deploy  cd /home/deploy/app/deploy && { bash backup.sh && bash restore-drill.sh; } >> /var/log/app-backup.log 2>&1 || echo "The backup or the restore drill FAILED on $(hostname): see /var/log/app-backup.log"
  ```

  Without a mailer, watch the log yourself (`grep FAIL /var/log/app-backup.log`) or have your monitoring read the exit status of that command. A failure nobody is told about is no better than no backup.
- **Copy them off the machine.** A backup on the machine that fails is gone with it. Copy `deploy/backups` somewhere else after the backup, for example `rsync -a deploy/backups/ backup-host:/srv/app-backups/` or `rclone copy deploy/backups remote:app-backups`. Copy `deploy/key-backups` too, **to another place than the dumps**. The dumps hold all your tenants' data: encrypt them in transit and at rest (for example `age` or your storage's own encryption), and limit who can read the folder.
- **Point-in-time recovery** (WAL archiving) is not part of this kit. If losing a day of data is too much, add it at the PostgreSQL level (pgBackRest or WAL-G) and keep these dumps as the simple second line.
- **Recovering** (a lost disk, a bad change, a new machine): install the stack as in steps 2 to 4 on the new machine, copy a dump with its `.counts` and `.sha256` there, then

  ```bash
  docker compose up -d postgres
  bash restore.sh /path/to/app-<time>.dump     # asks you to type the name of the database; --yes is for scripts
  ```

  `restore.sh` checks the checksum and that the file is a readable archive, **then** stops the host, drops and recreates the database, restores it, runs the migrations (a current dump needs none; an older one is brought forward) and starts the host again. Practise this once on a spare machine before you need it.

## 8. Logs, health and telemetry

- **Logs** are JSON, one line each, on the container's output: `docker compose logs -f host`. A line written while a request runs carries its `TraceId`, the id that the error response of that request quotes as `traceId`: that is how a support reference becomes the lines of the host. Docker keeps these logs per container; set a log driver or rotation in `compose.yaml` (`logging:`) for a long-running machine, or ship them with your usual agent.
- **Health**: `/health/live` (the process answers; the image's `HEALTHCHECK` calls it, so `docker compose ps` shows the host as `healthy`; Compose needs no `healthcheck:` block of its own for the host) and `/health/ready` (the database answers and no migration is pending).
- **The outbox does not grow for ever**: every event the application publishes is a row in `eolent_outbox` until it is delivered, and delivered rows are deleted by the host after `OUTBOX_RETAIN_DELIVERED` (seven days) in batches, once an hour; a log line says how many went. A row that is waiting, has failed or is **dead** is never deleted: a dead one is logged as an error when it dies and stays for you to look at (`select id, type, attempts, last_error from eolent_outbox where dead`).
- **Telemetry**: set `OTEL_EXPORTER_OTLP_ENDPOINT` (and `OTEL_SERVICE_NAME`) in `.env` and the host exports traces and metrics over OTLP; with nothing set, nothing is exported.

## 9. A checklist before you let people in

- [ ] `.env` is not in git and is readable by you only; the database password is long and random.
- [ ] `AUTHENTICATION_AUTHORITY` is **https**; nothing from the reference setup is in use (its host operator, its test users, `Identity:Seed`: the host refuses to start with the seed enabled in Production).
- [ ] `Identity:AutoProvision` is off (it is, unless you set it): people are invited.
- [ ] Only ports 80 and 443 (tcp, and udp 443 for HTTP/3) are open at the firewall; the database and the host are not published (they are not, in `compose.yaml`).
- [ ] The refresh token's lifetime and rotation are set at your provider as "Sign in in production" in docs/agents/sign-in.md says.
- [ ] A backup ran, **the drill said PASS**, and a copy is somewhere else.
- [ ] You know who gets the log line when a backup or the drill fails.

## From one organisation to many tenants (single to multi)

This application is a single deployment: all of its data belongs to the built-in tenant (`Eolent:Tenancy:BuiltInTenantId` in `appsettings.json`). It can become a multi deployment later, keeping that data, because every tenant-scoped row already carries the built-in tenant's id. The move is one change of configuration and one restart. **The other direction, from multi to single, is not supported.**

1. **Before anything else, the sign-in.** In a multi deployment a token without a `tenant_id` claim belongs to a host principal, not to a user. So the users of the built-in tenant need the claim in their tokens before the switch, with the built-in tenant's id as its value.
   Your identity provider needs a claim action or token enrichment for it.
2. **Stop the application.**
3. **Make one change to the code and the configuration:**
   - add the tenants module: the package `Eolent.Tenants`, `modules.AddModule(new TenantsModule())`, `app.MapEolentTenants()` and `builder.Services.AddEolentPermissionTenantSwitch()`;
   - in `Eolent:Tenancy`, set `Mode` to `Multi` and remove `BuiltInTenantId` and `BuiltInTenantName`;
   - remove `Identity:Bootstrap:TenantAdministrators` (`ADMINISTRATOR_EMAIL`): a multi host refuses it;
   - set the first-tenant bootstrap to the built-in tenant: `Tenants:Bootstrap:Enabled` `true`, `Id` = the former `BuiltInTenantId`, a `Slug` and a `Name`, and `RequireAdministrator` `false`. The administrators the tenant has stay administrators.
4. **Migrate.** Add and apply the migration that creates the tenants module's tables: `eolent migrations add AddTenants`, then the `migrate` service as in an upgrade.
5. **Start the application.** The bootstrap creates the built-in tenant as an ordinary tenant with the same id. Nobody is invited again, and the existing users, roles and invitations stay as they are.
6. **Register a host operator** (`Identity:Bootstrap:HostOperators`) to create further tenants through the API.

The integration test `SingleToMultiTests` of eolent-dotnet checks the heart of steps 3 and 5. It writes in single, then a multi host with the tenants module and that bootstrap reads the same data, on one in-memory database. Steps 1, 2, 4 and 6 are yours: the claim at the sign-in, the stop, the migration (which `eolent migrations add` makes from the model, as for any module) and the host operator.

## When something is wrong

| What you see | Likely cause |
|---|---|
| `migrate` exits 1, "has no migration yet" | step 1 was skipped: create the first migration and rebuild |
| `migrate` exits 1, "created from the model" | the database was made by a Development host (`EnsureCreated`) and cannot be migrated: **if it holds nothing you need**, remove just the database volume (`docker compose down`, then `docker volume rm <project>_postgres-data`, the project being the name in `compose.yaml`) and start again; **if it holds data**, take a backup first and treat it as a restore into an empty database |
| the host is not ready, `migrations_pending` | `migrate` did not run or failed: `docker compose run --rm migrate` |
| `docker compose up` stops at once with "set AUTHENTICATION_AUTHORITY in .env" (or `AUTHENTICATION_AUDIENCE`, `POSTGRES_PASSWORD`) | that variable is empty or missing in `.env`: compose refuses it before any container starts |
| the host exits at start, "Set Authentication:Authority (an absolute URL)" | `AUTHENTICATION_AUTHORITY` is set but is not an absolute URL (for example it has no `https://`) |
| every call answers 401 after sign-in | the audience is wrong, the token names a tenant other than the built-in one, or the person has no invitation (see step 5) |
| Caddy has no certificate | the domain does not point at this machine, or ports 80 and 443 are not reachable |
| `docker compose up --build` fails while it builds the web image, "Set VITE_AUTHORITY, VITE_CLIENT_ID and VITE_SCOPE" | `WEB_CLIENT_ID` or `WEB_SCOPE` is still empty in `.env` (`.env.example` ships them empty): the web project cannot sign in without them, so the build refuses |
| the web page loads but sign-in fails at once | `WEB_CLIENT_ID` or `WEB_SCOPE` is wrong, or the redirect URIs at the provider differ from `https://<domain>/callback` |

## What this does not cover

Several host instances or a high-availability database; zero-downtime upgrades; a secrets manager (the `.env` file is the secret store here); deploying the identity provider (use its own guide); point-in-time recovery and off-host copies (described above, not scripted); Kubernetes; Windows containers. The design and the reasons are in `docs/plans/deployment-kit.md` of the Eolent repository.
