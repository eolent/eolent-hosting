# First deploy from a laptop: the test

How to try `eolent login` and `eolent deploy` (and the same through the tool server) against a running Console, from a computer that is not the server. Written after the whole flow had been run against a local Console, a stand-in identity provider and a fake operator; this guide is for the first run against a real installation, the real identity provider and the real operator.

Nothing in it needs the server's address in a repository: use your Console's address wherever `<console>` stands (a full `https://` address).

## What the server needs first

1. **The Console at current `main`** of this repository (the endpoint `GET /api/v1/cli/configuration`, the own-domains switch and the renderer fix are all in it). The Console runs a build of this repository: deploy it the way the installation is usually updated, and publish the operator again.
2. **`Applications__Cli__ClientId`** set on the Console (and `Applications__Cli__Scope` when the default `openid profile email offline_access` does not give a token for the Console). Until it is set `eolent login` is answered `this installation does not allow the command line yet`.
3. **A public client at the identity provider** with the device flow switched on (Entra ID: _Authentication_, _Allow public client flows_: yes; the client has no secret). Its id is the value of `Applications__Cli__ClientId`. The access token it gives must have the Console's audience (`Authentication:Audience`) and the claims the Console reads (`email`, and the claim for a verified address); **this part has not been tried against Entra yet**: it is the most likely place for a first failure.
4. **You are known to the Console**: invited by an administrator, or `Identity:AutoProvision` on (it is on in a Development installation).
5. **The Console accepts only applications of its own Eolent version** (today `0.2.0-alpha.9`, the `EolentVersion` of `Directory.Packages.props`). `eolent new` without `--eolentVersion` makes an application of the newest version, and the upload is refused (`The Eolent version is not supported`). Use `--eolentVersion` as below until the Console moves to a newer version.

Check 1 to 3 from any computer; it needs no sign-in:

```bash
curl -s <console>/api/v1/cli/configuration
```

It answers a JSON object with `authority`, `audience`, `clientId` and `scope`. A `404` means the client id is not set.

## Install the command line (until it is released)

The released `Eolent.Cli` on nuget.org (0.2.0-alpha.12) does not have `login` and `deploy` yet. Either of these works.

**A. A packed tool** (the computer you test on needs only the .NET 10 SDK). On a computer with a clone of `eolent/eolent-dotnet` at `main`:

```bash
dotnet pack src/Eolent.Cli -c Release -p:Version=0.2.0-alpha.12-login.1 -o ./nupkg
```

Copy `nupkg/Eolent.Cli.0.2.0-alpha.12-login.1.nupkg` to the test computer, then there:

```bash
dotnet tool install --global --add-source <folder with the nupkg> Eolent.Cli --version 0.2.0-alpha.12-login.1
eolent login status        # "Not signed in" is the right answer now
```

**B. From a clone**, `dotnet run --project src/Eolent.Cli -- <command>` in place of `eolent <command>` (the clone's `global.json` names the SDK; a newer feature band is fine).

## The test, step by step

Use a folder of your own for the application. Each step says what you should see.

**1. Sign in.**

```bash
eolent login <console>
```

It prints `To sign in, open <address> and enter the code <code>`; do that in any browser, with the account you are known by. The command ends with `[done] edit: .../.eolent/credentials.json` and `Next: eolent deploy`. Then:

```bash
eolent login status
```

`signed in; the access token ends ...`. The file `~/.eolent/credentials.json` is readable by you alone (mode 600), in a folder of mode 700.

**2. Make an application the Console accepts.**

```bash
dotnet new install Eolent.Templates::0.2.0-alpha.9
eolent new Shop --eolentVersion 0.2.0-alpha.9
cd Shop
dotnet tool install --global dotnet-ef        # once
eolent migrations add Initial                 # a deployment needs a first migration
```

**3. See what a new application needs.**

```bash
eolent deploy --server <console> --app shop
```

You should see the pack step (about 40 files, with what was left out), the application created, the source uploaded, and then a stop: `The application needs values for: AUTHENTICATION_AUTHORITY, AUTHENTICATION_AUDIENCE, WEB_CLIENT_ID, WEB_SCOPE, ADMINISTRATOR_EMAIL ...`, exit code 1. That is the right answer: the command makes up no values.

**4. Deploy it for real.** Give the values (the first four describe the application's own sign-in; any test values will do for a first run, the last is the person who administers it):

```bash
eolent deploy --app shop \
  --set AUTHENTICATION_AUTHORITY=<issuer url> --set AUTHENTICATION_AUDIENCE=<audience> \
  --set WEB_CLIENT_ID=<client id> --set "WEB_SCOPE=openid profile email" \
  --set ADMINISTRATOR_EMAIL=<your address>
```

It follows the deployment (progress step names appear on the error stream) and ends `online at https://shop.<apps domain>`, exit code 0; `eolent.json` of the folder gets `hosting.application`, so later runs need no `--app`. Open the address in a browser.

**5. Deploy again** after changing any file: a second release, the same address; running it twice without a change makes the same archive (same `sha256` in the pack and upload steps).

**6. A failure reads well.** Put a syntax error in `src/Shop.Host/Program.cs` and run `eolent deploy`: the deployment fails at the step `Build`, the end of the build log is printed, exit code 1; the build fails before the deployment, so the release that runs is not touched. Fix it and deploy again.

**7. The other options.** `eolent deploy --no-wait` (returns when the deployment has started, the id is in `--json` as `data.deploymentId`), `--dry-run` (changes nothing), `--json` (one report on stdout), a wrong name (`--app Console`: exit code 2).

**8. The tool server.** The template's `.mcp.json` starts the released tool (`dnx Eolent.Cli@0.2.0-alpha.12 ...`), which has no `deploy` yet. For the test change it to start the packed one:

```json
{ "mcpServers": { "eolent": { "type": "stdio", "command": "eolent", "args": ["mcp"] } } }
```

Then an agent in the application's folder gets the tools. Ask the agent whether the command line is signed in (the tool `login_status`) and to deploy (the tool `deploy`; it follows the deployment for up to 10 minutes). A secret is given by name and read from the environment of the tool server, never from a message.

**9. Sign out.** `eolent logout <console>`; `eolent login status` says `Not signed in`.

Exit codes of `deploy`: 0 online (or started with `--no-wait`), 1 failed, 2 wrong command line, 3 not signed in or refused.

## What has been run already, and what not

Run against a local Console (this repository at `main`), a stand-in identity provider with the device flow and a fake operator: login, status, logout, token renewal after the access token ended (refresh token rotated), `EOLENT_TOKEN` with `EOLENT_SERVER`, a refusal of a non-https address, the first deploy with the settings answer, the deploy with values, a second release, a failed build with its log, `--no-wait`, `--dry-run`, `--no-create`, the tool server's `login_status` and `deploy` (a secret from the environment reached no log), the address of a deployed application.

**Not run:** the real identity provider (Entra) and its device flow; the real operator and engine (an actual build, migration and routing); the Console behind the shared proxy; a deployment of a real application over the network.

## If something fails: what to send back

- The command's output with `--json` added (the report has every step), with nothing from `~/.eolent/credentials.json`.
- `eolent login status`.
- For a failed deployment: `GET <console>/api/v1/applications/<id>/deployments` (state, step, failure code, log tail), and the operator's log around the time.
- For a sign-in failure: the text of the error, and what `curl -s <console>/api/v1/cli/configuration` answers.

Never send a token or a secret value. The command prints neither; if one ever appears in an output, say so, that is a bug.
