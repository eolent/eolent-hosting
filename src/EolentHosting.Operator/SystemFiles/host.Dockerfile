# The system's own Dockerfile of an application's host (U7): the upload's own file is not used. The Eolent packages come from the public registries.

# The files that decide a restore (projects, lock files, Directory.*.props, nuget.config) are picked out first, so that an edit of code does not restore the packages again.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS inputs
WORKDIR /ctx
COPY . .
RUN mkdir /inputs && find . -type f \( -name '*.csproj' -o -name 'packages.lock.json' -o -name 'Directory.*.props' -o -name 'Directory.*.targets' -o -name 'global.json' -o -name 'nuget.config' \) -exec cp --parents {} /inputs \;

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# A build has no route out except the egress proxy, which lets through HTTPS to the hosts of builds only. The SDK would otherwise ask for the revocation lists of the package signers over plain HTTP (hundreds of refused requests, and a delay for each) and send telemetry:
# the lists are not asked for (the signature of a package is still checked), and the telemetry is off.
ENV NUGET_CERT_REVOCATION_MODE=offline \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1
# Lock files are committed (`dotnet restore` writes them) and the restore holds to them.
# The package source is nuget.org only: the system's nuget.config says so, and the restore property below holds even when a project or a Directory.Build.props of the upload sets its own sources.
COPY --from=inputs /inputs ./
RUN dotnet restore {{HOST_DIR}} -p:RestoreLockedMode=true -p:RestoreSources=https://api.nuget.org/v3/index.json -p:RestoreAdditionalProjectSources=
COPY . .
RUN dotnet publish {{HOST_DIR}} -c Release -o /out --no-restore

# Alpine: its busybox has the wget that the health check below uses. The host runs as the image's own unprivileged user.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine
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
ENTRYPOINT ["dotnet", "{{HOST_NAME}}.dll"]
