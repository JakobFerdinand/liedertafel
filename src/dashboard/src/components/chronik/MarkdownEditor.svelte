<script lang="ts">
	import { Editor, defaultValueCtx, rootCtx } from "@milkdown/kit/core";
	import { history, redoCommand, undoCommand } from "@milkdown/kit/plugin/history";
	import { listener, listenerCtx } from "@milkdown/kit/plugin/listener";
	import {
		commonmark,
		insertImageCommand,
		toggleEmphasisCommand,
		toggleStrongCommand,
		turnIntoTextCommand,
		wrapInBulletListCommand,
		wrapInHeadingCommand,
		wrapInOrderedListCommand,
	} from "@milkdown/kit/preset/commonmark";
	import { callCommand, getMarkdown } from "@milkdown/kit/utils";
	import "@milkdown/kit/prose/view/style/prosemirror.css";
	import { untrack } from "svelte";
	import { uploadImage } from "../../lib/content/api.ts";
	import { editedBody, imageName, toDisplayMarkdown } from "../../lib/content/editor.ts";

	let { value = $bindable(), images = false }: { value: string; images?: boolean } = $props();

	let mode = $state<"wysiwyg" | "source">("wysiwyg");
	let host = $state<HTMLDivElement>();
	let editor = $state.raw<Editor | null>(null);
	let uploading = $state(false);
	let error = $state("");

	/** Übernimmt Eingaben, die der verzögert arbeitende Listener noch nicht gemeldet hat. */
	let pending = () => {};
	export const flush = () => pending();

	function setMode(next: "wysiwyg" | "source") {
		flush();
		mode = next;
	}

	$effect(() => {
		if (mode !== "wysiwyg" || !host) return;
		const root = host;
		// Der Editor wird nur beim Umschalten neu aufgebaut, nicht bei jedem Tastendruck.
		const source = untrack(() => value);
		let baseline = "";
		let ready = false;
		let destroyed = false;
		let instance: Editor | null = null;
		Editor.make()
			.config((ctx) => {
				ctx.set(rootCtx, root);
				ctx.set(defaultValueCtx, toDisplayMarkdown(source));
				ctx.get(listenerCtx).markdownUpdated((_, markdown) => {
					// Nach dem Abbau gehört `value` eventuell schon zu einem anderen Eintrag.
					if (ready && !destroyed) value = editedBody(source, baseline, markdown);
				});
			})
			.use(commonmark)
			.use(history)
			.use(listener)
			.create()
			.then((created) => {
				if (destroyed) return void created.destroy();
				instance = editor = created;
				baseline = created.action(getMarkdown());
				ready = true;
				pending = () => (value = editedBody(source, baseline, created.action(getMarkdown())));
			})
			.catch(() => {
				error = "Der Editor konnte nicht geladen werden. Der Quelltext-Modus steht zur Verfügung.";
				mode = "source";
			});
		return () => {
			destroyed = true;
			pending = () => {};
			editor = null;
			instance?.destroy();
		};
	});

	function run(command: { key: unknown }, payload?: unknown) {
		editor?.action(callCommand(command.key as string, payload));
	}

	async function addImage(event: Event) {
		const input = event.currentTarget as HTMLInputElement;
		const file = input.files?.[0];
		input.value = "";
		if (!file) return;
		error = "";
		if (file.size > 5 * 1024 * 1024) {
			error = "Das Bild ist größer als 5 MB.";
			return;
		}
		uploading = true;
		try {
			const dataUrl = await new Promise<string>((resolve, reject) => {
				const reader = new FileReader();
				reader.onload = () => resolve(String(reader.result));
				reader.onerror = () => reject(new Error("Die Datei konnte nicht gelesen werden."));
				reader.readAsDataURL(file);
			});
			const { path } = await uploadImage(imageName(file.name), dataUrl.slice(dataUrl.indexOf(",") + 1));
			const alt = file.name.replace(/\.[^.]+$/, "").replace(/[[\]]/g, "");
			if (mode === "source") value = `${value.trimEnd()}\n\n![${alt}](${path})\n`;
			else run(insertImageCommand, { src: toDisplayMarkdown(`](${path}`).slice(2), alt });
		} catch (cause) {
			error = cause instanceof Error ? cause.message : "Das Hochladen ist fehlgeschlagen.";
		} finally {
			uploading = false;
		}
	}

	const tools = [
		{ label: "Überschrift", run: () => run(wrapInHeadingCommand, 2) },
		{ label: "Zwischentitel", run: () => run(wrapInHeadingCommand, 3) },
		{ label: "Absatz", run: () => run(turnIntoTextCommand) },
		{ label: "Fett", run: () => run(toggleStrongCommand) },
		{ label: "Kursiv", run: () => run(toggleEmphasisCommand) },
		{ label: "Liste", run: () => run(wrapInBulletListCommand) },
		{ label: "Nummerierung", run: () => run(wrapInOrderedListCommand) },
		{ label: "Rückgängig", run: () => run(undoCommand) },
		{ label: "Wiederholen", run: () => run(redoCommand) },
	];
</script>

<div class="toggle-group" role="group" aria-label="Editor-Modus">
	<button type="button" class:active={mode === "wysiwyg"} aria-pressed={mode === "wysiwyg"} onclick={() => setMode("wysiwyg")}>Editor</button>
	<button type="button" class:active={mode === "source"} aria-pressed={mode === "source"} onclick={() => setMode("source")}>Quelltext</button>
</div>

<div class="toolbar">
	{#if mode === "wysiwyg"}
		{#each tools as tool (tool.label)}
			<button type="button" disabled={!editor} onmousedown={(event) => event.preventDefault()} onclick={tool.run}>{tool.label}</button>
		{/each}
	{/if}
	{#if images}
		<label class="upload">
			{uploading ? "Bild wird hochgeladen …" : "Bild hochladen"}
			<input type="file" accept="image/jpeg,image/png,image/gif,image/webp" disabled={uploading} onchange={addImage} />
		</label>
	{/if}
</div>

{#if error}<p class="error" role="alert">{error}</p>{/if}

{#if mode === "wysiwyg"}
	<div class="surface" bind:this={host}></div>
{:else}
	<textarea bind:value rows="20" aria-label="Markdown-Quelltext"></textarea>
{/if}

<style>
	.toolbar {
		display: flex;
		flex-wrap: wrap;
		gap: 0.4rem;
		align-items: center;
		margin-bottom: 0.5rem;
	}

	.surface,
	textarea {
		width: 100%;
		min-height: 20rem;
		border: 1px solid var(--color-border);
		border-radius: 6px;
		background: var(--color-surface);
		padding: 0.75rem 1rem;
	}

	textarea {
		font-family: ui-monospace, monospace;
	}

	.surface :global(.ProseMirror) {
		min-height: 18rem;
		outline: none;
	}

	.surface:focus-within {
		outline: 3px solid var(--color-brand);
	}

	.surface :global(img) {
		max-width: 100%;
		height: auto;
	}
</style>
