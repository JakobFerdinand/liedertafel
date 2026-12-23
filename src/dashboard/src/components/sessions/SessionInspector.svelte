<script lang="ts">
	import { onMount } from "svelte";
	import { createSessions } from "../../lib/sessions-navigation";
	import DateRangePicker from "../filters/DateRangePicker.svelte";
	import SessionFilters from "./SessionFilters.svelte";
	import SessionList from "./SessionList.svelte";
	import SessionTimeline from "./SessionTimeline.svelte";
	const sessions = createSessions();
	let view = $state(sessions.read());
	const range = $derived(view.range);
	const params = $derived(view.params);
	const data = $derived(view.data);
	const list = $derived(data?.list ?? null);
	const detail = $derived(data?.detail ?? null);
	const shownParams = $derived(view.shown);
	const loading = $derived(view.loading);
	const error = $derived(view.error);
	const expired = $derived(view.failed === "expired");
	onMount(() => {
		const stop = sessions.subscribe((next) => { view = next; });
		const begin = sessions.connect();
		return () => { stop(); begin(); };
	});
</script>
<section class="section card" aria-label="Sitzungssuche">
	<DateRangePicker value={range} onchange={sessions.changeRange} sessions />
	<SessionFilters value={params} onchange={sessions.changeFilters} />
</section>
<p class="notice">Eine Sitzungs-Kennung stammt aus einem Browser-Tab, wird vom Browser gemeldet und hat kein Inaktivitätslimit. Ein offener Tab kann über Tage dieselbe Kennung behalten. Angezeigt werden ausschließlich die Aufrufe im Suchzeitraum; Zeitabstände messen keine Verweildauer.</p>
{#if params.has("session")}<p><a href={sessions.backLink()}>Zur gefilterten Sitzungsliste</a></p>{/if}
{#if loading}<p role="status" aria-live="polite">Sitzungsdaten werden geladen …</p>{/if}
{#if error}<div class="error" role="alert"><p>{error}</p><button type="button" onclick={sessions.retry}>{expired ? "Suche neu starten" : "Erneut versuchen"}</button></div>{/if}
<div class:stale={loading || !!error} aria-busy={loading}>
	{#if detail}<SessionTimeline data={detail} />{/if}
	{#if list}<SessionList data={list} params={shownParams} {loading} onnext={sessions.showMore} />{/if}
</div>
