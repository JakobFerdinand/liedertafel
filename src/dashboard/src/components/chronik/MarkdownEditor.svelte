<script lang="ts">
	import { Editor, defaultValueCtx, editorViewCtx, rootCtx } from "@milkdown/kit/core";
	import { history, redoCommand, undoCommand } from "@milkdown/kit/plugin/history";
	import { listener, listenerCtx } from "@milkdown/kit/plugin/listener";
	import {
		commonmark,
		toggleEmphasisCommand,
		toggleStrongCommand,
		turnIntoTextCommand,
		wrapInBulletListCommand,
		wrapInHeadingCommand,
		wrapInOrderedListCommand,
	} from "@milkdown/kit/preset/commonmark";
	import { NodeSelection, Plugin, TextSelection } from "@milkdown/kit/prose/state";
	import type { EditorView } from "@milkdown/kit/prose/view";
	// Svelte reserviert Namen mit `$`.
	import { $prose as prosePlugin, callCommand, getMarkdown } from "@milkdown/kit/utils";
	import "@milkdown/kit/prose/view/style/prosemirror.css";
	import { untrack } from "svelte";
	import { ContentError, uploadImage } from "../../lib/content/api.ts";
	import { editedBody, imageName, toDisplayMarkdown } from "../../lib/content/editor.ts";
	import { shrinkImage } from "../../lib/content/image.ts";
	import { icons } from "./icons.ts";

	let {
		value = $bindable(),
		images = false,
		date = "",
		title = "",
	}: { value: string; images?: boolean; date?: string; title?: string } = $props();

	let mode = $state<"wysiwyg" | "source">("wysiwyg");
	let host = $state<HTMLDivElement>();
	let editor = $state.raw<Editor | null>(null);
	let uploading = $state(false);
	let error = $state("");
	let textarea = $state<HTMLTextAreaElement>();
	/** Gewählte Datei, die noch auf die Beschreibung und das Hochladen wartet. */
	let chosen = $state.raw<{ file: File; apply: (path: string, alt: string) => void } | null>(null);
	let description = $state("");
	let dialog = $state<HTMLDialogElement>();
	/** Das im Editor angetippte Bild. */
	let selected = $state<{ pos: number; src: string; alt: string } | null>(null);
	/** Ohne gesetzten Cursor kommt ein neues Bild ans Ende statt an den Anfang. */
	let touched = false;

	const imageSelection = prosePlugin(
		() =>
			new Plugin({
				props: {
					handlePaste: (_, event) => takeImage(event.clipboardData),
					handleDrop: (target, event) => {
						const at = target.posAtCoords({ left: event.clientX, top: event.clientY });
						if (at) target.dispatch(target.state.tr.setSelection(TextSelection.near(target.state.doc.resolve(at.pos))));
						return takeImage(event.dataTransfer);
					},
					handleDOMEvents: { focus: () => void (touched = true) },
				},
				view: () => ({
					update: ({ state }) => {
						const { selection } = state;
						selected =
							selection instanceof NodeSelection && selection.node.type.name === "image"
								? { pos: selection.from, src: selection.node.attrs.src, alt: selection.node.attrs.alt ?? "" }
								: null;
					},
				}),
			}),
	);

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
			.use(imageSelection)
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
			selected = null;
			instance?.destroy();
		};
	});

	function run(command: { key: unknown }, payload?: unknown) {
		editor?.action(callCommand(command.key as string, payload));
	}

	const view = (): EditorView | undefined => editor?.action((ctx) => ctx.get(editorViewCtx));
	const displaySrc = (path: string) => toDisplayMarkdown(`](${path}`).slice(2);

	function pick(event: Event, apply: (path: string, alt: string) => void) {
		const input = event.currentTarget as HTMLInputElement;
		const file = input.files?.[0];
		input.value = "";
		if (file) choose(file, apply);
	}

	/** Bild aus Zwischenablage oder Drag-and-drop übernehmen. */
	function takeImage(data: DataTransfer | null): boolean {
		const file = [...(data?.files ?? [])].find((entry) => entry.type.startsWith("image/"));
		if (!images || !file) return false;
		touched = true;
		choose(file, insertImage);
		return true;
	}

	/** Fragt vor dem Hochladen nach der optionalen Beschreibung. */
	function choose(file: File, apply: (path: string, alt: string) => void, known = "") {
		if (uploading) return;
		error = "";
		if (!/^\d{4}(-\d{2}){0,2}$/.test(date)) {
			error = "Bitte zuerst das Datum des Eintrags ausfüllen: Es steht am Anfang des Bildnamens.";
			return;
		}
		description = known;
		chosen = { file, apply };
		dialog?.showModal();
	}

	async function upload(event: Event) {
		event.preventDefault();
		// Das Formular des Eintrags darf dadurch nicht gespeichert werden.
		event.stopPropagation();
		const current = chosen;
		if (!current) return;
		const text = description.trim();
		dialog?.close();
		uploading = true;
		try {
			const file = await shrinkImage(current.file);
			if (file.size > 5 * 1024 * 1024) throw new Error("Das Bild ist größer als 5 MB.");
			const dataUrl = await new Promise<string>((resolve, reject) => {
				const reader = new FileReader();
				reader.onload = () => resolve(String(reader.result));
				reader.onerror = () => reject(new Error("Die Datei konnte nicht gelesen werden."));
				reader.readAsDataURL(file);
			});
			const path = await store(text, file.name, dataUrl.slice(dataUrl.indexOf(",") + 1));
			current.apply(path, (text || title).replace(/[[\]]/g, ""));
		} catch (cause) {
			error = cause instanceof Error ? cause.message : "Das Hochladen ist fehlgeschlagen.";
		} finally {
			uploading = false;
		}
	}

	/** Ist der Name schon vergeben, wird durchnummeriert. */
	async function store(text: string, original: string, base64: string): Promise<string> {
		for (let attempt = 1; ; attempt++) {
			try {
				return (await uploadImage(imageName(date, text, title, original, attempt), base64)).path;
			} catch (cause) {
				if (!(cause instanceof ContentError && cause.status === 409) || attempt >= 20) throw cause;
			}
		}
	}

	/** Fügt das Bild als eigenen Absatz an der Cursorposition ein. */
	function insertImage(path: string, alt: string) {
		if (mode === "source") {
			const at = textarea?.selectionStart ?? value.length;
			const before = value.slice(0, at).trimEnd();
			const after = value.slice(at).trimStart();
			value = [before, `![${alt}](${path})`, after].filter(Boolean).join("\n\n") + (after ? "" : "\n");
			return;
		}
		const target = view();
		if (!target) return;
		const { schema, tr } = target.state;
		if (!touched) tr.setSelection(TextSelection.atEnd(tr.doc));
		// Ein markiertes Bild soll nicht überschrieben werden.
		if (tr.selection instanceof NodeSelection) tr.setSelection(TextSelection.near(tr.doc.resolve(tr.selection.to)));
		const image = schema.nodes.image!.create({ src: displaySrc(path), alt });
		tr.replaceSelectionWith(schema.nodes.paragraph!.create(null, image));
		// Am Ende des Textes eine leere Zeile anhängen, damit man darunter weiterschreiben kann.
		const end = tr.selection.$to.after();
		if (end >= tr.doc.content.size) {
			tr.insert(end, schema.nodes.paragraph!.create());
			tr.setSelection(TextSelection.create(tr.doc, end + 1));
		}
		target.dispatch(tr.scrollIntoView());
	}

	/** Ändert das Bild an `pos`, sofern dort noch dasselbe Bild steht. */
	function updateImage(pos: number, src: string, attrs: { src?: string; alt?: string }) {
		const target = view();
		const node = target?.state.doc.nodeAt(pos);
		if (!target || node?.type.name !== "image" || node.attrs.src !== src) {
			error = "Das Bild wurde inzwischen verschoben. Bitte erneut antippen.";
			return;
		}
		const tr = target.state.tr.setNodeMarkup(pos, undefined, { ...node.attrs, ...attrs });
		target.dispatch(tr.setSelection(NodeSelection.create(tr.doc, pos)));
	}

	function replaceImage(event: Event) {
		if (!selected) return;
		const { pos, src, alt } = selected;
		const input = event.currentTarget as HTMLInputElement;
		const file = input.files?.[0];
		input.value = "";
		if (file) choose(file, (path, text) => updateImage(pos, src, { src: displaySrc(path), alt: text }), alt);
	}

	function removeImage() {
		const target = view();
		if (!target || !selected) return;
		const resolved = target.state.doc.resolve(selected.pos);
		// Stand das Bild allein im Absatz, verschwindet der leere Absatz mit.
		const alone = resolved.parent.type.name === "paragraph" && resolved.parent.childCount === 1 && resolved.node(-1).childCount > 1;
		const tr = alone
			? target.state.tr.delete(resolved.before(), resolved.after())
			: target.state.tr.delete(selected.pos, selected.pos + 1);
		target.dispatch(tr);
		target.focus();
	}

	const tools = [
		{ icon: icons.heading, label: "Überschrift", run: () => run(wrapInHeadingCommand, 2) },
		{ icon: icons.subheading, label: "Zwischentitel", run: () => run(wrapInHeadingCommand, 3) },
		{ icon: icons.paragraph, label: "Absatz", run: () => run(turnIntoTextCommand) },
		{ icon: icons.bold, label: "Fett", run: () => run(toggleStrongCommand) },
		{ icon: icons.italic, label: "Kursiv", run: () => run(toggleEmphasisCommand) },
		{ icon: icons.bullets, label: "Liste", run: () => run(wrapInBulletListCommand) },
		{ icon: icons.numbers, label: "Nummerierung", run: () => run(wrapInOrderedListCommand) },
		{ icon: icons.undo, label: "Rückgängig", run: () => run(undoCommand) },
		{ icon: icons.redo, label: "Wiederholen", run: () => run(redoCommand) },
	];
</script>

<div class="toggle-group" role="group" aria-label="Editor-Modus">
	<button type="button" class:active={mode === "wysiwyg"} aria-pressed={mode === "wysiwyg"} onclick={() => setMode("wysiwyg")}>Editor</button>
	<button type="button" class:active={mode === "source"} aria-pressed={mode === "source"} onclick={() => setMode("source")}>Quelltext</button>
</div>

{#snippet icon(path: string)}
	<svg viewBox="0 0 24 24" aria-hidden="true"><path d={path} /></svg>
{/snippet}

<div class="toolbar">
	{#if mode === "wysiwyg"}
		{#each tools as tool (tool.label)}
			<button type="button" class="tool" title={tool.label} aria-label={tool.label} disabled={!editor} onmousedown={(event) => event.preventDefault()} onclick={tool.run}>{@render icon(tool.icon)}</button>
		{/each}
	{/if}
	{#if images}
		<label class="tool" title="Bild an der Cursorposition einfügen">
			{@render icon(icons.image)}
			<input class="hidden-input" type="file" aria-label="Bild an der Cursorposition einfügen" accept="image/jpeg,image/png,image/gif,image/webp" disabled={uploading} onchange={(event) => pick(event, insertImage)} />
		</label>
	{/if}
</div>

{#if uploading}<p role="status">Bild wird hochgeladen …</p>{/if}

{#if selected && mode === "wysiwyg"}
	<fieldset class="image-panel">
		<legend>Ausgewähltes Bild</legend>
		<label>
			<span>Beschreibung</span>
			<input type="text" value={selected.alt} oninput={(event) => selected && updateImage(selected.pos, selected.src, { alt: event.currentTarget.value })} />
		</label>
		{#if images}
			<label class="action">
				Bild ersetzen
				<input class="hidden-input" type="file" accept="image/jpeg,image/png,image/gif,image/webp" disabled={uploading} onchange={replaceImage} />
			</label>
		{/if}
		<button type="button" onclick={removeImage}>Bild entfernen</button>
	</fieldset>
{/if}

{#if error}<p class="error" role="alert">{error}</p>{/if}

{#if images}
	<!-- Das Dialogfeld liegt im Eintragsformular, deshalb kein eigenes <form>. -->
	<dialog bind:this={dialog}>
		<label>
			<span>Was ist zu sehen? (optional)</span>
			<input type="text" bind:value={description} onkeydown={(event) => event.key === "Enter" && void upload(event)} />
		</label>
		<p>Dateiname: {imageName(date, description, title, "")}</p>
		<div class="dialog-actions">
			<button type="button" onclick={(event) => void upload(event)}>Hochladen</button>
			<button type="button" onclick={() => dialog?.close()}>Abbrechen</button>
		</div>
	</dialog>
{/if}

{#if mode === "wysiwyg"}
	<div class="surface" bind:this={host}></div>
{:else}
	<textarea bind:this={textarea} bind:value rows="20" aria-label="Markdown-Quelltext"></textarea>
{/if}

<style>
	.toolbar {
		display: flex;
		flex-wrap: wrap;
		gap: 0.4rem;
		align-items: center;
		margin-bottom: 0.5rem;
		/* Bleibt beim Schreiben langer Texte erreichbar, auch am Handy. */
		position: sticky;
		top: 0;
		z-index: 2;
		padding-block: 0.4rem;
		background: var(--color-surface);
	}

	.tool,
	.action {
		display: inline-flex;
		align-items: center;
		justify-content: center;
		min-height: 2.5rem;
		border: 1px solid var(--color-border);
		border-radius: 5px;
		background: var(--color-surface);
		cursor: pointer;
	}

	button.tool,
	label.tool {
		width: 2.5rem;
		padding: 0;
	}

	.action {
		padding: 0.45rem 0.7rem;
	}

	.tool svg {
		width: 1.25rem;
		height: 1.25rem;
		fill: none;
		stroke: currentColor;
		stroke-width: 2;
		stroke-linecap: round;
		stroke-linejoin: round;
	}

	.hidden-input {
		position: absolute;
		width: 1px;
		height: 1px;
		opacity: 0;
	}

	label:focus-within {
		outline: 3px solid var(--color-brand);
	}

	dialog {
		width: min(28rem, calc(100vw - 2rem));
		border: 1px solid var(--color-border);
		border-radius: 8px;
		padding: 1.25rem;
	}

	dialog input {
		width: 100%;
	}

	dialog p {
		overflow-wrap: anywhere;
		color: var(--color-text-muted);
	}

	.dialog-actions {
		display: flex;
		gap: 0.75rem;
	}

	.image-panel {
		display: flex;
		flex-wrap: wrap;
		gap: 0.5rem;
		align-items: end;
		margin-bottom: 0.5rem;
		border: 1px solid var(--color-border);
		border-radius: 6px;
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
		cursor: pointer;
	}

	.surface :global(img.ProseMirror-selectednode) {
		outline: 3px solid var(--color-brand);
	}
</style>
