# Console screens for applications

Written 2026-12-19. The Console's web shows only the platform screens of the Eolent kit (Users, Roles, Audit log, Jobs, Settings). The Applications module (applications, uploads, deployments, releases, tasks, settings, secrets, domains, egress, the server report) is **API only**: the web project has generated list descriptors for it (`web/src/generated/lists.ts`) but registers no route. It was found on 2026-12-19, when a test application had to be created, uploaded and deployed by calling the API from the browser's session, and a failed build could be read only as JSON. This plan gives the module its screens. Nothing here is built.

## Who uses them, and what for

- **An operator of the installation** (today the administrator): sees every application, what runs, what failed and why, the server's memory against its limits, and the egress state; can stop, start, remove and change the egress switch; can deploy a test archive.
- **A customer** (later, once sign-up is open): sees and operates their own applications. The module's permissions already separate reading, operating, deploying, managing settings, domains and egress; whether a customer sees only their own applications is a question of ownership that the API does not carry yet (question 1).

The main way to deploy stays the command line and the agent's tool (`eolent deploy`); the screens are for looking, for operating, and for the person who has no command line at hand.

## What the API already gives (no backend work in S1 to S4; the two small gaps are named below)

| Screen part | Operations | Permission |
|---|---|---|
| List, detail | `GET /applications`, `GET /applications/{id}`, `/configuration` | `Applications.Applications.Read` |
| Deployments, releases, tasks | `GET` of each, with the log tail, `step`, `failureCode` of a deployment | `Applications.Applications.Read` |
| Deploy | `POST /uploads` (the archive), `POST /deployments`, `POST .../actions/cancel` | `Applications.Deployments.Create` |
| Start, stop, remove | `POST .../actions/{start,stop,remove}` | `Applications.Applications.Operate`, `.Remove` |
| Settings: list, add, change, remove | `GET/POST/PATCH/DELETE .../settings` | `Applications.Settings.Manage` (also for the list) |
| Secrets: list of names | `GET .../secrets` | `Applications.Applications.Read` |
| Secrets: set, replace, remove | `POST/PATCH/DELETE .../secrets` | `Applications.Settings.Manage` |
| Domains: list | `GET .../domains` | `Applications.Applications.Read` |
| Domains: add, remove | `POST/DELETE .../domains` | `Applications.Domains.Manage` |
| Egress: read | `GET /egress` | `Applications.Applications.Read` |
| Egress: switch an application, edit the allowed hosts | `PUT /applications/{id}/egress`, `PUT /egress/allowed-hosts` | `Applications.Egress.Manage` |
| Server | `GET /server` | `Applications.Applications.Read` |

## The screens

1. **Applications** (list): name, address (a link), wanted and observed state, egress (open or closed), memory limit. A search by name. The last deployment is **not** a column: the list answer has no such field and one request per row would be an N+1 pattern; it is on the detail. A later slice may add a last-deployment summary to the application record (a backend change) if the list needs it. Opening a row opens the detail.
2. **Application** (detail), with these parts:
   - **Overview**: the same facts, the undeployed-changes flag, the buttons the person's permissions allow (deploy, start, stop, remove, the egress switch).
   - **Deployments**: each with its state, step, failure code and, for a failed one, the log tail (secrets are already replaced by their names on the server), the release it built, and a **Deploy this release again** (a rollback is a deployment of an earlier release). A deployment that is waiting or running updates itself every few seconds.
   - **Releases**: number, when, the image state.
   - **Tasks**: what the operator was asked and what became of it, with the failure code.
   - **Settings and secrets**: settings with their values; secrets by **name only**, with set and replace, never a value shown. Domains with their check state.
3. **Deploy** (a dialog on the detail): choose a `.tar.gz`; the upload is checked by the server and the refusal reasons are shown in words, with the stable code (an archive that is too large is refused with the limit in the answer, and the dialog shows it then; no endpoint tells it beforehand, and adding one is not part of this plan), then deploy, with the checkbox for confirming migrations. Beside it a short note says how to pack with `eolent deploy`.
4. **Server**: memory total and free, the sum of the limits against it, when it was reported, and the egress allowed hosts (read for everyone who can read, edited by whoever holds `Applications.Egress.Manage`).

Every destructive action (remove, stop, replacing a secret, the egress switch from open to closed on a running application, which recreates its containers at the next deployment) asks first and says what will happen and whether it can be undone.

## How it is built

- With the kit's list and record components (`ListPage`, `RecordSection`), as the platform modules are: a frontend module `applications` in `web/src/modules/` registers the routes, the menu entry and the permission each needs, so a screen the person may not use never shows. Texts go into the message catalog in English and Czech, as the shell's.
- The generated client (`web/src/generated`) already has the operations; `eolent web sync` refreshes it. A module test (`modules.test.ts` style) asserts the routes, permissions and that no secret value is ever rendered.
- **To verify in S1:** that `ListPage` takes these generated lists as they are (they are sortable by `createdAt` only, no filters), and that the kit has a component for a file upload; if it has not, a plain file input inside the dialog is used.
- The browser never builds an image or a file name from the archive: everything comes from the server's answers, as in the CLI.

## Slices (each its own pull request)

| | What | Done when |
|---|---|---|
| **S1** | The Applications list and the read-only detail: overview, deployments with the log tail and the live update, releases, tasks; the menu entry; tests | a person with `Applications.Applications.Read` sees the real data and a failed build's reason; one without it sees no menu entry |
| **S2** | The actions: start, stop, remove, cancel, deploy again, the egress switch, and the **Deploy** dialog with the upload | the test application of 2026-12-19 can be created and deployed without the API; a refused archive shows its reason |
| **S3** | Settings, secrets (names only) and domains | a setting and a secret can be added, changed and removed; no secret value appears anywhere in the page or in a request log |
| **S4** | The Server page and the egress allowed hosts | the page shows the report; changing the allowed hosts makes the egress task and shows its result |

## Two details found in review

- **Changes need `If-Match`.** Changing or removing a setting, a secret, an application (patch), the egress mode and the other writes of the module declare `RequiresIfMatch`: the screens read the record, send its version as `If-Match`, and on a `412` (somebody changed it meanwhile) show the new values and ask again instead of overwriting. The generated client already carries the header.
  Exempt (no `If-Match`; a screen sends none): creating an application, a setting, a secret or a domain, an upload, a deployment, the actions start, stop, remove and cancel, and the edit of the installation's allowed egress hosts. Required: the patch of an application, the egress mode of an application, change and removal of a setting or a secret, removal of a domain.
- **Search.** The applications list is declared searchable (`q`, matched by name, one page), so S1 has a search box on it. The generated descriptor in `web/src/generated/lists.ts` lists no `q`: S1 first checks that the kit's list page sends it for this operation, and if not, the fix is in the generated contract, not the backend. The lists of deployments, releases and tasks are not searchable (sortable by `createdAt` only, no filters), so they have no search box; adding one would be a backend change in its own slice.
- **Why the log tail is safe to show.** The server replaces every secret in a deployment's log tail by its name before it stores it, so the screen shows the text as it is.

## Decisions proposed (to be confirmed)

- **A1. Operators first.** S1 to S4 are for people with the module's permissions; they see every application. A customer view follows the ownership decision (question 1).
- **A2. Names of secrets only.** A secret's value is never read back by the API and never shown; the screen offers set and replace.
- **A3. Polling, not push.** A running deployment is read again every 3 seconds, and stops being polled when it ends or the page is left; a push channel is not needed for this.
- **A4. The command line stays the main way to deploy.** The dialog exists for operators and for tests; it does not pack a folder (a browser cannot).

## Questions for David

1. **Who sees what?** Staff see everything (A1). When customers sign in to this Console, must each see only their own applications? That needs an owner on the application record (a backend change, in its own slice before the customer view). Recommended: yes, as its own plan after S4.
2. **Upload in the browser (S2)?** Recommended: yes, for operators and tests, with the command line as the documented main way.
3. **Czech and English from the start?** Recommended: yes, as the rest of the Console.
4. **Where in the menu?** Recommended: a top-level "Applications" entry above the administration group.
