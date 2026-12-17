<script lang="ts">
	import { onMount } from "svelte";
	import { createContent, deleteContent, listContent, readContent, updateContent } from "../../lib/content/api.ts";
	import {
		changes,
		collections,
		createDraft,
		fileName,
		isDirty,
		sortItems,
		validate,
		type CollectionId,
		type Draft,
		type ListItem,
	} from "../../lib/content/editor.ts";
	import ContentForm from "./ContentForm.svelte";
	import MarkdownEditor from "./MarkdownEditor.svelte";

	let { sections }: { sections: CollectionId[] } = $props();

	const outlineFile = "geschichte.md";

	// svelte-ignore state_referenced_locally
	let collection = $state<CollectionId>(sections[0]!);
	let items = $state<ListItem[]>([]);
	let draft = $state<Draft | null>(null);
	let editorKey = $state(0);
	let busy = $state(false);
	let error = $state("");
	let markdown = $state<MarkdownEditor>();
	let notice = $state("");

	const definition = $derived(collections[collection]);
	const dirty = $derived(draft !== null && isDirty(draft));
	const outline = $derived(collection === "history-groups");

	// Kein $effect: show() liest und schreibt Zustand und würde sich selbst erneut auslösen.
	onMount(() => void show(collection));

	function leaveAllowed() {
		return !dirty || confirm("Ungespeicherte Änderungen verwerfen?");
	}

	async function attempt(action: () => Promise<void>) {
		busy = true;
		error = "";
		notice = "";
		try {
			await action();
		} catch (cause) {
			error = cause instanceof Error ? cause.message : "Unbekannter Fehler.";
		} finally {
			busy = false;
		}
	}

	function open(next: Draft | null) {
		draft = next;
		editorKey += 1;
	}

	async function show(id: CollectionId) {
		collection = id;
		items = [];
		open(null);
		await attempt(async () => {
			if (id === "history-groups") open(createDraft(await readContent(id, outlineFile)));
			else items = sortItems(await listContent(id));
		});
	}

	function selectTab(id: CollectionId) {
		if (!busy && leaveAllowed()) void show(id);
	}

	function edit(file: string) {
		if (leaveAllowed()) void attempt(async () => open(createDraft(await readContent(collection, file))));
	}

	function close() {
		if (leaveAllowed()) void show(collection);
	}

	function save(event: SubmitEvent) {
		event.preventDefault();
		const current = draft;
		if (!current) return;
		markdown?.flush();
		const problems = validate(definition.fields, current.fields);
		if (problems.length) {
			error = problems.join(" ");
			return;
		}
		void attempt(async () => {
			const change = changes(current);
			const saved =
				current.file && current.sha
					? await updateContent(collection, current.file, current.sha, change)
					: await createContent(collection, fileName(collection, current.fields), change.fields, change.body);
			open(createDraft(saved));
			notice = "Gespeichert. Die Website zeigt die Änderung in wenigen Minuten.";
		});
	}

	function remove() {
		const current = draft;
		if (!current?.file || !current.sha || !confirm("Diesen Eintrag wirklich löschen?")) return;
		void attempt(async () => {
			await deleteContent(collection, current.file!, current.sha!);
			open(null);
			items = sortItems(await listContent(collection));
			notice = "Eintrag gelöscht.";
		});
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
			<button type="button" class:active={collection === id} aria-pressed={collection === id} onclick={() => selectTab(id)}>{collections[id].label}</button>
		{/each}
	</div>
{/if}

{#if error}<p class="error" role="alert">{error}</p>{/if}
{#if notice}<p class="notice" role="status">{notice}</p>{/if}
{#if busy}<p role="status">Bitte warten …</p>{/if}

{#if draft}
	<form class:card={!outline} onsubmit={save}>
		{#if !outline}
			<button type="button" onclick={close}>Zurück zur Liste</button>
			<h2>{draft.file ?? "Neuer Eintrag"}</h2>
		{/if}
		{#key editorKey}
			<ContentForm fields={definition.fields} bind:values={draft.fields} />
			{#if !outline}
				<MarkdownEditor bind:this={markdown} bind:value={draft.body} images={collection === "history"} date={String(draft.fields.date ?? "")} title={String(draft.fields.title ?? "")} />
			{/if}
		{/key}
		<div class="actions">
			<button type="submit" disabled={busy || !dirty}>Speichern</button>
			{#if draft.file && !outline}
				<button type="button" disabled={busy} onclick={remove}>Löschen</button>
			{/if}
		</div>
	</form>
{:else if !outline}
	<button type="button" disabled={busy} onclick={() => open(createDraft())}>Neuer Eintrag</button>
	<div class="table-scroll">
		<table class="table">
			<thead>
				<tr><th>Datum</th><th>{collection === "events" ? "Name" : "Titel"}</th></tr>
			</thead>
			<tbody>
				{#each items as item (item.file)}
					<tr>
						<td>{item.fields.date ?? "–"}</td>
						<td>
							<button type="button" disabled={busy} onclick={() => edit(item.file)}>{item.fields.title ?? item.fields.name ?? item.file}</button>
							{#if item.error}<span> {item.error}</span>{/if}
						</td>
					</tr>
				{/each}
			</tbody>
		</table>
	</div>
{:else if error}
	<button type="button" onclick={() => show(collection)}>Erneut laden</button>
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
