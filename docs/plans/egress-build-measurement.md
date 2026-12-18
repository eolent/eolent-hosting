# Egress block, slice E4: what a build reaches

Written 2026-12-18. Part one is read from the files the system writes over every upload (`SystemFiles`), so it holds whatever the upload says. Part two is what a run on the server has to confirm. Part three is the decision proposed.

## 1. What a build can reach, from the files

The Dockerfiles, the ignore files and `nuget.config` are the system's own (U7): the upload's own are removed. So the steps are fixed; what the upload controls is the code those steps run.

| Step | Where it goes | Who runs it |
|---|---|---|
| Base images (`mcr.microsoft.com/dotnet/sdk`, `aspnet`, `node`, `caddy`) | the engine's Docker daemon pulls them, outside the build | the daemon, not the upload |
| `dotnet restore` (locked mode, source fixed to `api.nuget.org`) | `api.nuget.org` | the SDK; the **upload's project files** can add MSBuild targets that run here |
| `dotnet publish` | nothing needed | the SDK; **MSBuild targets and analysers of the upload run** |
| `apk add krb5-libs` (runtime stage) | the Alpine package mirror | fixed line |
| `npm ci` (web) | the hosts of the lock file: `registry.npmjs.org`. **The operator refuses a lock file that names a package from anywhere else** (any `resolved` that is not `https://registry.npmjs.org/` or a relative file below the web folder, or a `version` that is a URL or git address, in the lock file or in `npm-shrinkwrap.json`), so a git or URL dependency fails the build with `NpmPackageFromOtherSource`; the paid hosting lifts it with `OPERATOR_BUILD_SOURCES=open` | npm; **`postinstall` scripts of any dependency run** |
| `npm run build` | nothing needed | **the upload's own `package.json` script and Vite config** |

What this says: the .NET steps are fixed to `api.nuget.org` and the Alpine mirror; the npm step is held to `registry.npmjs.org` by the lock-file check (the upload decides the hosts only in a lock file, and the operator now refuses any other), which stops where packages come from, not what their scripts do: only a list held by the proxy (option B) bounds what the running scripts reach. A build runs code of the upload at three points (MSBuild, npm install scripts, the web build script), and today those have a route to anywhere. The builder's limits (memory, processors, no secret, R1) hold them; the route out is the open risk.

## 2. To confirm on the server (not done yet)

Run one .NET build and one with a web part while watching the builder's traffic, and write the hosts into the table above:

```bash
# on the server, as root; the build network is the one the builder's containers use
docker network ls
tcpdump -n -i any 'not port 22' -w /tmp/build.pcap &   # then start a deployment from the Console, stop tcpdump when it ends
tcpdump -n -r /tmp/build.pcap 'tcp[tcpflags] & tcp-syn != 0 and tcp[tcpflags] & tcp-ack == 0' | awk '{print $5}' | sort | uniq -c | sort -rn | head -40
```

Expected for the template: the addresses of `api.nuget.org`, `registry.npmjs.org`, the Alpine mirror and the registries of the base images. Anything else is a finding. Remember that this shows one upload: a web upload can name other hosts in its lock file, which only the proxy list stops. Also confirm: whether the build's containers can be given a proxy and a network (the engine's builder options), and whether the base-image pulls of the daemon are outside the network of the build steps.

## 3. Decision proposed

Three options of G6:

- **A. Registry mirror.** We run our own mirror of NuGet and npm and the builder has no other route. Strongest, but a service to run and keep in step; not worth it for the first stage.
- **B. The same egress proxy with a second list for builds.** The build steps get the proxy variables (build arguments `HTTPS_PROXY` and `NO_PROXY` are predefined for Docker builds) and the builder's network has no other route. The list is ours and fixed (the hosts measured above), not per application. Cheap, uses what E2 and E3 built, and removes the route out of every one of the three places where the upload's code runs.
- **C. The isolated build worker of the hosting plan.** A separate machine for builds. The right end state when builds from strangers are many; a larger piece of work.

**Proposed: B now, C when there is a reason.** It is only as strong as the proxy list: a registry accepts a request to any path, so the block stops a miner and a general exfiltration, not a request that carries data in the path of a registry URL. The residual risk stays named in the PRD. Cost of B: a second filter file (`build-hosts`) and a second proxy listener on the builder's network (server scripts), one change of the builder's options, and the operator passing the proxy as build arguments (`OPERATOR_BUILD_ARGUMENTS` already exists for builder options). It is built (E5); the measurement in part two still needs a server session and corrects the list.

**Decided 2026-12-18 (David): B, built as slice E5** (see `egress-block.md`), before the measurement. The first list of build hosts is therefore from the table in part one and is to be corrected by the measurement in part two; a host a build needs that is missing makes the build fail with a refusal in the proxy's log, which is the failure that is wanted.
