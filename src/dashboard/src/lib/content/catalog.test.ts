import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { existsSync } from "node:fs";
import { test } from "node:test";
import { collections, imageRules, type Field } from "./editor.ts";

// content.config.ts wird mit einem aufzeichnenden Zod-Ersatz ausgewertet: ohne Website-Abhängigkeiten.
type Shape = { type: string; isOptional?: boolean; pattern?: string; shape?: Record<string, Shape>; item?: Shape };

function node(value: Shape) {
	return {
		...value,
		optional: () => node({ ...value, isOptional: true }),
		int: () => node({ ...value, type: "integer" }),
		regex: (pattern: RegExp) => node({ ...value, pattern: pattern.source }),
	};
}

const z = {
	string: () => node({ type: "string" }),
	number: () => node({ type: "number" }),
	object: (shape: Record<string, Shape>) => node({ type: "object", shape }),
	array: (item: Shape) => node({ type: "list", item }),
};

function websiteSchema() {
	const source = readFileSync(new URL("../../../../website/src/content.config.ts", import.meta.url), "utf8")
		.replace(/^import .*$/gm, "")
		.replace("export const collections =", "return");
	const run = new Function("defineCollection", "glob", "z", source);
	return run(
		(value: unknown) => value,
		(value: unknown) => value,
		z,
	) as Record<string, { loader: { base: string }; schema: { shape: Record<string, Shape> } }>;
}

function describe(shape: Record<string, Shape>): unknown[] {
	return Object.entries(shape).map(([name, field]) => ({
		name,
		type: field.type,
		required: !field.isOptional,
		pattern: field.pattern,
		fields: field.item?.shape ? describe(field.item.shape) : undefined,
	}));
}

const fromCatalog = (fields: Field[]): unknown[] =>
	fields.map((field) => ({
		name: field.name,
		type: field.type,
		required: field.required,
		pattern: field.pattern,
		fields: field.fields ? fromCatalog(field.fields) : undefined,
	}));

test("field catalog matches the website schema", () => {
	const schema = websiteSchema();
	const names = { history: "history", "history-groups": "historyGroups", events: "events" } as const;
	assert.deepEqual(Object.keys(schema).sort(), Object.values(names).sort());
	for (const [id, name] of Object.entries(names)) {
		const collection = collections[id as keyof typeof names];
		assert.deepEqual(fromCatalog(collection.fields), describe(schema[name].schema.shape), id);
		assert.equal(collection.directory, `src/website/${schema[name].loader.base.replace("./", "")}`, id);
	}
});

const website = (path: string) => new URL(`../../../../../${path}`, import.meta.url);

test("singleton and image rules point at real website paths", () => {
	const singletons = Object.entries(collections).filter(([, collection]) => collection.singleton);
	assert.deepEqual(singletons.map(([id]) => id), ["history-groups"]);
	for (const [, collection] of singletons)
		assert.ok(existsSync(website(`${collection.directory}/${collection.singleton}`)), "singleton file exists");
	const withImages = Object.entries(collections).filter(([, collection]) => collection.images);
	assert.deepEqual(withImages.map(([id]) => id), ["history"]);
	assert.ok(existsSync(website(imageRules.directory)), "image folder exists");
	assert.ok(imageRules.display.includes(imageRules.directory), "display address serves the image folder");
	assert.ok(imageRules.stored.startsWith("./") && imageRules.stored.endsWith("/"));
});
