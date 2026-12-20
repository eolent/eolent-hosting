# The image of one of the two login services (docs/login.md). Build it from the folder of the solution, choosing the service with PROJECT:
#   docker build -f Dockerfile.login --build-arg PROJECT=EolentHosting.Login     -t eolenthosting-login .
#   docker build -f Dockerfile.login --build-arg PROJECT=EolentHosting.LoginGate -t eolenthosting-login-gate .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS inputs
WORKDIR /ctx
COPY . .
RUN mkdir /inputs && find . -type f \( -name '*.csproj' -o -name 'packages.lock.json' -o -name 'Directory.*.props' -o -name 'Directory.*.targets' -o -name 'global.json' -o -name 'nuget.config' \) -exec cp --parents {} /inputs \;

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG PROJECT
WORKDIR /src
COPY --from=inputs /inputs ./
RUN dotnet restore src/${PROJECT} -p:RestoreLockedMode=true
COPY . .
ARG SOURCE_REVISION=unknown
RUN dotnet publish src/${PROJECT} -c Release -o /out --no-restore -p:SourceRevisionId=${SOURCE_REVISION}

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine
ARG PROJECT
ARG SOURCE_REVISION=unknown
LABEL org.opencontainers.image.revision=${SOURCE_REVISION} org.opencontainers.image.source=https://github.com/eolent/eolent-hosting
WORKDIR /app
# Npgsql loads the Kerberos library when it connects (the login page; harmless for the gate).
RUN apk add --no-cache krb5-libs
COPY --from=build /out .
ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_URLS=http://+:8080 \
    DOTNET_gcServer=0 \
    PGGSSENCMODE=disable \
    SERVICE_DLL=${PROJECT}.dll
# The key ring of the page's secret settings (Eolent__DataProtection__KeysPath): a named volume mounted here takes the folder's owner.
RUN mkdir /keys && chown "$APP_UID" /keys
USER $APP_UID
EXPOSE 8080
HEALTHCHECK --interval=15s --timeout=3s --start-period=20s --retries=3 CMD wget -q -O /dev/null http://localhost:8080/healthz || exit 1
ENTRYPOINT ["sh", "-c", "exec dotnet \"$SERVICE_DLL\" \"$@\"", "--"]
