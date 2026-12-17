<script lang="ts">
	import type { Field, Fields, Value } from "../../lib/content/editor.ts";

	let { fields, values = $bindable() }: { fields: Field[]; values: Fields } = $props();

	const rows = (name: string) => (values[name] ?? []) as Fields[];

	function setNumber(target: Fields, name: string, raw: string) {
		target[name] = raw === "" ? null : Number(raw);
	}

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
		{:else}
			<input type="text" value={String(target[field.name] ?? "")} oninput={(event) => (target[field.name] = event.currentTarget.value)} />
		{/if}
	</label>
{/snippet}

{#each fields as field (field.name)}
	{#if field.type === "list"}
		<fieldset>
			<legend>{field.label}</legend>
			{#each rows(field.name) as row, index (index)}
				<div class="row">
					{#each (field.fields ?? []).filter((child) => child.editable !== false) as child (child.name)}
						{@render input(child, row)}
					{/each}
					<button type="button" disabled={index === 0} onclick={() => move(field.name, index, -1)}>Nach oben</button>
					<button type="button" disabled={index === rows(field.name).length - 1} onclick={() => move(field.name, index, 1)}>Nach unten</button>
					<button type="button" onclick={() => (values[field.name] = rows(field.name).filter((_, i) => i !== index))}>Entfernen</button>
				</div>
			{/each}
			<button type="button" onclick={() => (values[field.name] = [...rows(field.name), {}])}>Abschnitt hinzufügen</button>
		</fieldset>
	{:else}
		{@render input(field, values)}
	{/if}
{/each}

<style>
	.row {
		display: flex;
		flex-wrap: wrap;
		gap: 0.5rem;
		align-items: end;
		margin-bottom: 0.75rem;
	}

	fieldset {
		border: 1px solid var(--color-border);
		border-radius: 6px;
	}
</style>
