<script lang="ts">
	import { onMount } from "svelte";
	import { get } from "../../lib/api-client";
	import { isStats } from "../../lib/contract";
	import { listContent } from "../../lib/content/api.ts";
	import { defaultRange, statsParams, today } from "../../lib/date-range";
	import { date, delta, number } from "../../lib/format";
	import { nextEvent } from "../../lib/landing.ts";

	type Tile<T> = { state: "loading" } | { state: "error" } | { state: "ready"; value: T };

	let views = $state<Tile<{ total: number; previous: number | null }>>({ state: "loading" });
	let event = $state<Tile<{ name: string; date: string; location: string } | null>>({ state: "loading" });
	let history = $state<Tile<number>>({ state: "loading" });

	// Jede Kachel lädt für sich: fällt eine Quelle aus, bleiben die anderen nutzbar.
	onMount(() => {
		const controller = new AbortController();
		const alive = () => !controller.signal.aborted;

		get(`/api/pageviews/stats?${statsParams(defaultRange())}`, isStats, controller.signal)
			.then((stats) => {
				if (alive()) views = { state: "ready", value: { total: stats.current.total, previous: stats.previous?.total ?? null } };
			})
			.catch(() => {
				if (alive()) views = { state: "error" };
			});

		listContent("events")
			.then((items) => {
				if (!alive()) return;
				const next = nextEvent(items, today());
				event = {
					state: "ready",
					value: next
						? { name: String(next.fields.name ?? next.file), date: String(next.fields.date), location: String(next.fields.location ?? "") }
						: null,
				};
			})
			.catch(() => {
				if (alive()) event = { state: "error" };
			});

		listContent("history")
			.then((items) => {
				if (alive()) history = { state: "ready", value: items.length };
			})
			.catch(() => {
				if (alive()) history = { state: "error" };
			});

		return () => controller.abort();
	});
</script>

<section class="glance" aria-labelledby="glance-title">
	<h2 id="glance-title">Auf einen Blick</h2>
	<div class="section-grid">
		<a class="card glance-tile" href="/statistik">
			<p class="kpi-label">Seitenaufrufe · letzte 7 Tage</p>
			{#if views.state === "ready"}
				<p class="kpi-value">{number.format(views.value.total)}</p>
				<p class="chart-caption">
					{views.value.previous === null ? "Zur Statistik" : `Gegenüber den 7 Tagen davor: ${delta(views.value.total, views.value.previous)}`}
				</p>
			{:else}
				<p class="kpi-value">{views.state === "loading" ? "…" : "–"}</p>
				<p class="chart-caption">{views.state === "loading" ? "Wird geladen …" : "Gerade nicht verfügbar."}</p>
			{/if}
		</a>

		<a class="card glance-tile" href="/termine">
			<p class="kpi-label">Nächster Termin</p>
			{#if event.state === "ready" && event.value}
				<p class="glance-text">{event.value.name}</p>
				<p class="chart-caption">{date(event.value.date)}{event.value.location ? ` · ${event.value.location}` : ""}</p>
			{:else if event.state === "ready"}
				<p class="glance-text">Kein kommender Termin</p>
				<p class="chart-caption">Termine pflegen</p>
			{:else}
				<p class="glance-text">{event.state === "loading" ? "…" : "–"}</p>
				<p class="chart-caption">{event.state === "loading" ? "Wird geladen …" : "Gerade nicht verfügbar."}</p>
			{/if}
		</a>

		<a class="card glance-tile" href="/geschichte">
			<p class="kpi-label">Geschichte-Einträge</p>
			{#if history.state === "ready"}
				<p class="kpi-value">{number.format(history.value)}</p>
				<p class="chart-caption">Einträge und Gliederung bearbeiten</p>
			{:else}
				<p class="kpi-value">{history.state === "loading" ? "…" : "–"}</p>
				<p class="chart-caption">{history.state === "loading" ? "Wird geladen …" : "Gerade nicht verfügbar."}</p>
			{/if}
		</a>
	</div>
</section>

<style>
	.glance {
		margin-bottom: 1rem;
	}

	.glance-tile {
		display: block;
		color: inherit;
		text-decoration: none;
	}

	.glance-tile:hover {
		border-color: var(--color-brand);
	}

	.glance-text {
		margin: 0;
		font-size: 1.25rem;
		font-weight: 700;
		line-height: 1.3;
		overflow-wrap: anywhere;
	}
</style>
