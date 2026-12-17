# What the engine's HTTP API does (B7b)

Checked on 2026-12-17 against a Komodo 2.4.0 started for the purpose (Core, Periphery and its database, in containers of their own, removed afterwards). Written from the API's documentation and from what the running server answered. **No code of Komodo is used**; the adapter's client is ours, over `HttpClient`.

## Wire

| | |
|---|---|
| Call | `POST <core>/<group>/<RequestName>` with the **request's own fields as the JSON body**, for example `POST /execute/DeployStack` and `{"stack":"app-x"}`. The wrapper `{"type":..., "params":...}` that the documentation page describes is **not** accepted by `/execute`, `/read` and `/write` (a request to `/auth` with it answers 405). Groups: `read`, `write`, `execute` |
| Authentication | `X-Api-Key` and `X-Api-Secret` (the documentation); the check used a login token in `Authorization`. **The key and secret form is not tried yet** (B7c, on the server). The operator's own setting names the variables that hold them |
| Errors | A status other than 200 with `{"error":..., "trace":[...]}` |
| Execute | Answers at once with an **Update** (`status` `InProgress`); `POST /read/GetUpdate` with `{"id":<the update's _id.$oid>}` until `status` is `Complete`, then `success` and `logs` (each: `stage`, `command`, `stdout`, `stderr`, `success`) |
| Ids | Names work where an id is asked (`"stack":"<name>"`, `"build":"<name>"`) |

## What each call needs

| For | Calls | Notes |
|---|---|---|
| Build | `CreateBuilder` once (`{"name":..,"config":{"type":"Server","params":{"server_id":..}}}`), `CreateBuild` / `UpdateBuild` (`files_on_host: true`, absolute `build_path` below Periphery's root, `dockerfile_path`, `image_name`, `version: {major,minor,patch}`, `auto_increment_version: false`, `skip_secret_interp: true`, `image_registry: []`), `RunBuild {build}`, `CancelBuild {build}` | Images are tagged `<name>:<major>`, `:<major>.<minor>`, `:<major>.<minor>.<patch>` and `:latest`. A cancelled build ends with `success: false` and the stage `Build Cancelled`. A failed build has the compiler's output in `logs` |
| The digest of what was built | **The build's log**: the line `exporting manifest list sha256:<64 hex>` of the last stage names the digest that `docker images --digests` shows. A server whose build tool does not print it must fail the build with `Operator.Engine.Failed` and a text that says so, never guess | Repeat on the server's own builder (`docker-container` driver, `--load`), whose line may differ: B7c |
| Deploy | `CreateStack` / `UpdateStack` (`server_id`, `project_name`, `file_contents` = the rendered file, `environment` = the env file's text, `skip_secret_interp: true`, `auto_pull: false`), `DeployStack {stack}`, `RunStackService {stack, service, command, no_tty, no_deps, env}` (the migration step), `StartStack`, `StopStack`, `DestroyStack`, `DeleteStack` | `RunStackService` returns the container's own output in `logs[].stdout`. A stack that was stopped reads `Exited` |
| Observe | `ListStackServices {stack}`: per service `state` (`Running`, `Unknown`...), `container.state` (`running`, `exited`), `container.stats.mem_usage` (text such as `1.7MiB / 64MiB`), `container.created` | One call per stack; a destroyed stack has `container: null` |

## What this changes in the plan

1. The wire is simple enough for a client of our own with a recorded request and answer per call (one JSON file each, from this check).
2. B7b is two steps: **B7b1** (the client, build, start, stop, prune, observe) and **B7b2** (deploy: migration step, the migration read before and after through the database, confirm through `/health/ready`, restore).
3. The digest comes from the build log (above); the key and secret and the server's own builder are checked in B7c.
4. **Deleting an image** (`DeleteImage {server, name}`) removes one tag (checked on the first real server: `docker image rm -- <name>`, answer "Untagged"). `ListDockerImages {server}` shows **one entry per image with a `tags` list** (a release built again from the same source is the same image, so releases 8 and 9 were one entry with six tags). The adapter judges each listed tag on its own: a tag of this application's `host` or `web` that is `latest` or of a release that is not kept goes. It does not derive tags from a release number.
5. **The environment** of a stack (`environment`, the text of the file compose reads) is written by the engine with a line of its own comment on top, and **it cuts a line at a white space followed by `#`**, inside quotes too. Everything else came back unchanged from compose in a test with quotes, apostrophes, `$`, `\`, `=`, `;`, tabs and edges of white space, written as: single quotes when there is no apostrophe, otherwise double quotes with `\`, `"` and `$` escaped (`$` as `$$`). A value with a white space and then `#` is refused by the adapter with `Operator.Render.Refused` and is never changed.
6. **Putting a release back** needs the file and the environment of the one before, which the engine has: the adapter reads them (`GetStack`) before it writes the new ones.
7. Confirm needs a way from the operator to the application's `/health/ready`. It is a setting of the operator (an address with the container's name in it) that B7c fills, because it depends on where the operator runs.
8. **Removing an application (A5) uses four calls that are not tried on a real engine yet:** `read/ListStacks` (tried), then `execute/DestroyStack {stack}`, `read/ListDockerVolumes {server}` and `execute/DeleteVolume {server, name}` for each volume whose name starts with `<stack>_` (a compose project names its volumes so), and `write/DeleteStack {id}` so that the name is free again. The stand-in test follows this reading of the engine's documentation; **the first run on the server (B7c, TRIAL.md) has to confirm the names, the volume naming and that `DestroyStack` does not already remove volumes.**
9. **First real removal (2026-12-17):** the containers, the network of the stack, the database and the login went; `DeleteVolume` works (`docker volume rm`), but the key ring volume is named by the file (`eolent-<app>-keys`) and does not begin with `<stack>_`, so it stayed: the adapter now deletes it by that name (`Names.KeysVolume`). The images stayed because only the first tag of an entry was read (point 4).
