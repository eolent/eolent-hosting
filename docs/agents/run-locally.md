# Run it locally

Reference for the section "Run it locally" of [AGENTS.md](../../AGENTS.md).

You need an application (this one, from `dotnet new install Eolent.Templates` and `dotnet new eolent-app -n <Name>`, or `eolent new <Name>`), a PostgreSQL database and an identity provider. The quickest way is the **reference identity provider** (a local ZITADEL):

```bash
git clone https://github.com/eolent/eolent-dotnet && cd eolent-dotnet/deploy/reference-idp   # Docker, curl, jq and openssl are needed
IDP="$PWD"; ./up.sh && ./bootstrap.sh     # about a minute the first time; prepares the organisation Acme and admin@acme.test
docker run -d -e POSTGRES_PASSWORD=postgres -e POSTGRES_DB=app_dev -p 5432:5432 postgres:17-alpine
export $(./host-env.sh --single)          # issuer, audience, the built-in tenant set to Acme's id, admin@acme.test invited as the first administrator, AutoProvision off
cd <this application's folder> && ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/EolentHosting.Host     # listens on http://localhost:5000
# in another terminal:
TOKEN=$("$IDP/login.sh" admin@acme.test)      # IDP is the deploy/reference-idp folder from above
curl -H "Authorization: Bearer $TOKEN" http://localhost:5000/api/v1/me/access     # the administrator holds every permission; "tenancy": "single"
```

The first sign-in of `admin@acme.test` binds the invitation that `Identity:Bootstrap:TenantAdministrators` created, by the verified e-mail. Anyone else needs an invitation from that administrator (`POST /api/v1/users`). The reference provider puts Acme's id into its tokens as `tenant_id`; `host-env.sh --single` makes that id the built-in tenant's, so the claim matches (a token without the claim would be accepted too). The passwords are in `deploy/reference-idp/.stack/secrets/users.tsv`. **It is for local use only**; see its README for what it loosens.

With **your own provider**: `Authentication:Authority` is its issuer URL and `Authentication:Audience` the id of your API there; its tokens need `email` and `email_verified` and **no tenant claim**; set `Identity:Bootstrap:TenantAdministrators` (the verified address of your first administrator) in `appsettings.Development.json` or the environment (`Identity__Bootstrap__TenantAdministrators__0`). The host creates the tables, the administrator role and the invitation at startup.

