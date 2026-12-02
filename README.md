# CargoHub – INF2C Team 5

CargoHub is a warehouse management API. We are migrating it from Python with JSON
files to C# (ASP.NET Core) with MySQL. The C# API exposes `/api/v2/...` routes.

## Repository structure

| Folder | Contents |
|--------|----------|
| `C# WMS/` | The new C# API. All new work happens here. |
| `Python WMS/` | The original Python API, kept as reference. Endpoints are listed in [`ENDPOINTS.md`](Python%20WMS/ENDPOINTS.md). |
| `docs/` | Guides for MySQL and deployment, and the benchmark report. |
| `postman/` | Postman collections for testing the API. |
| `benchmarks/`, `scripts/`, `tests/` | Benchmarks, data export scripts and their tests. |

## Workflow guidelines

- **Always work in a separate branch**, preferably created from a GitHub issue. Never change `main` directly.
- **Merge into `main` only through a pull request**, reviewed and approved by at least one other team member.
- **Write clear commit messages** that explain what changed and why.
- **Write code comments in English.**
- **Delete your branch** after it has been merged.

## Getting started

Requirements: [.NET 10 SDK](https://dotnet.microsoft.com/download) and
[Docker Desktop](https://www.docker.com/products/docker-desktop).

From the `C# WMS/` folder:

```sh
test -f .env || cp .env.example .env   # local passwords, never commit this file
docker compose up -d                   # start MySQL and import the data

export ConnectionStrings__CargoHub='Server=localhost;Port=3307;Database=cargohub;User ID=cargohub;Password=YOUR_PASSWORD'
dotnet run --project src/CargoHub.Api  # API on http://localhost:3000

dotnet test                            # run the tests
```

Use the password from your `.env`. `docker compose down` stops MySQL and keeps the
data; `docker compose down -v` also deletes it. More about the database is in
[docs/MYSQL.md](docs/MYSQL.md).

## Authentication

Every request needs an `API_KEY` header. Each key belongs to an account; the database
only stores a hash of it, so keys are never in the repository. Give a local account a key
(account 1 is the superroot, which may use every endpoint):

```sh
cd "C# WMS"
scripts/set-api-key.sh --list   # all accounts
scripts/set-api-key.sh 1        # prints a new key for account 1, once
```

From there, accounts are managed through `/api/v2/accounts`. Each role manages the role
directly below it, in its own warehouse: the superroot manages roots (in every warehouse),
a root manages admins, and an admin manages floormanagers and users. Roots and admins also
see the accounts further down, but cannot change them. Nobody changes or deletes their own
account, or grants access they do not have themselves; that gives `403`, as does an account
in another warehouse. A duplicate email gives `409`.

Creating an account (`POST /api/v2/accounts`) returns its API key once. To issue
a new key for an existing account, send `POST /api/v2/accounts/{id}/api_key` with
your `API_KEY` header and an empty body. An admin can do this for users and
floormanagers in their own warehouse. Accounts can also replace their own key.
The `200 OK` response contains the account ID and the new key. Save the key
securely when you receive it. The previous key stops working immediately.

`DELETE` soft-deletes the account. Its name, email and key are removed, and it
no longer appears in the API.

```sh
curl -H "API_KEY: your-key" http://localhost:3000/api/v2/warehouses/1
```

A missing or unknown key returns `401`; a key without permission for that action
returns `403`. Use Postman, curl or the endpoint overview below: a browser address
bar cannot send this header.

## Lists: paging, filtering and sorting

Every GET endpoint that returns a list returns one page: the top-level lists (`/items`,
`/orders`, `/shipments`, `/transfers`, `/warehouses`, `/locations`, `/clients`, `/suppliers`,
`/inventories`, `/item_lines`, `/item_groups`, `/item_types` and `/accounts`) and the lists
inside one record (`/clients/{id}/orders`, `/item_groups/{id}/items`, `/item_lines/{id}/items`,
`/item_types/{id}/items`, `/items/{id}/inventory`, `/orders/{id}/items`,
`/shipments/{id}/orders`, `/shipments/{id}/items`, `/suppliers/{id}/items`,
`/transfers/{id}/items` and `/warehouses/{id}/locations`):

```json
{ "items": [...], "page": 1, "size": 50, "total": 6132, "totalPages": 123 }
```

| Parameter | Meaning | Default |
|-----------|---------|---------|
| `page`    | Page number, starting at 1. A page past the end gives `200` with empty `items`. | `1` |
| `size`    | Rows per page, 1 to 100. | `50` |
| `from`    | Only rows updated at or after this moment. | none |
| `to`      | Only rows updated at or before this moment. | none |
| `sort`    | `asc` (oldest first) or `desc` (newest first), on `updated_at`. | `desc` |

`from` and `to` are ISO 8601, either a date (`2026-01-31`) or a date-time
(`2026-01-31T14:30:00`). A date-time is UTC unless it has an offset (`Z`, `+01:00`; write
the `+` as `%2B` in a URL). A date without a time is the whole day: `from=2026-01-31`
starts at midnight and `to=2026-01-31` includes everything up to the end of that day.
Rows with the same `updated_at` are ordered by id, in the direction of `sort`.

For example `/api/v2/orders?from=2026-01-01&to=2026-01-31&sort=asc&page=2`. An invalid
value gives `400`, and `errors` names the parameter; so does a `from` after `to`.

Some lists have no `updated_at` of their own: the lines of an order, shipment or transfer, and
the order of a shipment. For those, `from`, `to` and `sort` use the `updated_at` of the record
they belong to, so all lines are in or out of a range together, and `sort` only decides whether
the highest or the lowest id comes first.

## Error responses

Errors use `application/problem+json` with `status`, `title`, `detail`, `instance`
(the request path) and `traceId`. Validation errors also include an `errors`
object with the affected fields. Existing validation and conflict messages are
preserved in `detail`.

Unknown paths return `404` with a description of the unmatched route, even without
an API key. Unsupported HTTP methods return `405` with an `Allow` header. Valid
API routes still enforce API-key authentication and permissions.

Unexpected errors return `500` with a safe message and a `traceId` for finding the
exception in the server logs. Internal exception messages are not returned.

## Endpoint overview

All endpoints are listed at [`http://localhost:3000/api/v2/docs`](http://localhost:3000/api/v2/docs),
with their parameters and responses. Click **Authentication**, enter your API key, and
use **Test Request** to call an endpoint from the browser. The raw OpenAPI document
is at `/openapi/v2.json`. Neither page needs a key.

## Uptime monitoring

The public `/metrics/uptime?SLA=99.99` endpoint reports weekly availability from
Uptime Kuma. Configuration, the calculation and monitoring setup are described in
[docs/UPTIME.md](docs/UPTIME.md).

## Performance monitoring

The API measures how long every request takes (except `/health`), also failed ones, and
writes it as one JSON line to `perf-dd-mm-yyyy.log` (one file per day, UTC):

```json
{"endpoint":"/api/v2/items/5","duration_ms":120,"timestamp":"2026-12-01T14:30:00","status_code":200}
```

The files sit next to the access log: locally in `C# WMS/src/CargoHub.Api/logs/<machine name>/`,
on the server in the `api-logs` volume (see [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md)).

A request slower than 300 ms sends a mail to `Performance:AlertEmail`, at most once per
endpoint every 15 minutes. Locally the mail ends up in Mailpit (http://localhost:8025).
To try it, set `Performance:TestEndpointEnabled` to `true` (already on in
`appsettings.Development.json`) and call `GET /dev/slow?ms=500`.

`GET /api/v2/metrics/performance?from=2026-12-01&to=2026-12-01` returns the measured
requests from `from` up to and including `to` (dates as `yyyy-MM-dd`) and the percentage
that stayed within the threshold (`null` when there were none). Every account with a valid
API key may call it; invalid or reversed dates give `400`.

| Setting (`Performance:`) | Default | Meaning |
|---|---|---|
| `SlowRequestThresholdMs` | `300` | Above this a request is slow |
| `AlertCooldownMinutes` | `15` | At most one mail per endpoint in this time |
| `AlertEmail` | empty | Who gets the mail; empty turns it off |
| `LogDirectory` | `logs` | Folder for the log files |

On the server, set the threshold and mail address with `PERF_SLOW_REQUEST_MS` and
`PERF_ALERT_EMAIL` in `deploy/.env`.

## Access audits

Every request under `/api`, also the refused ones (`401`, `403`), is written as one JSON
line to `access-dd-mm-yyyy.log` (one file per day, UTC):

```json
{"endpoint":"/api/v2/warehouses/1","method":"GET","account":12,"role":"user","status_code":200,"timestamp":"2026-12-01T14:30:00"}
```

`account` and `role` are `null` when the request had no valid API key. Lines are only
appended, never changed, and are kept without a fixed retention period. Locally the files
are in `C# WMS/src/CargoHub.Api/logs/<machine name>/`; on the server in the `api-logs`
volume (see [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md)).

`GET /api/v2/access/audits?from=2026-12-01&to=2026-12-01` returns the lines from `from`
up to and including `to` (dates as `yyyy-MM-dd`). Only a superroot, root or admin may call
it (otherwise `403`); an admin only sees the lines of accounts in its own warehouse.
Invalid or reversed dates give `400`.

## CI/CD

The [pipeline](.github/workflows/ci-cd.yml) runs on every pull request and on `main`.
It builds the C# solution and runs all tests. On `main` it also publishes a Docker
image to `ghcr.io/lennardje21/inf2c-team-5`.

## Deployment

The API runs on our project server:

```
http://145.24.237.19/api/v2/...
```

The endpoint overview is at [`http://145.24.237.19/api/v2/docs`](http://145.24.237.19/api/v2/docs).

The server checks for a new image every 5 minutes, so a merged pull request is live
a few minutes after the pipeline passes. Server access, setup and maintenance are
described in [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md).
