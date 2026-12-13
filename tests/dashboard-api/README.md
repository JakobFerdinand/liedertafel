# Dashboard API regression checks

Run the focused console harness from the repository root:

```bash
dotnet run --project tests/dashboard-api
```

No additional test framework or package is required. The harness invokes the
actual function endpoints with in-memory HTTP requests and storage fixtures,
and exercises the real reader against a synthetic SDK page stream for the
200,000-row cap. A failed assertion exits with a nonzero status.

The harness also round-trips a row: the real website-api handler/store writes into
an in-memory table and the real dashboard reader scans it, so both sides are
checked against the shared `src/pageview-storage` module.

Coverage includes Vienna daylight-saving boundaries, inclusive calendar ranges,
Monday buckets, comparison validation, zero filling, unknown classifications,
masked IDs, range-bound handles, filter semantics, cached pagination, expired
snapshots, chronological gaps, no-store headers, and cancellation.

CMS checks exercise `/api/cms-auth/complete?oauth_code=…` callbacks with the CSRF cookie before, between
and after other cookies, including multiple Cookie header values. They reject
wrong state, malformed or duplicate CSRF cookies and unauthorized principals
before exchanging a code. Refresh success and GitHub error responses must stay
JSON objects. Only the external GitHub token exchange is stubbed; no real tokens
or credentials are used. The completion endpoint rejects the reserved `code`
query parameter; the outbound GitHub exchange still sends `code` in its body.
These are endpoint tests, not a Functions-host or browser OAuth integration test.
The static callback forwarding has separate frontend tests:
`cd src/dashboard && node --disable-warning=MODULE_TYPELESS_PACKAGE_JSON --test src/lib/cms-auth-callback.test.ts`.
The SWA rewrite and popup navigation require a deployed browser check; see
`src/dashboard/README.md`.

Every CMS response must carry the API assembly version in `X-Cms-Auth-Build`.
CI passes `SourceRevisionId` when testing and publishing, and sets
`CMS_AUTH_EXPECTED_BUILD_SHA` for the harness to verify the embedded commit SHA.
The dashboard deployment workflow runs these checks before publishing.

With Azurite Table Storage running on the standard loopback port 10002:

```bash
dotnet run --project tests/dashboard-api -- --azurite
```

This additional check uses only `UseDevelopmentStorage=true`, creates uniquely
named fixture rows (one written through the website-api store), reads it through the actual Azure SDK, and deletes that row
in a `finally` block. It never connects to production storage.

To export synthetic endpoint responses for browser smoke checks:

```bash
dotnet run --project tests/dashboard-api -- --fixtures /tmp/liedertafel-insights-validation
```

The exported files contain no real visitor data. Browser verification for plan
005 used these responses with temporary Playwright tooling, covering the date
controls, URL restoration, drill-down links, pagination, timeline, responsive
layout, empty/error states, and sign-in handling. No browser dependency is added
to the application.
