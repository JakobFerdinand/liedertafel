<script lang="ts">
	import { onMount } from "svelte";
	import { contentClient } from "../../lib/content/api.ts";
	import { collections, type CollectionId } from "../../lib/content/editor.ts";
	import { createSession, initialState } from "../../lib/content/session.ts";
	import ContentForm from "./ContentForm.svelte";
	import MarkdownEditor from "./MarkdownEditor.svelte";

	let { sections }: { sections: CollectionId[] } = $props();

	// svelte-ignore state_referenced_locally
	const view = $state(initialState(sections[0]!));
	let markdown = $state<MarkdownEditor>();
	const session = createSession({
		client: contentClient,
		state: view,
		confirm: (message) => confirm(message),
		flush: () => markdown?.flush(),
	});

	const definition = $derived(collections[view.collection]);
	const dirty = $derived(session.dirty);
	const outline = $derived(session.singleton);

	// Kein $effect: show() liest und schreibt Zustand und würde sich selbst erneut auslösen.
	onMount(() => void session.show(view.collection));

	function save(event: SubmitEvent) {
		event.preventDefault();
		void session.save();
	}
</script>

<svelte:window
	onbeforeunload={(event) => {
		if (dirty) event.preventDefault();
	}}
/>

{#if sections.length > 1}
	<div class="toggle-group" role="group" aria-label="Bereich">
		{#each sections as id (id)}
			<button type="button" class:active={view.collection === id} aria-pressed={view.collection === id} onclick={() => void session.selectTab(id)}>{collections[id].label}</button>
		{/each}
	</div>
{/if}

{#if view.error}<p class="error" role="alert">{view.error}</p>{/if}
{#if view.notice}<p class="notice" role="status">{view.notice}</p>{/if}
{#if view.busy}<p role="status">Bitte warten …</p>{/if}

{#if view.draft}
	<form class:card={!outline} onsubmit={save}>
		{#if !outline}
			<button type="button" onclick={() => void session.close()}>Zurück zur Liste</button>
			<h2>{view.draft.file ?? "Neuer Eintrag"}</h2>
		{/if}
		{#key view.editorKey}
			<ContentForm fields={definition.fields} bind:values={view.draft.fields} />
			{#if !outline}
				<MarkdownEditor bind:this={markdown} bind:value={view.draft.body} images={definition.images !== undefined} date={String(view.draft.fields.date ?? "")} title={String(view.draft.fields.title ?? "")} />
			{/if}
		{/key}
		<div class="actions">
			<button type="submit" disabled={view.busy || !dirty}>Speichern</button>
			{#if view.draft.file && !outline}
				<button type="button" disabled={view.busy} onclick={() => void session.remove()}>Löschen</button>
			{/if}
		</div>
	</form>
{:else if !outline}
	<button type="button" disabled={view.busy} onclick={() => session.newEntry()}>Neuer Eintrag</button>
	<div class="table-scroll">
		<table class="table">
			<thead>
				<tr><th>Datum</th><th>{view.collection === "events" ? "Name" : "Titel"}</th></tr>
			</thead>
			<tbody>
				{#each view.items as item (item.file)}
					<tr>
						<td>{item.fields.date ?? "–"}</td>
						<td>
							<button type="button" disabled={view.busy} onclick={() => void session.edit(item.file)}>{item.fields.title ?? item.fields.name ?? item.file}</button>
							{#if item.error}<span> {item.error}</span>{/if}
						</td>
					</tr>
				{/each}
			</tbody>
		</table>
	</div>
{:else if view.error}
	<button type="button" onclick={() => void session.show(view.collection)}>Erneut laden</button>
{/if}

<style>
	form {
		display: grid;
		gap: 1rem;
	}

	.actions {
		display: flex;
		gap: 0.75rem;
	}
</style>
