# B8a: `eolent login` and `eolent deploy`

The plan of step B8a ([first-build.md](first-build.md)): a coding agent on a laptop puts an application online and repairs a failed build without help. The work is in the public `Eolent.Cli` of the .NET stack (`eolent-dotnet`), as commands of `eolent` and as tools of `eolent mcp`; this repository (private) gets the small changes of the Console that it needs. Nothing of how the hosting is built is written into the public repository: the command line speaks to the Console's API, which is documented there and is the same for anybody who runs the Console.

## What a person sees

```
eolent login https://console.example.org        # once; a code and an address to open in a browser
eolent deploy                                   # in the application's folder
```

`deploy` packs the folder, finds or creates the application, uploads, starts the deployment, follows it, and prints the address or the reason it failed. The agent calls the same through the tool server (`deploy`, `login_status`), and every command has `--json` and `--dry-run` like the others.

## Decisions (all with my recommended answer; change any before the build starts)

| # | Question | Answer |
|---|---|---|
| D1 | How does a laptop sign in? | The **device authorization grant** (RFC 8628) at the Console's identity provider: no browser has to be started by the tool, so it also works for an agent in a terminal or over SSH. The command prints the code and the address, polls, and stores the result. Entra ID, Keycloak and ZITADEL all offer it; the provider's own metadata (`device_authorization_endpoint`) says whether it does, and `login` refuses with a clear text when it does not. |
| D2 | How does `login` know the provider? | The Console answers an **anonymous** `GET /api/v1/cli/configuration` with the authority, the audience, the client id and the scope that a command line uses. It holds no secret. The client id is a **public client** the operator of the installation registers once (device flow enabled); the installation's configuration names it (`Applications__Cli__ClientId`; not a setting, because a setting belongs to a tenant and nobody is signed in when `login` asks), and the endpoint answers 404 until it is set, which `login` reports as "this installation does not allow the command line yet". |
| D3 | Where are the tokens kept? | In `~/.eolent/credentials.json` (mode 0600; the folder 0700), one entry per Console address: the refresh token, the access token and its expiry. Not in the application's folder, so they can never be packed or committed. A tool that gets the OS keychain for free is not worth a native dependency in a tool that must run under `dnx`. `eolent logout` deletes the entry. The tool server never prints a token (its redactor already knows the shape). |
| D4 | Which Console does `deploy` use? | The only one logged in; with several, `--server` or the `EOLENT_SERVER` variable. The choice is **not** written into `eolent.json` (that file goes into the upload). |
| D5 | Which application? | By short name: `--app <slug>`, else the slug in `eolent.json` under `hosting.application` (written by the first successful `deploy`, which is allowed because the file is public information), else the folder's name lower-cased **if that is a short name by A1 of the PRD** (2 to 40 lower-case letters, digits and hyphens, starting with a letter, not ending with a hyphen, not a reserved name such as `console`, `www`, `api` or `internal`, not starting with `xn--`). If it is not, the command stops with a message asking for `--app`: the name is permanent, so nothing is derived or changed silently. If it does not exist, `deploy` creates it with the modes of `eolent.json` (`tenancy`, sign-in) and says so; `--create` is not needed and `--no-create` refuses. |
| D6 | What is packed? | The folder as a `.tar.gz` **without**: `.git`, `bin`, `obj`, `node_modules`, `.vs`, `.idea`, `deploy/.env`, every `.env*` and `*.pem`/`*.key`, `*.sqlite`/`*.db`, `*.log`, `web/dist`, the backup folders, and `*.user`. A file larger than 20 MB is named and left out unless `--include-large`. The list it left out is printed, because a missing file is the first thing a failed build asks about. The Console checks again (U4); the command line never relies on that. On macOS the archive is made without AppleDouble files (`._*`), which the trial found. |
| D7 | Settings of a new application? | The Console's `409 SettingsMissing` names what is missing. `deploy` prints it and takes `--set NAME=value` (repeatable) for settings and `--secret NAME` for a secret read from the environment variable of that name or from a prompt (never from an argument, so it is not in the shell history). `--set` values come from the person; the tool invents none. |
| D8 | A rollback that needs confirmation (D7 of the PRD: newer migrations were applied)? | The Console refuses without the confirmation, and `deploy` of a release that needs it reaches the same refusal. `deploy --confirm-migrations` sends the confirmation (`confirmMigrations` of the deployment request); without it the refusal is printed as it is, with the sentence that says what to check. A normal deploy of new source has no such question: the PRD has no rule that it does, and this slice does not add one. |
| D9 | How is the deployment followed? | Polling `GET .../deployments/{id}` every 2 seconds (the API has no stream yet), printing each step once, with a total time-out of 30 minutes (`--timeout`). With `--no-wait` it prints the deployment's id and ends. Exit codes: 0 online, 1 failed (the step, the failure code and the log tail are printed; with `--json` they are in the report), 2 the command line is wrong, 3 not logged in or refused. |
| D10 | A build error for an agent | The log tail the Console keeps (secrets already removed on the server) is in the report as `logTail`, and the failing step and code as `step` and `failureCode`, so that an agent can read, fix and run `deploy` again. The upload is stored once for the same content (U5), so a repeat with no change is quick. |

## Slices (each one PR; the first two in this repository)

1. **C1 (this repository):** `GET /api/v1/cli/configuration` (anonymous, 404 when the client id is not configured), the configuration values, the PRD text (K1) and tests; the product text in the PRD (a section "Command line").
2. **E1 (`eolent-dotnet`):** `login`, `logout`, `login_status`: discovery, the device flow with polling and its errors (`authorization_pending`, `slow_down`, `expired_token`, `access_denied`), the credential file, refresh. Tests against a fake provider and a fake Console in memory; no network.
3. **E2:** `deploy`: pack (D6), find or create (D5), upload, deployment, follow, report (D7 to D10). Tests with a fake Console that returns each kind of answer: a missing setting, a refused archive, a build that fails with a log tail, a migration that needs confirmation, a time-out.
4. **E3:** the tool server's `deploy` and `login_status` tools: the same code, the confinement and the redactor of the existing tools; a tool never starts a deployment without the arguments that the command needs.
5. **E4:** the guide for the agent in `AGENTS.md` and the Claude plugin's skill: how to read a failed `deploy` and repair it. Then a trial: a coding agent on a laptop puts an application online and repairs one broken build, recorded in the learning log.

## What this does not do

- No Kotlin command line yet: the .NET tool is the one the first applications use; the Kotlin stack follows with the same Console API.
- No `logs` (step B10) and no rollback command yet; the API has rollback and the command follows with B10.
- No browser-started login and no service account: a build server uses a token it gets from its own identity provider and `EOLENT_TOKEN`, which E2 also accepts and which skips the stored credentials. This is the way for CI and is cheap.

## Risks

- A provider without the device flow cannot be used from the command line. The message says so and names `EOLENT_TOKEN`.
- Entra needs "allow public client flows" on the registration of the command line's client; the installation's guide says so (a line of the first-run notes).
- The first `deploy` of an application with a web project builds a web image and is slow (about a minute and a half on the trial server); the printed steps say what it is doing.
