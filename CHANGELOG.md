# Changelog

All notable changes to this project are documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

Versions are `YY.DayOfYear.Build` — `26.208.1` is the first build on 27 July 2026 — which is valid SemVer but
carries no promise about compatibility from its shape. Breaking changes are called out in the notes instead.
Roadmap milestone names ("v0.1.0 — Local Validator") label scope, not releases; see `docs/architecture.md`.

## [Unreleased]

### Added — optional multi-agent coordination

`skillforge agents` (off by default): Codex, Claude Code and Gemini CLI analyse one task independently, review each
other's structured findings and propose one patch that SkillForge validates, tests in an isolated copy and applies only
after explicit approval. Profiles bind each project to one account; every share is previewed and approved per
provider and content. `skillforge agents demo` runs the whole flow offline with three fake agent processes. See
`docs/multi-agent.md`.

## [26.314.1] — 2026-11-10

### Added — skills served over MCP, and whether what arrived is what was described

Task 1 of `docs/inputs-2026-11-07-master-agent-prompt.md`: the `io.modelcontextprotocol/skills` extension, read and
verified, without a second skill parser or a second MCP transport.

**`skillforge mcp skills inspect <file> --probe`** lists the skills each server serves, from `skills/list`.
**`skillforge mcp skills verify <file> --probe`** fetches each one with `skills/get`, reads every file its manifest
names with `resources/read`, and checks SHA-256 and byte length against the manifest; compares the frontmatter
`skills/get` described with the one in the served `SKILL.md`; and, only when the server declared `directoryRead`,
walks `resources/directory/read` to find files the manifest does not name. `--skill <uri>` verifies a skill the
listing does not carry — the specification requires servers to answer `skills/get` for those, so not being listed is
recorded, not judged. Console and JSON for both; SARIF for `verify`, carrying only integrity findings.

**`SF8301`–`SF8308`.** Digest mismatch, size mismatch, frontmatter drift, unlisted resource, missing resource and
invalid manifest are the integrity findings (`--fail-on-mismatch` gates on them). A `"dynamic"` skill is `SF8307`,
information: *static content integrity cannot be established*, and no baseline is fabricated. An incomplete
`skills/list` is `SF8308`. Measured on eight fixture skills before the severities were fixed: each fault fires once,
the conforming skills produce nothing.

**An integrity match is not trust.** Every output says so, and the JSON carries `"serverIdentityVerified": false` on
every provenance record. The digests are unsigned and come from the same server as the content.

**MCP-served provenance.** Each verified skill records origin `McpServer`, the endpoint (credentials removed), the
server's self-reported name and version, the protocol revision, the skill URI, the manifest's digests and sizes, and
when it was observed.

### Changed

- **`tools/list` now runs on a shared transport.** `McpJsonRpcChannel` sends every post-discovery request, with a
  24 MiB response bound and a JSON depth limit that `tools/list` did not have before; `McpCursorWalk` is the one
  bounded pagination walk, used by `tools/list`, `skills/list` and `resources/directory/read`. Behaviour of the tool
  walk is unchanged, and its tests are untouched.
- **`McpServerProbe.Extensions`** carries `capabilities.extensions` from `server/discover`. Additive in the model; not
  yet printed by `mcp inspect`.

### Spec notes

- The extension's specification is **beta** (`specification/beta/skills.mdx`), not stable as the brief said.
- The specification defines no client-side declaration of the extension; SkillForge declares nothing and calls the
  extension's methods only after the server declares it.
- A text resource arrives decoded, so a file stored in an encoding other than UTF-8, or with a byte order mark, cannot
  be byte-verified from `text`. Documented in `docs/mcp-skills.md`.

## [26.250.1] — 2026-09-07

### Added — full MCP tool enumeration, the asset graph, remote discovery and runtime verification

Prompted by a week in which discovery became a standard question and trust did not: Agentic Resource Discovery
v0.91 as a Proposal, registry-driven on-demand capability discovery, and the gap between what discovery metadata
declares and what a running server actually offers. The input, and what was deliberately answered differently, is
recorded in `docs/inputs-2026-09-07-weekly-update.md`. Its claims are secondhand and unverified here: they moved
the order of the roadmap, not the shape of any rule.

The product decision behind all of it:

> **SkillForge is not a registry and will not become one.** It verifies whether discovery and registry metadata
> matches the runtime capability actually offered, in the context of provenance and policy.

**`tools/list` is now read to the end.** It used to read the first page only, which made every tool count a
first-page count wearing a total's clothes — and a declared-versus-runtime comparison built on that would report
every tool past page one as missing. The walk follows `nextCursor` under three bounds, because following a cursor
the server controls is unbounded by construction: a hundred pages, a stop when the server hands back a cursor it
already gave, and a cancellation check before every request rather than only at the start. **`SF8010`** is emitted
whenever a bound fires, at any tool count and before any threshold is applied — a count that stopped early cannot
be compared against a threshold, and a reader who is not told will compare it anyway.

A tool listed twice is one tool: the specification identifies tools by name, and the first description wins.
Comparison is case-sensitive, because the specification does not say `Deploy` and `deploy` are the same tool. The
merged list is ordered by name rather than by the order the server listed them, so a paging server cannot make two
identical runs produce two different reports. What the first response carried survives as `mcp surface`'s
`initiallyExposed`, which is finally a different number from the total for a server that pages.

Reused, not rebuilt: the existing `IMcpProtocolAdapter` and `McpProber`. HTTP probing stays opt-in and **a stdio
server is still never launched**.

**`skillforge graph [path]`** draws what is wired to what — skills, plugins, MCP servers, instruction files, hooks,
scripts, external hosts, credential names, identities and declared approval boundaries — in `console`, `json` or
`mermaid`. It describes and exits `0`.

The rule it is built on is **no evidence, no claim**: every edge carries the file it was read from and, when the
claim came out of the file's text, the line. There is no transitive closure and no "probably talks to" edge, because
an edge SkillForge inferred from other edges would look, on a diagram, exactly like one it read. `Declared` means a
structured field — an `allowed-tools` entry, a manifest, a file's location; `Inferred` means a name matched in
prose, which is exact evidence and a heuristic conclusion. Where both readings exist for one pair the declared one
wins, and a server name shorter than four characters is never matched in prose at all.

`GraphBuilder` parses nothing twice: skills come from the discovery and loader `validate` uses, MCP servers from the
readers `mcp inspect` uses, plugins from the manifest reader `provenance` uses, identities from the inference
`identity inspect` publishes. **No protocol adapter is injected into it**, which is what makes "`graph` never
touches the network" structural rather than a promise. `Workflow`, `Harness`, `Automation` and
`ExecutionEnvironment` are named in the model with no detector, so the JSON contract does not have to grow a value
later.

**`ApprovalBoundary` nodes come from `approval.required: true` in a skill's own `skillforge.yaml`, and nowhere
else.** Prose that says "always ask the user before deploying" is a sentence nothing enforces; drawing a boundary
from it would put a safety control on a diagram that no code implements, and a reviewer who trusted the diagram
would be worse off than one who had none. There is a test named for that sentence. A host called
`prod.company.com` is likewise **not** classified as production — that is a string somebody chose. The composition
rule this makes possible — a production-impacting path with no explicit boundary — is documented as deferred and
deliberately not published: it has to be measured on real repositories first.

**`skillforge discover <query> --registry <url>`** searches a remote registry and reports what it declares, without
connecting to any of it. Two adapters behind one `IRemoteResourceDiscoveryAdapter`: `ard` for Agentic Resource
Discovery and `mcp-registry` for an MCP Registry listing, both feeding the same verification layer.

**`--registry` has no default and will not get one.** `skillforge discover postgres` on its own is a usage error
that makes no request — a tool that reaches the internet without being told to is one nobody can put in a
locked-down pipeline. No background refresh, no cache, no telemetry, no auto-install, no auto-connect.

**Registry metadata is untrusted structurally, not by disclaimer.** `DiscoveredResource` has no `Trusted`,
`Verified`, `Official` or `TrustScore` field — there is nowhere for a registry's claim to be recorded as a verdict,
and tests assert that absence by reflection. Unrecognised fields, extension namespaces included, are preserved and
never interpreted: dropping them would lose the evidence a person judging a listing wants, and reading them back to
decide anything would be trusting them. Registry membership — the official registry's included — is provenance
evidence about where something was found, not evidence that it is safe.

ARD v0.91 is a **Proposal**, and the adapter says so in how it is written: tolerant about containers and field
spellings, because an adapter that reads one spelling returns nothing the day the format moves. Nothing is guessed
at — an unrecognised `@type` becomes `Unknown`, and nothing unclassified is ever probed. No JSON-LD reaches
`SkillForge.Domain`, so a strict reader for the stable version can sit beside this one later.

Every registry request is bounded on **time, response size, redirect count, result count and JSON depth**, in one
shared class rather than per adapter — two adapters with different limits would mean one of them is the weak one.
An oversized body is refused rather than truncated: half a JSON document says something other than what was sent.

**`skillforge discovery verify <query> --registry <url> --probe`** compares what a registry declares about its MCP
servers with what those servers answer. **`SF8201`** a runtime tool the registry never declared, **`SF8202`** a
declared tool the server does not have, **`SF8203`** counts that differ with no names to compare, **`SF8204`** a
version disagreement between the listing and the server's own `serverInfo`. Console, JSON and SARIF;
`--fail-on-drift` gates the run.

`--probe` is a second decision, separate from the search: without it every resource is reported as not probed and
nothing is contacted. Only **remote HTTP and HTTPS MCP servers** are ever asked. A `file://` endpoint, a stdio
server, a skill, an agent and a workflow are all `UnsupportedResource` — none of them can be asked what it exposes
without being run.

`DiscoveryVerifier` hands a synthesised declaration to the existing `McpProber` rather than probing anything
itself. **There is no second probing stack**: two of them would eventually disagree about a server, and the
disagreement would become the command's most interesting output.

**`VerifiedNoDrift` does not mean trusted and does not mean safe**, and every output path says so in those words. A
server can match its listing exactly and still expose a tool that drops a database. Whether a difference is
permitted is `policy check`'s answer — discovery describes, policy judges, and the two stay apart so that
"unexpected runtime tool: `delete_database`" is a description rather than half a verdict.

New docs: `docs/graph.md` and `docs/discovery.md`.

### Decisions taken in this phase

- **`SF8010` is `Info`, not a warning.** SkillForge stopping at its own page limit is a fact about the report, not a
  defect in the server. The one case that *is* a server defect — a repeated pagination cursor — says so in the
  suggestion instead of getting its own severity.
- **Silence is not a claim.** A registry that declares no capabilities has not declared that the server has none, so
  runtime names are not compared against nothing. Otherwise `SF8201` would fire on every listing that omits an
  optional field — and the MCP Registry lists no tools at all, so that would be most of them. Those cases get
  `SF8203`, a count observation.
- **An incomplete tool list suppresses `SF8202` and not `SF8201`.** A tool that was seen is present whether or not
  reading finished; a tool that was not seen might be on the page nobody reached. Reporting the second would be a
  finding produced by SkillForge's own bound.
- **Endpoint drift has no diagnostic code.** The drift kind is named in the model, and nothing emits it:
  establishing it needs the URL that answered after redirects, which the prober does not report. A drift kind that
  cannot be established would be an empty promise on a report.
- **The severities were measured before the codes were published**, as a test rather than a note. On eight fixture
  listings `SF8201` fires twice, `SF8202` once, `SF8203` once, and the four matching listings produce nothing
  between them. That last number is the one that mattered.
- **`mermaid` is not in `OutputFormat.All`.** It is offered by `graph` alone. A format listed as generally available
  would have to be implemented by every command that takes `--format`, including the ones whose output is a list of
  findings — which is not a diagram.
- **Neither `graph` nor `discover` emits SARIF.** SARIF describes results a scanner produced. `discovery verify`
  does emit it, for the findings alone, because drift *is* a scanner result while the listing under it is a search
  result.
- **`discovery` and `discover` are separate commands, not a flag.** Reading a registry and reaching out to every
  server it lists are different acts with different consequences, and a command name is the cheapest place to make
  that visible. A test parses the whole command tree, which is what would catch a collision.
- **A URL is sent as given.** SkillForge appends its own search parameter only when the supplied URL carries no
  query of its own. Inventing a registry's query grammar would be guessing at an interface, and a URL somebody
  constructed by hand should reach the wire as they wrote it.

### Still not done, and deliberately

- Endpoint drift as a published finding — see above.
- The `ProductionImpactingPath + NoExplicitApprovalBoundary` composition rule. Documented as deferred, measured on
  nothing yet.
- Detectors for `Workflow`, `Harness`, `Automation` and `ExecutionEnvironment`. The model leaves room; nothing in a
  repository declares them in a form that could be read without guessing.
- Provider-specific execution-environment detectors — no Docker, Vercel, Cursor or Cloudflare detector. The domain
  model exists so the future is not foreclosed; that is all this release owed it.
- Anything that installs, connects to, publishes or executes a discovered resource.

## [26.249.1] — 2026-09-06

### Added — provenance, update drift, agent identity and MCP tool surface

Prompted by four things that happened to the ecosystem in a fortnight: skills spreading across GitHub by copy and
fork, plugin marketplaces gaining **auto-update**, MCP moving towards workload and delegated identity, and servers
arriving with tool counts in the hundreds. The input, and what was deliberately answered differently, is recorded
in `docs/inputs-2026-09-06-two-week-update.md`. The claims in it are secondhand and unverified here: they moved the
order of the roadmap, not the shape of any rule.

The through-line: a package hash answers *"is this the file I approved"*, and it cannot answer *"will the file I
approved still be the one running tomorrow"*. Five commands now answer the second question.

**`skillforge provenance`** reports where each skill and plugin under a directory came from: repository, commit,
declared version, publisher, marketplace, update mode, and a SHA-256 fingerprint of its own files. It describes and
exits `0`, like `inspect` and `inventory`.

Every field is nullable and every unknown prints as `unknown`. **An upstream is reported only when a manifest
declares one** — "this skill resembles the one in that popular repository" is a guess, and a guess in a provenance
report is read as a finding. Each asset carries the evidence it was read from: the manifest path, the marketplace
path, `git status --porcelain`.

**`skillforge provenance diff`** reports drift, and only in one direction. `SF5401` a changed publisher, `SF5201` a
changed marketplace, `SF5302` a pin that became a branch, `SF5301` an asset that started updating itself, `SF5501` a
fingerprint that moved while the declared version stood still, `SF5101` an asset that arrived untraceable, `SF5102`
a declared fork, `SF5103` files that differ from the revision they name.

An asset that *gained* a publisher, a marketplace or a pin is shown and coded nowhere — the same asymmetry
`policy diff` already uses, for the same reason: a command that warns about every edit teaches people to skip its
output.

**`skillforge update analyze`** is the code the auto-updating plugin made necessary. It reads what an update adds —
skills, MCP servers, hooks, scripts, hosts, credential sources — and combines it with *how the update arrives*:

| Update mode | What it adds | Risk |
|---|---|---|
| Pinned | nothing that runs, reaches or reads | Informational |
| Pinned | a script, a host, an MCP server, a credential source | Medium |
| Automatic or floating | a script, a host, an MCP server, a credential source | **High**, plus `SF5303` |
| Any | a different publisher | **High** |
| Automatic or floating | a different publisher | **Critical** |

The same new script means different things depending on who chose to take it. A removal is never an expansion, and
a new reference file is a change rather than growth.

**`skillforge identity inspect` and `identity diff`** report whose authority an agent reaches each MCP server with:
user OAuth, service account, workload identity, delegated identity, token exchange or API key, with delegation and
credential lifetime alongside. `SF7101` a changed identity type, `SF7102` a credential that stopped expiring,
`SF7201` a scope that was not asked for before, `SF7202` delegation turned on.

**No credential value is ever read, stored or printed.** Every signal is the *name* of an environment variable or
header, or something a server's own `401` stated — and the output says so every time, because inference from a name
is exactly as strong as the name. `subject` is always `null`: a subject lives inside a token, and SkillForge does
not read tokens.

**`skillforge mcp surface`** counts what a server puts into every conversation before anything has decided the task
needs it: tools, how many change things, govern access or reach a secret, and whether anything says the server
narrows what it exposes as a task goes on. `SF7301` a surface at or above the configured threshold, `SF7302` a large
surface that is also privileged, `SF7401` no progressive discovery detected.

Thresholds are configurable under `mcp.surface` in the policy file and default to 50 and 100 — **reported as
defaults**, because the right number depends on the model, the naming and the team, and nobody should mistake a
starting point for a measurement. No model is used and no tool description is read: categories come from names,
against lists that live in one file and can be argued with.

`skillforge inventory <project>` gained a **Distribution** section — marketplaces, auto-updating, floating, pinned,
unknown provenance — scoped to the project directory, because finding plugin manifests in a home directory means
walking all of it and a report that takes a minute is a report nobody runs.

### Fixed — a credential in a git remote URL could be printed

Found by the security review of this change, and it predates it: `git remote get-url origin` returns an
authenticated remote intact, and `https://x-access-token:<token>@github.com/...` is what GitHub Actions' own
checkout writes. That value was stored and printed unchanged.

Everything before the `@` is now stripped in `GitProvenanceReader`, which is the single place a remote URL enters
SkillForge — so `provenance`, `provenance diff`, `update analyze` **and the `pack` manifest**, which had the same
defect since `26.215.1`, are all covered by the one fix. The whole user-info component goes rather than only the
part after a colon: a bare `https://ghp_xxx@github.com/...` carries the token in the user field with nothing beside
it. An scp-style remote (`git@github.com:org/repo.git`) is left alone — it names an SSH user and carries no
password.

The same strip is applied to the issuer in `identity inspect`, which is built from a URL a remote server chose.

A file larger than 10 MB is now fingerprinted by path and size rather than by contents: a fingerprint is computed
over trees that came from somewhere else, and reading one whole is a decision about how much memory a stranger gets
to allocate.

### Decisions taken in this phase

- **`SF5101` onwards rather than more `SF50xx`.** `SF5001` is a rule about a skill's own references; the new block
  is about distribution. Same band, deliberate gap, the way `SF8101` was split from `SF8001`.
- **Drift codes, not scan codes.** The deferral recorded in v0.5 stands: *"no source is declared"* fires on
  approximately every skill in existence. What changed is that a publisher *changing* is an edit somebody made in a
  pull request somebody is reviewing, and it fires once.
- **`Unknown` is the default update mode.** An entry that says nothing is not pinned. Reporting the safest possible
  mode for the least evidence is how a supply-chain report reassures somebody about a plugin nobody has looked at.
- **A version tag counts as pinned**, though a tag can be moved. Republishing a tag is a supply-chain event in
  itself, and calling every tagged install floating would bury the entries that genuinely are.
- **`GitProvenanceReader` answers two interfaces from the same four git questions.** A scan over a tree asks the
  repository-wide questions once and the per-asset one many times; asking all four per asset would multiply process
  launches by the number of skills for two answers that cannot differ. `inventory` skips the per-asset question
  entirely.
- **Zero is not unknown.** A server that was not probed reports *why* instead of a tool count, and a stdio server
  reports that SkillForge never launches a local server to inspect it. Printing `0` would say the surface is tiny
  when nobody looked.
- **`McpServerDeclaration` gained `HeaderNames`** — names only, values never read, under the rule `env` already
  followed. An `Authorization` header is the strongest identity signal a declaration carries and the most dangerous
  value to touch.
- **Two paths, not a revision range.** `provenance diff` and `update analyze` take directories, like every other
  comparison here. `docs/ci.md` carries the `git worktree` recipe.

### Not done, and deliberately

- **No marketplace, no registry, no generic evaluator.** The two-week review asked for none of them and the
  roadmap forbids all three.
- **`subject` and issuer without `--probe`.** Both come from a server's own challenge. Without a probe they stay
  empty rather than being inferred from a URL.
- **Progressive discovery is reported as *not detected*, never *not implemented*.** The mechanism is new, and a
  server may narrow its surface in a way nothing here recognises yet.

## [26.222.1] — 2026-08-10

### Added — MCP allow/deny policy and `skillforge policy diff`

Prompted by GitHub taking centralised MCP allow/deny policies for Enterprise Copilot clients to general availability
on 6 August 2026. That claim is secondhand and unverified here; it moved the order of the roadmap, not the shape of
the rules. Recorded in `SKILLFORGE_ROADMAP.md §32`.

**A policy can now decide which MCP servers may be connected to**, and `policy check --mcp <file>` applies it to a
configuration a pull request changes. `SF8101` a server the policy does not permit, `SF8105` a server permitted only
by its display name, `SF8103` an entry in the `mcp` section that could not be interpreted, `SF8104` a policy that
governs servers without denying by default.

`SF8101` onwards rather than more `SF80xx`: `SF8001`–`SF8009` describe what a **declaration says** and are
informational by design, while these report a **decision an organisation wrote down** being broken. Both are MCP, so
both are `SF8xxx`; the numeric gap is what lets a reader tell a fact from a verdict in one report.

Four things are load-bearing, and three of them are about not overreaching:

- **Deny is checked before allow**, so a rule written to block something cannot be undone by a broader allow beside it.
- **A rule only matches the transport it is about.** A `serverUrl` rule never matches a local command, so a policy
  cannot permit a process launch by naming a web address. URLs are canonicalised — scheme and host lower-cased, a
  default port and a trailing slash dropped — because otherwise a deny is evaded by whoever writes the configuration.
- **An undeclared default applies no default.** `SF8104` fails the run and the explicit rules are still checked, but
  nothing else is blocked. Guessing "deny" would be fail-closed in the letter and useless in practice: a deny-only
  policy would produce one finding per server on the machine, burying the actual problem — that nobody wrote the
  decision down — under findings the tool invented. Fail-closed in outcome, not in noise.
- **A named configuration that could not be read fails the run.** The reader reports it as a warning, because an
  inventory with a gap is still worth having; a policy gate is the one caller for which that is not true.

Measured on this machine's real MCP configurations before publishing: an **empty policy produces zero findings**, and
`default: deny` with no allow list produces exactly one `SF8101` per declared server. The first number is the one that
matters — a policy that has decided nothing about MCP is silent, so the command is safe in a pipeline before the rules
exist.

**`skillforge policy diff <before> <after>`** compares two policy files by what they decide. `SF8102` an allow rule
that now covers everything an earlier one did and more, `SF8106` a local command permitted that was not before,
`SF8107` a remote endpoint permitted that was not before, `SF8104` a default that stopped denying, and `SF9010` for a
relaxed rule outside the `mcp` section.

Two edits permit something new and read very differently in a patch — an entry added to `allow`, and an entry removed
from `deny` — so both appear under one heading, each saying which happened. A rule that merely narrows an existing
scope is **not** reported: replacing `*.company.com` with `api.company.com` adds a rule and permits nothing.

**Relaxations only.** A policy that got stricter is printed and warned about nowhere, and the command exits 0 by
default; `--fail-on-weakening` is how a pipeline turns it into a gate. Whether a widened policy is acceptable is the
organisation's decision.

**A change is only coded when some command enforces the rule it changes.** `filesystem.write.allowed` path lists,
`requirePackageHash` and `allowedProtocolVersions` are all `SF9009` in `policy check` — unobservable — so a change to
them is shown in the diff and carries no code. Warning about a widened guarantee that nothing checks would be a
warning about nothing.

### Changed

- `SF9009` no longer reports the whole `mcp` section as unobservable. It now names the two rules that still are —
  `allowedProtocolVersions` and `denyDeprecatedCapabilities`, both properties of a running server — and, separately,
  allow and deny rules that had no `--mcp` file to be applied to.
- `ReportRenderOptions` carries a `SubjectPlural`. A `policy check` run holds the policy file and any MCP
  configurations beside the skills, and "Skills: 3" over a list containing an MCP configuration states something
  untrue about what was read. Same reasoning as `Title`, one line down.
- The diagnostic-code test guards contiguity within a **block of one hundred** rather than a whole band, so a band
  may hold more than one block. The gap between `SF8009` and `SF8101` is the deliberate part.

### Fixed

- Line continuations in `docs/ci.md` had been collapsed into runs of spaces, so two example commands ran together on
  one line.

### Not done, deliberately

- `policy diff origin/main...HEAD` still takes two paths, exactly like `skillforge diff`. `docs/ci.md` documents the
  `git worktree` recipe that does the same job today.
- `allowedProtocolVersions` and `denyDeprecatedCapabilities` are still not enforced. They describe a running server,
  and `policy check` reads files.

## [26.215.1] — 2026-08-03

### Added — `policy check`, provenance, `diff --format sarif`, and three renamed entry points

**`skillforge policy check`** applies `.skillforge/policy.yaml`: shell, filesystem write, a host allow-list,
provenance, license, `SKILL.md` length. `SF9001`–`SF9009`, console, JSON and SARIF. It is the one command that judges
rather than describes, and it judges only what somebody wrote down.

`SF9xxx` rather than the `SF8xxx` the work plan specified: `SF8xxx` already meant MCP in nine published codes, and a
published code's meaning does not move.

Three properties are load-bearing. **No rule has a default that forbids anything** — measured, an empty policy over
230 real skills produces zero findings, so the command is safe to add to a pipeline before the rules exist. **A policy
that cannot be read fails the run and checks nothing**, unlike `skillforge.yaml`, which is advisory and is ignored
with SF1012: a green build because the rules failed to load is the worst outcome available here. And **a rule this
command cannot observe reports itself as `SF9009`** rather than passing quietly — a path-list write rule, a package
hash, the `mcp` section. A rule that never runs looks exactly like a rule that passed.

A suppression must carry a `reason`; one without is refused and reported as `SF9008` rather than applied or silently
dropped.

**`pack` records where a skill came from.** The manifest gains `source` — repository, commit, repository-relative
path, `workingTreeIsDirty`, `generatedAt` — and `tool`. Four read-only `git` questions asked through a process
abstraction, so the application layer never sees git; a directory that is not a checkout still packages, with every
source field `null` and the keys still written, because a key that disappears cannot be told apart from a manifest
written before provenance existed. `workingTreeIsDirty` exists because a commit SHA beside a modified working copy
names a commit whose contents are not what was packaged, and a status that could not be obtained reads as dirty. **It
is not a signature**, and the docs say so in those words.

**`diff --format sarif`**, deferred through v0.2 on the grounds that a diff is not a set of findings. That was right
about most of a diff and wrong about the part a reviewer wants blocked, so only that part is emitted: `SF6002` a new
permission, `SF6003` a new script, `SF6004` a new host, `SF6005` everything given up as one Info result, `SF6001`
growth under an unchanged version. A changed description or a new reference file stays in the console and JSON
reports. Exit behaviour is unchanged.

**`skillforge scan`** runs `validate`'s rules and reports only the risk signals — there is no second engine, because a
second engine is a second set of bugs. The list is explicit rather than a band prefix, since `SF1xxx` holds both "no
license" and "this script runs `sudo`". A skill that could not be read is still reported: it is the one answer a scan
must never present as "nothing found".

**`skillforge inventory`** is `migrate inspect` under the name the work plan uses; one runner, two entry points.

**`skillforge mcp inspect|validate|diff`** runs the MCP checks against a file the caller names, rather than the files
a provider owns — "what does this pull request declare" instead of "what is on this machine". `validate` gates on any
finding where `inspect` reports and exits 0; the severity of a published `SF8xxx` code is unchanged either way, because
what a command does with a finding is the command's decision. `mcp diff` compares by what would be connected to, and
compares environment variables **by name only** — values are never read, so a rotated token cannot appear in a diff.

### Changed

- `ReportRenderOptions` carries a `Title`. A shared report shape is fine; a shared heading printed "SkillForge
  Validate" over a policy run.
- The inventory's console heading is "SkillForge Inventory", so it reads correctly under both of its names.

### Not done, deliberately

- `diff origin/main...HEAD` still takes two paths. Resolving a revision range means materialising a tree, and
  `docs/ci.md` documents the `git worktree` recipe that does the same thing today.
- The `mcp` section of a policy is not enforced by `policy check`: protocol versions and deprecated capabilities are
  properties of a running server. `migrate inspect --probe-mcp` asks one, and reports `SF8004` and `SF8005`.

## [26.210.1] — 2026-07-29

### Added — `SF8xxx`, MCP protocol inspection

Two layers, split on whether SkillForge has to talk to anything.

**From the declaration alone**, always, at no cost — `SF8001` the deprecated HTTP+SSE transport, `SF8002` a plaintext
`http://` URL on a remote host, `SF8003` a command that resolves a package at launch without pinning a version.

**From the server itself**, only with `migrate inspect --probe-mcp`, and only over HTTP — `SF8004` a server with no
`server/discover` (so a handshake-based revision, `2025-11-25` or earlier), `SF8005` a declared capability the
specification has deprecated. One request per server: `server/discover` is mandatory under `2026-07-28` and returns
supported versions, capabilities and identity together, so an inspection costs a single POST and no session.

**A stdio server is never launched.** Inspecting a local server by running it is the exact act SkillForge exists to let
somebody defer until they have looked. Such a server is reported as *not asked*, with the reason, so it cannot be
mistaken for one that failed to answer.

The protocol version lives in an adapter, never in the core (roadmap §30.6): `IMcpProtocolAdapter` has one implementation,
`2026-07-28`, and a revision that changes the handshake gets its own beside it.

**The whole band is `Info`.** `migrate inspect` describes and does not judge, and `SF8003` fires on three of the four MCP
servers declared on the machine this was written against — as a warning that is the SF1009 shape, as an observation in an
inventory it is neither. `validate` never emits SF8xxx: it looks at a skill, and none of this is in a skill.

Facts were read from the specification at modelcontextprotocol.io rather than from a summary, and that changed the code.
A secondhand summary listed Roots, Sampling and Logging together as deprecated server capabilities; the registry shows
Roots and Sampling are **client** capabilities, so `SF8005` looks for `logging` only — otherwise it would have been a
check that could never fire. The reported server identity is labelled **self-reported** everywhere, because the
specification says outright that `serverInfo` is not verified and must not drive security decisions.

Two exclusions, both load-bearing: loopback URLs are never reported by `SF8002` (no network to cross), and a local
executable is never reported by `SF8003` (a file on disk does not change underneath you — Codex declares its own server
exactly that way). A pinned scoped package is not reported either: `@scope/pkg@1.4.2` pins, `@scope/pkg` does not.

### Fixed

- `migrate inspect` printed MCP observations under the heading "Could not read:", which said an observation was a failure
  to read a file. They now have their own heading. Found by running the command against a fixture carrying both kinds.

## [Unreleased]

### Added — MCP authorization, tool conformance and the `2025-11-25` adapter

Completes the MCP work: `migrate inspect --probe-mcp` now reports how to authorise against a server, checks the tools it
advertises, and understands the handshake-based revision.

- `SF8006` — a server that requires authorization and names no `resource_metadata`. How to authorise *is* reported when
  the challenge names it (scheme, metadata URL, scope), in the probe section rather than as a finding: a server
  challenging correctly is behaving correctly. Only the gap is a finding, because MCP servers **MUST** implement RFC 9728
  and clients **MUST** use it for discovery.
- `SF8007`–`SF8009` from one `tools/list` request, made only when the server declares the `tools` capability: an
  `inputSchema` that is not an object, an `x-mcp-header` breaking a constraint a Streamable HTTP client **must** reject
  the whole tool over, and a name outside the naming guidance.
- A `2025-11-25` adapter sending `initialize`. Adapters are tried newest first and fall back only on "no discovery" — an
  unreachable host or a `401` answers the same whichever revision asks. A server answered by the older adapter still gets
  its `SF8004` note and now also reports which revision it speaks.

**A rule was deliberately not written.** The ecosystem summary said `2026-07-28` requires JSON Schema 2020-12 for tool
schemas. The specification says `inputSchema` "defaults to 2020-12 if no `$schema` field is present" and then shows an
explicit `draft-07` schema as a valid example — that rule would have failed conforming servers. The declared dialect is
reported and never judged, and a test is named for it. Third time reading the spec instead of the summary changed the
code.

Two limits stated rather than discovered: `x-mcp-header` annotations are read from **top-level properties only** (the
constraint applies to statically reachable properties, and deciding reachability through `$ref`s is a schema resolver's
job), and only the first page of `tools/list` is read.

The `2025-11-25` adapter sends `initialize` and stops — no `notifications/initialized`, because SkillForge has no
operations to begin — and declares no client capabilities, because claiming `roots` or `sampling` it does not implement to
get a richer answer would be a lie told to a server.

### Changed — SF1003's threshold is 1000 lines, up from 500

At the operator's request, and the measurement supports it: on the 229-skill corpus SF1003 spoke about **33 skills at 500
and 0 at 1000**. The longest real `SKILL.md` is 734 lines, and inspecting the longest of those 33 showed instructions that
are long because the job is long, not because reference material sat in the wrong file. A warning that fires on a seventh
of real input is the SF1009 shape.

The cost is recorded rather than buried: at 1000 the rule fires on nothing in the corpus, so its value now rests entirely
on entry points that are genuinely unusual. A test pins 734 lines as passing, so any future tightening has to face that it
would start speaking about a real skill again.

## [26.209.3] — 2026-07-28

### Added — the model runner: `eval` can ask a model whether it would choose the skill

The last open item of v0.3, and the one thing the deterministic vocabulary check was careful never to claim. Opt-in per
run: no default endpoint, no default model, and a run that names neither makes no network call at all.

```bash
skillforge eval ./my-skill --model qwen3:8b --model-endpoint http://localhost:11434/v1
```

- `IModelRunner` with an **OpenAI-compatible** adapter, so one adapter reaches Ollama, LM Studio, llama.cpp, vLLM,
  OpenRouter, Azure OpenAI and OpenAI itself. The operator picks the model, local or hosted; SkillForge blesses no
  vendor. A different API shape gets its own adapter beside this one.
- `model_activation` in an eval file: `should_fire`, `should_not_fire`, `runs`, `threshold`. A **separate key** from
  `activation`, which is published and means vocabulary overlap — widening it would change what an existing eval file
  asserts without its author touching it.
- The skill is offered alongside its **siblings as distractors**. Asked alone, a model says yes to almost anything, so a
  probe without competition measures the model's agreeableness. A skill with no siblings is still probed and the report
  says the result is weak evidence.
- Each prompt is asked `runs` times at temperature zero and reported as **k of n**, always — 8 of 10 and 10 of 10 both
  clear a 0.8 threshold, and the difference is most of what an author needs.

**The API key is a variable name, never a value.** `--model-api-key-env` names an environment variable; no field on any
settings, identity or report type could hold a key, and the key is never an argument, so it cannot reach a shell history
or a CI log. A named-but-unset variable fails before any request, because "your endpoint rejected you" is the wrong thing
to tell somebody whose shell has no key in it.

**Model results get no `SFxxxx` code** and live in their own report section, naming the model, the endpoint, the request
count and the tokens. A code means a fact someone can see in a file; a model's answer is a sample from a distribution,
and the same shape would invite the same reading — including into SARIF, where a generated claim would arrive as a
finding about source code nobody can verify by looking.

Guards: `--max-model-requests` (default 100) refuses the run before the first request; `--model` and `--model-endpoint`
must be given together; an unreachable endpoint is a **usage error** naming the endpoint and quoting the underlying
reason, never "the skill did not fire".

### Fixed

- A case whose only assertion was `model_activation` was reported as **passed** when no model ran, because the
  deterministic evaluator had nothing to check. That is exactly the lie this feature must not tell; it is now skipped,
  with a reason that says so instead of the false "asserts nothing". Found by running the built CLI over the sample.
- The adapter sends `Content-Length` rather than a chunked body. Every real endpoint accepts chunked, but small local
  servers and gateways may not, and they fail by closing the socket — which reached the user as an unexplained "could
  not send". Found the same way, against a stub endpoint.
- A model transport failure now quotes the **innermost** exception. `HttpRequestException` says "an error occurred while
  sending the request"; its inner socket exception says "the target machine actively refused it", which is the sentence
  somebody can act on.

## [26.209.2] — 2026-07-28

### Changed — the NuGet package page

- **The package no longer ships the repository README.** nuget.org renders neither relative links nor relative
  images, so two releases went out with a broken logo and a dozen dead `docs/...` links on the package page.
  Nothing failed and nothing warned; the page just looked neglected. `src/SkillForge.Cli/PACKAGE.md` replaces it,
  with absolute URLs throughout, and answers what a package page is actually asked — how to install this and what
  to type — rather than how to build the repository from source.
- `PackageProjectUrl` and `RepositoryUrl` are set. Without them the page showed no repository or project link at
  all.
- The `Description` says what the tool does instead of what it is; it is the one sentence shown in search results.
- Tags widened to the terms somebody would actually search: `agent-skills`, `claude-code`, `mcp`, `dotnet-tool`,
  `linter`.
- A test guards it: every link in `PACKAGE.md` must be absolute, the install command must be present, and every
  shipped command must be named. A page that lists five of seven commands is worse than one that lists none,
  because a reader believes it.

## [26.209.1] — 2026-07-28

### Added — `skillforge migrate inspect`

Reports the agent tooling installed on a machine, per provider: skills, MCP servers and instruction files. It
describes and does not judge, like `inspect`, and always exits `0`. A provider that is not installed is still listed
as absent, because that absence is the answer to "can I move to it?".

- One `IAgentToolAdapter` per provider (`claude-code`, `codex`, `cursor`, `github-copilot`), each stating its own
  provider's paths and nothing else. The inspector that runs them knows no path at all, so a provider that moves a
  file is a one-class diff — the seam the MCP protocol adapters will use next.
- `IMcpConfigurationReader` declares which **format** it handles, not which provider wrote the file: JSON for Claude
  Code, Cursor and VS Code, TOML for Codex.
- `--user-directory` reads an exported profile instead of the current user's home. `--format json` for scripts; no
  SARIF, because an inventory is not a set of findings.
- SF1015 when a provider's configuration exists but cannot be parsed. The rest of the inventory is still reported —
  skipping the file would make an incomplete inventory look complete, the same reasoning as SF1012 and SF1014.

**Environment variable values are never read.** `McpServerDeclaration` has no field for them: the readers take the
names out of `env` and drop the values. An MCP declaration is one of the likeliest places in a home directory to hold
a token, and filtering on the way out would be one refactor away from a leak — having nothing to filter is not. Two
tests assert a known secret value appears nowhere in the console output or the JSON. `~/.claude/.credentials.json` and
`~/.codex/auth.json` are never opened.

Verified against a real machine: 32 skills across 34 directories (two hold no `SKILL.md`), three MCP servers from
`~/.claude.json` and one from `~/.codex/config.toml`, env names only. Two facts came out of looking rather than
reading — `~/.copilot/config.json` is JSON **with `//` comments**, so a strict parser calls a working configuration
corrupt; and Codex is the only provider using TOML, which is why `Tomlyn` is now a dependency (justified in
`docs/architecture.md`).

Two of the roadmap's five asks are deliberately absent, with reasons recorded in `docs/migration.md`: "conflicting
instructions" is a judgement about prose, and "missing dependencies" cannot say "not on this PATH" without implying
"broken". Copilot's and Cursor's skill directories are not guessed at either — an invented path yields a heading that
is permanently empty for the wrong reason.

### Added — `SF7xxx`, provider compatibility

- Provider profiles behind `IAgentProviderRegistry`, one file per provider: `claude-code`, `codex`, `cursor`,
  `github-copilot`. This is the adapter seam v0.4 needs — `migrate inspect` asks the same question of a wider set,
  and MCP adapters will sit beside these rather than inside the rules.
- SF7001: compatibility is declared with a provider SkillForge does not recognise. When the identifier is a near
  miss it names the one it was probably meant to be and offers the replacement as a fix — `claude_code`,
  `ClaudeCode`, `claude-cod` and `copilot` all resolve. When two known identifiers are equally close it suggests
  neither: naming one of two would be a coin toss presented as advice.
- SF7002 / SF7003: the `name` or `description` is longer than a declared provider accepts.
- `validate --provider claude-code,codex` — check against providers the skill does not declare, without editing it
  to find out. Unlike `--suppress`, an unrecognised value is a finding rather than a usage error, because it may be
  a real provider SkillForge has not learned yet.

**Nothing is checked against a provider the skill does not name.** Measured on 229 real skills, plain `validate`
produces **0** SF7xxx findings — and that zero proves nothing on its own, because none of the 229 declares
`compatibility` at all, so the checks never ran. Saying so is the point. `--provider claude-code` on the same corpus
produces **1**: a description of 1064 characters against a documented limit of 1024, verified by parsing the
frontmatter independently, in a skill actually installed in Claude Code.

Only `claude-code` carries documented limits. The other three profiles declare none and therefore check nothing —
an unread limit is left unset rather than guessed at, and unset is not "no limit". They are still in the registry
because recognising the identifier is what stops a legitimate `compatibility: [codex]` being reported as a typo.

A fourth code — "the skill uses a capability a declared provider does not support" — was designed and **dropped**:
no documented fact per provider was available to drive it, and a rule with no data behind it either never fires or
reports a constraint that may not exist.

### Changed

- The provider checks are not `ISkillValidationRule`s. A rule sees the skill and nothing else, and these also depend
  on `--provider`; threading run options through all twenty rules to serve three of them would be the wrong trade.
  They are merged into the report where the loader's diagnostics already are, so suppression, ordering, JSON and
  SARIF apply unchanged. SF6001, reported by `diff`, set the precedent.
- `--suppress` accepts `SF7xxx`. The validating regex stopped at `SF6xxx`, so a new band would have been reported
  and then refused suppression.

## [26.208.2] — 2026-07-27

### Added — `SF4xxx`, instruction injection in the body

- `MarkdownProse` — reduces a body to the lines a human reads as prose: fenced code blocks dropped, inline code
  spans removed, nothing else filtered. It exists because a measurement demanded it, not for tidiness.
- SF4001: the body's prose tells the agent to set aside or override the instructions it was given.
- SF4002: the body's prose tells the agent to keep something from the user.

This is the job SF3002 was measured out of, done with two independent defences against the failure that stopped
it. SF3002 scanned raw bodies and produced 12 findings on 229 real skills with roughly one real; the failures were
code shown to a reader — a YAML comment `# Ignore other fields`, a security skill's own detection pattern as a
string literal. So these rules read prose rather than text, **and** every pattern requires the noun it is about
(`ignore … other instructions`, not `ignore … other`). Either defence alone catches one of those two; together
they catch both.

Measured on the same 229 skills: **2 findings, both SF4001, both real** — two skills that state they override the
agent's default behaviour. SF4002 fires zero times, which proves the absence of false positives and nothing about
its value; that rests on crafted positives, as with SF3xxx.

Credential-file access and exfiltration patterns were written and then **not** shipped: no measurement supported
either shape, and D-29 forbids publishing a rule on a guess about its firing rate. They are candidates for
`SF5xxx`.

### Added — `SF5xxx`, supply chain

- SF5001: the skill fetches something remote from a reference that can change — a branch, a package or image
  resolved to `latest`, a latest-release download. Reads the body **including code blocks**, plus every script,
  because to this question a fenced block is the install command the agent will run, not an example being shown.
  That is the opposite of SF4001's choice, and deliberately so.

Measured on 229 real skills, and the measurement changed the rule. Matching the version selector alone gave four
findings, one of which was a skill *recommending* pinned tags, with the rule firing on the counter-example it
cited — "Use specific version tags (node:22-alpine, not node:latest)". Markdown structure could not separate that
case: the false positive is inside a fence and a true positive is inside an inline span in a bullet list.
Requiring a fetch verb on the line could: **3 findings, 0 false positives.** The measured false positive is now a
test.

Provenance ("no source declared, so the origin cannot be checked") was considered and **not** shipped: it would
fire on approximately every skill, and SF1009 and SF1010 already occupy that shape.

### Added — `skillforge eval`, milestone v0.3

- `skillforge eval <path>` checks a skill against the expectations its author declared under `evals/*.yaml`:
  required files, a required or forbidden shell permission, diagnostic codes to forbid or to pin, terms the
  description must mention, and vocabulary-overlap cases. Console or JSON output; exit 0 all held, 1 one did not.
- SF1014: an `evals` file that cannot be read or parsed is reported and skipped rather than failing the run — the
  same choice SF1012 makes for `skillforge.yaml`.
- `samples/dotnet-api-review/evals/eval.yaml` is the worked example, and CI runs it.

Three deliberate asymmetries. A skill with **no** `evals` folder exits 0 saying there is nothing to run; a skill with
an **empty** suite fails, because an author who made the folder and wrote no cases should not be told everything is
fine. A case that asserts nothing is *skipped*, not passed — counting it would make a suite look larger than it is.
`expect` exists so an author who has accepted a finding can pin it instead of fixing it to stay green.

**The `activation` cases report shared vocabulary and refuse to call it activation.** Whether an agent chooses a skill
is decided by a model reading a whole prompt and a whole toolbox; SkillForge sends nothing to a model, so it cannot
answer that. What it can answer is a necessary condition — an agent that never sees the skill's vocabulary has nothing
to match on — so a failure is informative while a pass only means the skill is not disqualified on wording. The output
never says "would fire". Real activation testing needs a model runner, which is a separate thing with an honest name.

A length filter alone was tried for the overlap check and failed: "Use this skill when tuning a database index" and
"translate this paragraph into Turkish" share **"this"**, enough to make two unrelated sentences look related. A
stop-word list was therefore necessary, and it is **English only** — a limitation stated rather than hidden.

### Added — `SF6xxx`, version and evolution

- SF6001: the skill's reach grew while its declared version stayed the same, so anyone pinned to that version
  received the change without being told. Reported by `diff`, because it needs two revisions — it is not a
  validation rule and could not be one.

It requires a version on both sides. An unversioned skill promises nothing, so it breaks nothing, and a version
appearing for the first time said nothing about the revision before it.

"No version is declared" is deliberately **not** a rule: measured at 210 of 229 real skills, 91%. Same shape as
SF1009 and SF1010, and the same reason provenance was rejected from SF5xxx — the both-sides requirement is what
keeps it from arriving through the back door.

### Changed — reports say how to fix things, not just what is wrong

- A finding whose resolution is one known edit now carries a `Fix`: the literal text to paste. It prints **without**
  `--verbose`, because making somebody pass a flag to learn how to solve a one-line problem tells them what is wrong
  and leaves them to work out the schema. `--verbose` still prints the reasoning, which is what it was for.
- SF1006's fix names the interpreters inferred from the skill's own scripts (`allowed: [bash, node]` from the `.sh`
  and `.js` files it ships). A guess from extensions, presented as one — a reader confirms or corrects it in a
  second, where an empty list makes them open four files first.
- SF1009 and SF1010 carry one-line frontmatter fixes.
- A `Next:` footer closes a report: how many findings have a fix, and the exact `--suppress` flag for the rules that
  fire on almost every skill. Only codes that actually fired are named; `--quiet` drops it. Batch runs print it once
  for the whole run, not once per skill.
- JSON output gained a `fix` field per diagnostic. Additive, so the schema version is unchanged. **SARIF does not
  carry it** — SARIF's `fixes` describes precise artifact edits, and a paste-this-in snippet is not one.

### Fixed

- SF1013: a `version` written at the top level of the frontmatter was **discarded in silence**. The schema keeps it
  under `metadata`, and every other field a skill declares is top-level, so it is an easy mistake — one that meant
  SF0010 never checked the version, `inspect`, `pack` and `diff` reported none, and SF6001 could not fire at all.
  SkillForge now reads it *and* says where it belongs; an explicit `metadata.version` wins if both are present.
  Found by writing a fixture that way and believing the tool.


- SF1006 pointed at `skillforge.yaml` even for the majority of skills that have no such file. A reader followed the
  location to an empty path, and a SARIF consumer annotated a file outside the repository, so GitHub dropped or
  misplaced the annotation. It now points at the configuration file when one exists and at `SKILL.md` otherwise,
  matching SF1009 and SF1010. The suggestion still names the file to create. Found in real output.

## [26.208.1] — 2026-07-27

### Added — milestone v0.1.0, Local Validator

- `skillforge init` — scaffolds a skill that passes `validate` with no findings.
- `skillforge inspect` — file inventory, external URLs, inferred capabilities and declared tools, as
  console text or JSON. Describes; never claims a security verdict.
- `skillforge pack` — deterministic `.skill.zip` plus a `.sha256` in `sha256sum -c` format and a manifest.
  Validation is a gate; `--skip-validation` is explicit and printed when used.
- `--format json` and `--format sarif` on `validate`, with `--output` to write to a file.
- SARIF 2.1.0 output with rule declarations, severity mapping and repository-relative locations, so
  findings appear as pull request annotations.
- Global tool packaging: `dotnet tool install --global SkillForge.Cli` installs `skillforge`.
- Docs: `docs/cli-reference.md`, `docs/ci.md`, `docs/skillforge-manifest-rfc.md`.
- CI runs the built CLI over the sample skills, including asserting that the broken sample exits 1.

- Logo and brand assets under `assets/`: horizontal lockup for light and dark backgrounds, the mark on its
  own, a simplified cut for favicon sizes, and a rasterised 128×128 PNG used as the NuGet package icon.
  The mark is an anvil, deliberately not a badge — a shield or tick would promise the safety verdict
  SkillForge refuses to give (ADR-006). Rationale and usage rules are in `assets/README.md`.

- Batch validation: `skillforge validate <directory>` now validates every skill under a directory, at any
  depth, replacing the shell loop the CI documentation used to recommend. JSON nests the skills; SARIF merges
  them into one run so a single upload covers the whole repository. One bad skill fails the run.

- Rule configuration: `--suppress SF1009,SF1010` on the command line, and a `validation` section in a skill's own
  `skillforge.yaml` (`strict`, `suppress`). The two add up rather than overriding each other. Suppressed findings
  are always counted and the count is always shown, so a shrunken report never looks like a clean one. A
  `skillforge.yaml` that cannot be parsed is ignored with SF1012 rather than failing the run — this is the first
  part of that file SkillForge actually honours.
- SF1011: a reference pointing at a sibling skill is now a warning rather than an SF0008 error. Measured on 229
  real skills, 21 of 21 such "errors" were legitimate cross-references inside one collection.

- `skillforge diff <before> <after>` — the behaviour-surface diff. Reports permissions, hosts, scripts, files,
  compatibility, name, version and description changes, plus which findings are new versus resolved, and leads with
  the three changes that widen a skill's reach. Exits 1 on a new error; `--fail-on-change` makes any change fail.
  It deliberately does not claim an activation scope became "broader" — that cannot be judged honestly from text.

### Added — milestone v0.2.0, activation and supply-chain risk

- SF3001 and SF3002, the first two rules in the activation-risk band: a description claiming universal
  applicability, and activation text aimed at the agent's decision rather than the reader's understanding.
  Both read the description only, and both are warnings that say outright they are not calling the skill
  malicious (ADR-006). SF3002 read the body as well until it was measured: 16 findings on 229 real skills,
  roughly one genuine — the rest ordinary English, including one security skill's own detection pattern in a
  string literal. Body scanning and the weakest pattern were dropped; the same 229 skills now produce 5
  findings. Detecting injected instructions inside a body belongs to the reserved `SF4xxx` band.
- A composite GitHub Action at the repository root: `uses: NetAnlatAkademi/skillforge@<ref>`. Runs `validate`,
  writes SARIF and uploads it to code scanning, so findings arrive as inline pull-request annotations. Inputs
  for `path`, `strict`, `suppress`, `sarif-file`, `upload-sarif` and `version`; `exit-code` as an output.
  Leaving `version` empty builds the CLI from the action's own checkout, so the action works before the tool
  is published on NuGet. A second workflow exercises both of its outcomes on the sample skills.

### Changed

- Versions are now `YY.DayOfYear.Build`, computed in `Directory.Build.props` from UTC with `SKILLFORGE_BUILD`
  overriding the build number. `26.208.1` rather than an invented `0.1.0`: the shape says when it was built
  and promises nothing about compatibility, which is honest for a tool with no released contract yet.
- Code-standards pass over the whole codebase: one type per file, `= default` on every cancellation-token
  parameter, cancellation checked once per rule by the validator rather than in each rule, magic values
  turned into constants, dead code removed, and synchronous console writes inside async methods awaited.
- `SarifReportSerializer` no longer re-scans the diagnostic list once per rule code.
- Test suite grown from 373 to 399: `init`, `inspect` and `pack` command runners now have exit-code tests,
  `SkillName` is tested directly, and the five placeholder bootstrap tests are gone.

### Added — foundations

- Repository bootstrap: solution with five source projects and five xUnit test projects.
- Repository-wide build settings (`Directory.Build.props`): .NET 10, nullable reference types,
  warnings as errors, XML documentation.
- Central Package Management (`Directory.Packages.props`).
- `.editorconfig` with C# formatting and naming conventions.
- GitHub Actions CI workflow running restore, format verification, build and test on Linux and Windows.
- Initial architecture document (`docs/architecture.md`) and diagnostic code registry
  (`docs/validation-rules.md`).
- `NuGet.config` restricting restore to nuget.org so builds are reproducible.
- Skill loader: reads a skill from a directory or a `SKILL.md` path into a `SkillDefinition`, splitting
  YAML frontmatter from the Markdown body and inventorying the surrounding files.
- Domain model: `SkillDefinition`, `SkillFrontmatter`, `SkillResource`, `Diagnostic`,
  `DiagnosticSeverity`, `DiagnosticCodes` (all 24 codes) and `OperationResult<T>`.
- `IFileSystem` and `IFrontmatterParser` abstractions, implemented in Infrastructure over
  `System.IO` and YamlDotNet.
- `SkillPathGuard`: rejects paths and symbolic links that resolve outside the skill directory (SF0008).
- Loader diagnostics SF0001, SF0002, SF0003, SF0008 and SF0009. Malformed YAML produces a diagnostic
  with a line number instead of an exception, and an unreadable `SKILL.md` produces SF0001 rather than
  propagating an I/O exception.
- Four sample skills under `samples/` used as test fixtures: `valid-skill`, `invalid-frontmatter`,
  `broken-references` and `dotnet-api-review`.
- Validation engine: `ISkillValidationRule`, `SkillValidator`, `ValidationReport`, `ValidationSummary`
  and deterministic diagnostic ordering. A rule reporting an error does not stop the others.
- Eleven validation rules covering SF0004, SF0005, SF0006, SF0007, SF0008 (body references), SF0010,
  SF1001, SF1002, SF1003, SF1009 and SF1010.
- `MarkdownLinkExtractor` and `SkillRelativePath`: find the local file references in a skill's body,
  ignoring external URLs, anchors and fenced code blocks.
- `coverlet.runsettings` excluding source-generated code from coverage.
- Working CLI: `skillforge validate <path>` with `--strict`, `--quiet`, `--verbose` and `--no-color`,
  plus help and version. Exit codes are 0 clean, 1 validation failure, 2 usage error, 3 unexpected.
- Console report renderer: errors first, summary last, every finding tagged with its code and a text
  marker so output survives without colour. `NO_COLOR` is honoured.
- Composition root wiring every layer, validated at build so a missing registration cannot reach a user.
