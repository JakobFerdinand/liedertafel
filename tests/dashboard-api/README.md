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

Content checks (`ContentChecks.cs`) run the `/api/content` endpoints against an
in-memory repository: roles, frontmatter round-trip, commit author, conflicts,
catalog validation, deletion and image upload. The real GitHub client runs
against a stub HTTP handler with a throwaway RSA key. No check reaches GitHub.

With Azurite Table Storage running on the standard loopback port 10002:

```bash
dotnet run --project tests/dashboard-api -- --azurite
```

This additional check uses only `UseDevelopmentStorage=true`, creates uniquely
named fixture rows (one written through the website-api store), reads it through the actual Azure SDK, and deletes that row
in a `finally` block. It never connects to production storage.

The wire contract is pinned by the committed responses in
`tests/dashboard-api/contract/`. The harness asserts that the endpoints produce
the same keys and value kinds, and `src/dashboard/src/lib/contract.test.ts` runs
the dashboard's TypeScript guards over the same files. After an intended contract
change (`InsightContract.cs` and `contract.ts` together), rewrite them with:

```bash
dotnet run --project tests/dashboard-api -- --update-contract
```

The fixtures contain no real visitor data. Browser verification for plan
005 used such responses with temporary Playwright tooling, covering the date
controls, URL restoration, drill-down links, pagination, timeline, responsive
layout, empty/error states, and sign-in handling. No browser dependency is added
to the application.
