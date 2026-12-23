using System.Text.Json.Serialization;

namespace DashboardApi.Features.PageViews;

// The wire contract of the dashboard endpoints, serialised as-is with camelCase names (JsonSerializerDefaults.Web).
// The TypeScript side lives in src/dashboard/src/lib/contract.ts. Both are checked against the JSON files in
// tests/dashboard-api/contract: change a shape here, the TypeScript guard and those fixtures together.

public sealed record RangeMetadata(DateOnly Start, DateOnly End, string Timezone);

public sealed record StatsResponse(RangeMetadata Range, string Granularity, DateTimeOffset GeneratedAt, bool Truncated, PageViewStatistics Current, PageViewStatistics? Previous);

public sealed record PageViewStatistics(
	RangeMetadata Range,
	int Total,
	int UniquePaths,
	IReadOnlyList<PathCount> TopPaths,
	IReadOnlyList<SeriesPoint> Series,
	IReadOnlyList<DeviceCount> Devices,
	IReadOnlyList<OriginCount> Origins,
	int Sessions,
	int WithoutSessionId,
	double PagesPerSession,
	int UniqueVisitors,
	int Reloads,
	int ClassifiedViews,
	IReadOnlyList<VisitorPoint> VisitorSeries);

public sealed record PathCount(string Path, int Count);
public sealed record DeviceCount(string Device, int Count);
public sealed record OriginCount(string Origin, int Count);
public sealed record SeriesPoint(DateOnly BucketStart, int Count, bool Partial, int Sessions, int UniqueVisitors, int UniquePaths, double PagesPerSession, int Reloads);
public sealed record VisitorPoint(DateOnly BucketStart, string Category, int Count, bool Partial);

public sealed record SessionPage(RangeMetadata Range, DateTimeOffset GeneratedAt, bool Truncated, int WithoutSessionId, int TotalSessions, IReadOnlyList<SessionSummary> Items, string? NextCursor);

public sealed record SessionSummary(string SessionRef, string SessionId, string VisitorId, DateTimeOffset? FirstSeen, DateTimeOffset? LastSeen, int ViewCount, int DistinctPathCount, string EntryPath, string LastPath, int ReloadCount, string DeviceCategory, string[] OriginHosts, [property: JsonIgnore] string Position);

public sealed record SessionDetail(RangeMetadata Range, DateTimeOffset GeneratedAt, string SessionRef, string SessionId, string VisitorId, bool Truncated, bool PossiblyTruncatedStart, bool PossiblyTruncatedEnd, IReadOnlyList<SessionEvent> Events);

public sealed record SessionEvent(string Path, string? ReferrerHost, string NavigationType, int ViewportWidth, string DeviceCategory, DateTimeOffset? ObservedAt, double? GapSeconds);
