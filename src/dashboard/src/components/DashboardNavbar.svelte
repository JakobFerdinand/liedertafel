<script lang="ts">
	let user = $state<{ name?: string; avatar?: string } | null>(null);

	let open = $state(false);
	let path = $state("");

	const groups = [
		{
			id: "analyse",
			label: "Analyse",
			icon: "M5 20V10M12 20V4M19 20v-7",
			links: [
				{ href: "/statistik", label: "Statistik" },
				{ href: "/sessions", label: "Sitzungen" },
			],
		},
		{
			id: "inhalt",
			label: "Inhalt (CMS)",
			icon: "M4 20h4L19 9l-4-4L4 16v4zM13 7l4 4",
			links: [
				{ href: "/geschichte", label: "Geschichte" },
				{ href: "/termine", label: "Termine" },
			],
		},
	];

	$effect(() => {
		path = window.location.pathname.replace(/(.)\/$/, "$1");
	});

	$effect(() => {
		let cancelled = false;
		const controller = new AbortController();
		fetch("/.auth/me", { signal: controller.signal, cache: "no-store" })
			.then((res) => (res.ok ? res.json() : null))
			.then((data) => {
				if (cancelled) {
					return;
				}
				const principal = data?.clientPrincipal;
				if (!principal) {
					return;
				}
				const avatarClaim = principal.claims?.find(
					(c: { typ?: string }) => c.typ === "avatar",
				);
				user = {
					name: typeof principal.userDetails === "string" ? principal.userDetails : undefined,
					avatar: avatarClaim ? avatarClaim.val : undefined,
				};
			})
			.catch(() => {
				user = null;
			});
		return () => {
			cancelled = true;
			controller.abort();
		};
	});
</script>

<svelte:window onkeydown={(event) => event.key === "Escape" && (open = false)} />

<nav class="navbar" aria-label="Hauptnavigation">
	<div class="container navbar-inner">
		<a class="navbar-brand" href="/">Liedertafel Dashboard</a>
		<button
			type="button"
			class="navbar-toggle"
			aria-expanded={open}
			aria-controls="navbar-menu"
			aria-label={open ? "Menü schließen" : "Menü öffnen"}
			onclick={() => (open = !open)}
		>
			<svg viewBox="0 0 24 24" aria-hidden="true">
				<path d={open ? "M6 6l12 12M18 6 6 18" : "M4 7h16M4 12h16M4 17h16"} />
			</svg>
		</button>
		<div id="navbar-menu" class="navbar-menu" class:open>
			<a href="/" aria-current={path === "/" ? "page" : undefined}>Start</a>
			{#each groups as group (group.id)}
				<div class="navbar-group navbar-group-{group.id}" role="group" aria-labelledby="navbar-group-{group.id}">
					<span class="navbar-group-label" id="navbar-group-{group.id}">
						<svg viewBox="0 0 24 24" aria-hidden="true"><path d={group.icon} /></svg>
						{group.label}
					</span>
					{#each group.links as link (link.href)}
						<a href={link.href} aria-current={path === link.href ? "page" : undefined}>{link.label}</a>
					{/each}
				</div>
			{/each}
			<div class="navbar-account">
				<a href="https://liedertafel.at" rel="noreferrer" target="_blank" onclick={() => (open = false)}>Zur Website</a>
				{#if user}
					<span class="navbar-user">
						{#if user.avatar}
							<img class="navbar-avatar" src={user.avatar} alt="" />
						{/if}
						{user.name}
					</span>
				{/if}
				<a href="/.auth/logout">Abmelden</a>
			</div>
		</div>
	</div>
</nav>
