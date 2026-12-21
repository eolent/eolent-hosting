# The image of the EolentHosting host (docs/plans/deployment-kit.md of eolent-dotnet). Build it from the folder of the solution:  docker build -t eolenthosting-host .
# The Eolent packages come from the sources of nuget.config (nuget.org; a local feed inside this folder only when you build the packages yourself from code that is not released).

# The files that decide a restore (projects, lock files, Directory.*.props, nuget.config, the local feed folder, if there is one) are picked out first, so that an edit of code does not restore the packages again.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS inputs
WORKDIR /ctx
COPY . .
RUN mkdir /inputs && find . -type f \( -name '*.csproj' -o -name 'packages.lock.json' -o -name 'Directory.*.props' -o -name 'Directory.*.targets' -o -name 'global.json' -o -name 'nuget.config' -o -path './.nuget-feed/*' \) -exec cp --parents {} /inputs \;

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
# The host project: the single-tenant host by default; the multi-tenant one is built with --build-arg HOST_PROJECT=EolentHosting.HostMulti
ARG HOST_PROJECT=EolentHosting.Host
WORKDIR /src
# Lock files are committed (`dotnet restore` writes them) and the restore holds to them. A feed folder inside this folder (.nuget-feed) is for packages you built yourself.
COPY --from=inputs /inputs ./
RUN dotnet restore src/${HOST_PROJECT} -p:RestoreLockedMode=true
COPY . .
# The commit this image is built from (docs: DEPLOYMENT.md, "Which version runs"): it ends up in the assembly's informational version and in the image label below. deploy/compose.yaml passes it (SOURCE_REVISION); without it the version says `unknown`.
ARG SOURCE_REVISION=unknown
RUN dotnet publish src/${HOST_PROJECT} -c Release -o /out --no-restore -p:SourceRevisionId=${SOURCE_REVISION}

# Alpine: its busybox has the wget that the health check below uses. The host runs as the image's own unprivileged user.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine
ARG SOURCE_REVISION=unknown
ARG HOST_PROJECT=EolentHosting.Host
LABEL org.opencontainers.image.revision=${SOURCE_REVISION} org.opencontainers.image.source=https://github.com/eolent/eolent-hosting
WORKDIR /app
# Npgsql loads the Kerberos library when it connects (an Alpine image does not have it, and the host would fail at its first database call).
RUN apk add --no-cache krb5-libs
COPY --from=build /out .
# PGGSSENCMODE=disable: by default Npgsql first asks for Kerberos (GSSAPI) encryption of the connection, and on this image that call crashes the process now and then (exit code 139, at the first database call).
# TLS is not affected: that is the connection string's SSL Mode. deploy/compose.yaml sets none, so Npgsql's default applies (TLS only if the database offers it).
# Set the variable to prefer only where the database asks for Kerberos encryption, on an image whose GSSAPI works.
ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_URLS=http://+:8080 \
    DOTNET_gcServer=0 \
    PGGSSENCMODE=disable
# The Data Protection key ring (Eolent:DataProtection:KeysPath): a named volume mounted here takes the folder's owner when it is first created, so the unprivileged user can write its keys.
# The same holds for /uploads, the uploaded source archives (Applications:UploadsPath).
RUN mkdir /keys /uploads && chown "$APP_UID" /keys /uploads
USER $APP_UID
EXPOSE 8080
# Liveness only: a database outage must not make the container restart in a loop (readiness is /health/ready, for the proxy and the operator).
HEALTHCHECK --interval=15s --timeout=3s --start-period=20s --retries=3 CMD wget -q -O /dev/null http://localhost:8080/health/live || exit 1
ENV HOST_DLL=${HOST_PROJECT}.dll
ENTRYPOINT ["sh", "-c", "exec dotnet \"$HOST_DLL\" \"$@\"", "--"]
