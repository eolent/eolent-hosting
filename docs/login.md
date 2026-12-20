# The login page

A platform service of its own (`src/EolentHosting.Login`), never a customer application. A person signs in with a code (and a link) that is sent to their e-mail address: no password, no passkey. It signs a person in **only through the identity provider's session API**, and the provider (ZITADEL) does not insist on the code, so this page does. It is the most sensitive code of the system and is treated so.

## The rules

1. **Read back before finishing.** Directly before it finishes a sign-in (an authorization request, a device approval) the page reads the session back and refuses unless it belongs to the person the attempt was made for, holds a confirmed e-mail code, and the code is not older than `Login:CodeFreshness`. Tests: missing, wrong, used, expired, foreign, and a session with no code at all.
2. **The key is held by this page only.** `Login:ServiceKey` (or `Login:ServiceKeyFile`) is the key of a machine user with the instance role `IAM_LOGIN_CLIENT`; it can finish a sign-in for anybody. No other service gets it.
3. **The link is a button, in the same browser.** The e-mailed link (`/confirm?l=...`) opens a page with a button and changes nothing (mail scanners open links). It works only in the browser that asked (a cookie holds the attempt) and only with the attempt still open. The code form of the tab that asked is offered as well.
4. **The same answer for known and unknown addresses.** The page answers a start the same way (same status, same cookie, same time: at least 600 ms) whether the address has a person, has none, is limited, is not an address, or the identity provider is down. An unknown address gets no mail and no code works for it.
5. **Limits.** Starts per address (`StartsPerAddress` in `AddressWindow`, counted whether the address is known or not; over the limit the answer is the same but no mail goes out), starts and code entries per network (`StartsPerNetwork`, `VerifiesPerNetwork` in `NetworkWindow`; the network of an IPv6 address is its /64) and wrong codes per attempt (`MaxWrongCodes`). The state is in memory: **run one instance** (a second one would halve every limit). A person's start is counted per address whether or not the address is known, so somebody who types another person's address a few times can delay that person's next code for the window (`AddressWindow`); the alternative would show which addresses are known.

A form is accepted only from this page (the `Origin` header is checked), every page has a content security policy that allows no script, and the cookie is `HttpOnly`, `SameSite=Lax` and `Secure` (`Login:CookieSecure`).

## What it asks of the identity provider

`POST /v2/sessions` (login name), `PATCH` with the challenge `otpEmail` and `returnCode` (the provider sends nothing; the page mails the code itself), `PATCH` with the check `otpEmail`, `GET /v2/sessions/{id}` (the read-back; every change of a session gives it a new token), `POST /v2/users/human` and `POST /v2/users/{id}/otp_email` (a new person, with the e-mail code registered; only when `Login:SignUpOpen` is true). The provider insists on a verified address before the e-mail code can be registered, so the page creates the person with the address marked verified **before** the code is proven; that flag is only the provider's bookkeeping: no token exists for the person until the code is confirmed (and the page reads the session back), and the platform's own rules bind a person only by a token's address, `POST /v2/oidc/auth_requests/{id}` (the Console's sign-in), `GET` and `POST /v2/oidc/device_authorization/...` (the command line's sign-in). Nothing else.

## Deploying

`Dockerfile.login` builds either service (`--build-arg PROJECT=EolentHosting.Login` or `EolentHosting.LoginGate`; locked restore, unprivileged user, port 8080, health check on `/healthz`). `deploy/login/compose.yaml` is a **fragment** for the server's own compose project with every setting and secret of both services; it provides nothing it only names: the identity provider, the mail relay on a network that only the login page joins, the page's PostgreSQL database (run `--migrate` before it starts), the secret files, and the proxy rule that publishes the page's routes only (never `/metrics`, `/healthz` or `/gate/approval`; the provider reaches the gate on the internal network). Both services expose `/metrics` on port 9100 for the internal scrape. The provider also needs: the machine user of the page (role `IAM_LOGIN_CLIENT`), the machine user of the gate (role `IAM_OWNER_VIEWER`), the instance feature `loginV2` set to the page's public address, the gate's target and executions (below), the public client of the command line, and no route to its own login screen.

## Routes

`/login?authRequest=...` (where the provider sends the browser; set the instance feature `loginV2` to this page's address), `/device?user_code=...` (approve a command line), `/start`, `/code`, `/confirm`, `/device/approve`, `/healthz` and `/metrics`. **`/metrics` is for the scrape only:** set `Login__MetricsPort` and list that port in `ASPNETCORE_URLS`; the counters then answer on that port only (404 on the public one). Do not publish that port.

## The approval gate (the second lock)

The identity provider does not insist on the code, so the page's own check is not the only one. `src/EolentHosting.LoginGate` is a **process of its own** (its own image, key and port) that the provider calls, as a *request target* that interrupts on error, before `/zitadel.oidc.v2.OIDCService/AuthorizeOrDenyDeviceAuthorization` (a device approval) and `/zitadel.oidc.v2.OIDCService/CreateCallback` (a browser sign-in), at `POST /gate/approval`. It checks the `Zitadel-Signature` of the call first (the target's signing key; a call that is not the provider's is 401 and nothing is read), reads the session of the request back with its **own read-only key** (a machine user with the instance role `IAM_OWNER_VIEWER`: it cannot sign anybody in and it is not the page's key) and answers the request unchanged to allow, or 403 to refuse, unless the session has a confirmed e-mail code not older than `Gate__CodeFreshness`, or an external sign-in of a staff person (linked to `Gate__StaffIdpId` and with an address in `Gate__StaffDomains`). A request that only denies or reports an error is let through. Anything it cannot read or understand is refused. Settings: `Gate__ZitadelUrl`, `Gate__ZitadelInstanceHost`, `Gate__ReaderKeyFile`, `Gate__SigningKeyFile`, `Gate__CodeFreshness`, `Gate__SignatureTolerance`, `Gate__StaffIdpId`, `Gate__StaffDomains__0`..., `Gate__MetricsPort`. Counters: `gate_allowed_total`, `gate_refused_total{reason}`. The provider's outbound deny list must allow the gate's address (and nothing wider). The target and the two executions are created with the provider's Actions API (`POST /v2/actions/targets` with `restCall` and `interruptOnError`, then `PUT /v2/actions/executions` with a `request` condition per method); only provider administrators can change them, which is what keeps the lock closed.

## Settings

Environment variables `Login__<Name>` (see `LoginOptions`): `ZitadelUrl` (the provider's API as this page reaches it), `ZitadelInstanceHost` (its external host name, when the page reaches it by another name), `ServiceKey` or `ServiceKeyFile`, `PublicUrl` (this page's address, used in the link and to check forms), `CookieSecure`, `BehindProxy` (one reverse proxy that sets `X-Forwarded-For` and `X-Forwarded-Proto`), `SignUpOpen` (off until sign-up opens), the lifetimes and limits above.

## The mail

The code and the link are queued through the kernel's mail module (`IMailSender.QueueAsync`, in a unit of work of its own, so the message exists only if the commit succeeds) and sent by its dispatcher over SMTP to **the mail relay**, which alone holds the credentials of the mail provider. The key of a message is made from the attempt (`signin:` and a hash of a random attempt id) and holds no address; no address, subject or body is written to any log, and the page shows the same thing whether the queue or the send succeeded or not (the code is also offered in the tab that asked). The module needs a PostgreSQL database for its queue (`APP_CONNECTION`; migrations: `dotnet run --project src/EolentHosting.Login -- --migrate`) and a key ring for its secret settings (`Eolent__DataProtection__KeysPath`, a volume). Settings: `Login__Mail__Host` and `Port` (the relay), `Security` (`starttls`, or `none` on the relay's private network only), `User` and `Password` or `PasswordFile` (the page's own login at the relay, if it asks for one), `SenderAddress` (in the sending domain), `SenderName`. They are written into the module's host-level settings at each start. The module checks the relay's address: a relay on a private network needs `Eolent__OutgoingAddresses__Clients__mail__AllowedNetworks__0` naming exactly that address (and nothing wider; never an exemption). `Eolent__Tenancy__Mode=Single` and `Eolent__Tenancy__BuiltInTenantId` (any fixed UUID) are required by the platform and do not otherwise matter: the sign-in mail is a host message.

## Counters

`/metrics` is Prometheus text. The counters hold counts and a fixed set of labels, never an address, a domain, a network address or a person's identifier.

| Name | Meaning |
|---|---|
| `signups_started_total` | a new person was created |
| `signups_completed_total` | a new person's first code was confirmed |
| `logins_total{kind="code"\|"device"\|"staff"}` | a sign-in was finished (browser, command line, staff) |
| `refused_total{reason=...}` | something was refused: `missing_code`, `wrong_code`, `used`, `expired`, `foreign_session`, `no_code_in_session`, `too_many_tries`, `no_attempt`, `foreign_browser`, `rate_address`, `rate_network`, `bad_context`, `bad_origin`, `upstream`, `staff_rule` |
| `mail_queue_failed_total` | the page could not queue the mail (failures after queueing are the mail module's, in its own table and logs) |
| `upstream_errors_total` | the identity provider did not answer |

One log line per completed sign-up: `signup_completed <user id>` (the identity provider's user id, no address), so the logs answer "how many per day". No log line holds an address, a code, a token, a subject or a body.
