<script lang="ts">
	import type { Field, Fields, Value } from "../../lib/content/editor.ts";

	let { fields, values = $bindable() }: { fields: Field[]; values: Fields } = $props();

	const rows = (name: string) => (values[name] ?? []) as Fields[];

	function heading(row: Fields, index: number) {
		const title = typeof row.title === "string" ? row.title.trim() : "";
		return title ? `Abschnitt ${index + 1}: ${title}` : `Abschnitt ${index + 1}`;
	}

	function setNumber(target: Fields, name: string, raw: string) {
		target[name] = raw === "" ? null : Number(raw);
	}

	// Die Datumsauswahl kennt nur ganze Daten; `1938` oder `1986-05` bleiben bis zur Auswahl erhalten.
	const isFullDate = (value: string) => /^\d{4}-\d{2}-\d{2}$/.test(value);

	function move(name: string, index: number, offset: number) {
		const next = [...rows(name)];
		const [row] = next.splice(index, 1);
		next.splice(index + offset, 0, row!);
		values[name] = next as Value;
	}
</script>

{#snippet input(field: Field, target: Fields)}
	<label>
		<span>{field.label}{field.required ? " *" : ""}</span>
		{#if field.type === "integer"}
			<input type="number" step="1" value={target[field.name] ?? ""} oninput={(event) => setNumber(target, field.name, event.currentTarget.value)} />
		{:else if field.input === "date"}
			{@const date = String(target[field.name] ?? "")}
			<input type="date" value={isFullDate(date) ? date : ""} oninput={(event) => (target[field.name] = event.currentTarget.value)} />
			{#if date && !isFullDate(date)}
				<small>Gespeichert: {date}. Bleibt erhalten, solange kein Datum gewählt wird.</small>
			{/if}
		{:else}
			<input type="text" value={String(target[field.name] ?? "")} oninput={(event) => (target[field.name] = event.currentTarget.value)} />
		{/if}
	</label>
{/snippet}

{#each fields as field (field.name)}
	{#if field.type === "list"}
		<fieldset class="blocks">
			<legend>{field.label}</legend>
			{#each rows(field.name) as row, index (index)}
				<div class="block" role="group" aria-label={`Abschnitt ${index + 1}`}>
					<div class="block-header">
						<p class="block-title">{heading(row, index)}</p>
						<div class="block-actions">
							<button type="button" disabled={index === 0} onclick={() => move(field.name, index, -1)}>Nach oben</button>
							<button type="button" disabled={index === rows(field.name).length - 1} onclick={() => move(field.name, index, 1)}>Nach unten</button>
							<button type="button" onclick={() => (values[field.name] = rows(field.name).filter((_, i) => i !== index))}>Entfernen</button>
						</div>
					</div>
					<div class="block-fields">
						{#each (field.fields ?? []).filter((child) => child.editable !== false) as child (child.name)}
							{@render input(child, row)}
						{/each}
					</div>
				</div>
			{/each}
			<button type="button" class="block-add" onclick={() => (values[field.name] = [...rows(field.name), {}])}>Abschnitt hinzufügen</button>
		</fieldset>
	{:else}
		{@render input(field, values)}
	{/if}
{/each}

<style>
	.blocks {
		display: grid;
		gap: 1rem;
		min-width: 0;
		margin: 0;
		padding: 0;
		border: 0;
	}

	legend {
		padding: 0;
		margin-bottom: 0.75rem;
		font-size: 1.1rem;
		font-weight: 600;
	}

	.block {
		display: grid;
		gap: 0.75rem;
		padding: 1rem 1.25rem;
		border: 1px solid var(--color-border);
		border-left: 4px solid var(--color-brand);
		border-radius: 8px;
		background: var(--color-surface);
		box-shadow: 0 1px 3px rgba(44, 42, 40, 0.08);
	}

	.block-header {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		justify-content: space-between;
		gap: 0.5rem 1rem;
	}

	.block-title {
		margin: 0;
		font-weight: 600;
	}

	.block-actions {
		display: flex;
		flex-wrap: wrap;
		gap: 0.5rem;
	}

	.block-fields {
		display: grid;
		grid-template-columns: repeat(auto-fit, minmax(12rem, 1fr));
		gap: 0.75rem;
	}

	.block-add {
		justify-self: start;
	}
</style>
