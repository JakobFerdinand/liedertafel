import assert from "node:assert/strict";
import test from "node:test";
import { cmsCallbackTarget } from "./cms-auth-callback.ts";

test("callback preserves code and state while removing the reserved API parameter", () => {
	const code = "test+code&?#=ä";
	const state = "0123456789abcdef0123456789abcdef";
	const target = new URL(cmsCallbackTarget(`?${new URLSearchParams({ code, state })}`), "https://preview.example");
	assert.equal(target.origin, "https://preview.example");
	assert.equal(target.pathname, "/api/cms-auth/complete");
	assert.equal(target.searchParams.get("oauth_code"), code);
	assert.equal(target.searchParams.get("state"), state);
	assert.equal(target.searchParams.has("code"), false);
	assert.equal(target.searchParams.size, 2);
});

test("callback cannot be redirected by arbitrary incoming parameters", () => {
	const target = cmsCallbackTarget("?code=test&state=wrong&redirect_uri=https://evil.example&next=//evil.example&oauth_code=injected");
	assert.equal(target, "/api/cms-auth/complete?oauth_code=test&state=wrong");
});

test("missing, empty or duplicate OAuth values reach the error flow without exchanging a code", () => {
	for (const query of ["", "?code=test", "?state=wrong", "?code=&state=wrong", "?code=test&state=",
		"?code=one&code=two&state=wrong", "?code=test&state=one&state=two", "?error=access_denied&state=wrong"]) {
		assert.equal(cmsCallbackTarget(query), "/api/cms-auth/complete", query);
	}
});
