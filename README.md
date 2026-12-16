# Eolent Hosting

Run your [Eolent](https://github.com/eolent/eolent) applications on your own server. Upload an application from the command line or your coding agent; it is built, migrated and started, gets its own address with a certificate, is backed up every night with a restore that is really tried, and can be exported complete at any time.

> **Status: first build.** Nothing is released and it does not deploy anything yet. The documents below say what it will do, and [the plan](docs/plans/first-build.md) says in which order.

## Who it is for

One team that runs its own applications on one Linux server. It is not a platform for hosting applications of people you do not know: everyone who may deploy here is trusted with the server's resources.

## Documents

| Path | What |
|---|---|
| [docs/modules.md](docs/modules.md) | The parts, how they work together, and the security model |
| [docs/prd/](docs/prd/README.md) | The requirements of each module |
| [docs/erd/](docs/erd/README.md) | The data design of each module |
| [docs/plans/first-build.md](docs/plans/first-build.md) | The steps of the first build |
| [docs/building-on-eolent.md](docs/building-on-eolent.md) | The build journal: what Eolent gave and what had to be written |

## The code

| Path | What |
|---|---|
| `src/EolentHosting.Host/` | The Console's host |
| `src/EolentHosting.Applications/` | The module `applications`: so far applications, their settings, secrets and own domains, and the uploads of their source |
| `web/` | The Console's web project |
| `tests/` | The tests; the architecture tests apply Eolent's layer rules |
| `deploy/`, [DEPLOYMENT.md](DEPLOYMENT.md) | The Console's own deployment kit from the Eolent template |

```bash
dotnet build
dotnet test        # needs Docker: the module's tests start a PostgreSQL
```

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Every commit is signed off. Licence: Apache-2.0. Support is by the community, through issues.
