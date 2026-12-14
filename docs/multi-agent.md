# Multi-agent coordination (`skillforge agents`)

An optional module, **off by default**. One task goes to Codex, Claude Code and Gemini CLI; each answers
independently, they review each other's structured findings, and SkillForge proposes one change that it has
verified itself. Coordination runs locally in the CLI process. There is no service, database or fourth hidden model.

> **Real providers send what you approve to their remote services.** The fake provider used by the demo runs as a
> local process and sends nothing anywhere.

## Try it offline (no network, subscription or API key)

```bash
dotnet build
dotnet run --project src/SkillForge.Cli -- agents demo --yes
```

The demo creates a temporary repository with a boundary bug (`-lt "$max"` where the upper bound must be inclusive),
an `.env` secret and a log file, then runs three fake agents as real child processes:

1. three independent analyses in parallel (planner, developer, critic);
2. the developer proposes one unified diff — deliberately also changing the lower bound;
3. the critic objects, the developer answers in **one** correction round;
4. the patch is applied to an isolated copy and the project's allowed test runs there;
5. the original file is checked to be unchanged, the patch is applied, exactly one line changes, and a second apply
   changes nothing;
6. every input the fake processes received is checked: only `range.sh`, never `.env`, the log or the test file.

Without `--yes` the demo asks before applying. `--keep` keeps the temporary workspace.

## Using it

```bash
skillforge agents enable
skillforge agents profile add work --kind corporate
skillforge agents profile provider work --provider claude-code \
  --account you@company.example --config-dir ~/.skillforge-profiles/work/claude
skillforge agents project bind . --profile work --allow src/range.sh --allow tests/range_test.sh \
  --test-arg /bin/sh --test-arg tests/range_test.sh
skillforge agents run . --mode develop --file src/range.sh \
  --task "in_range must be inclusive" --criteria "tests/range_test.sh passes"
```

| Mode | What happens | Writes files |
|---|---|---|
| `discuss` | independent analyses, merged; findings at the same location from two or more agents are shown as agreement, and any objection an agent raises is shown as a conflict | no |
| `review` | each agent reviews the diff given with `--diff` independently | no |
| `develop` | analyses → one developer proposes a diff → the others review → at most one correction round → isolated test run → you decide | only after you approve |
| `challenge` | analyses, then each agent challenges the *other* agents' structured findings | no |
| `consensus` | the same as `discuss`; agreement is always labelled **a majority opinion, not test evidence** | no |

Default roles: Codex plans, Claude Code develops, Gemini CLI tests and criticises. Change them with
`--role codex=critic`. `--rounds 0` disables the correction round; more than one is refused.

## Accounts and data

- **Profiles.** `offline-demo` is the default and has only the fake provider. Personal and corporate profiles are
  separate; a real provider in a profile names one account and the provider's own config directory
  (`CLAUDE_CONFIG_DIR`, `CODEX_HOME`). You sign in there with the provider's own login command. SkillForge never reads,
  copies or stores tokens, cookies or API keys, never falls back to the global session, another account or a paid API.
- **One profile per project.** A run uses only the project's bound profile; `--profile` that differs is refused, and a
  participant whose provider is not in that profile is refused. Approvals are never stored, so nothing carries over
  between projects or runs.
- **Account check.** Before a real provider runs, SkillForge reads its version, checks its `--help` for every isolation
  flag it is about to use, and asks the provider's own status command who is signed in. If the configured account
  does not appear there the provider is blocked (`account.ambiguous`). Gemini CLI has no verified way to pin an account
  and is therefore always blocked.
- **What is shared.** Only files on the project's allow list that you name with `--file`. Hidden files, `.git`, `.env`,
  certificates and keys, logs, credentials, symbolic links, absolute paths and `..` are refused. A task, file or finding
  that looks like it contains a secret stops the run. Uncommitted changes in a selected file stop the run unless you
  pass `--include-uncommitted`.
- **Approval.** Before each provider call you see the destination, account, phase, task, files with hashes, findings,
  diff and objections, and an approval fingerprint. Any change of content or target produces a new fingerprint and a
  new question. Non-interactive runs send nothing unless `--approve <fingerprint>` names that exact content.
- **Between agents** only validated structured findings, the diff and objections travel — never raw output.
- **Agent output is untrusted.** It is parsed against a schema (size, count and depth bounds; findings must point at a
  shared file); nothing in it is executed or turned into permissions.
- **Provider processes** start without a shell, with arguments as a list, the prompt on stdin, an empty temporary working
  directory, a rebuilt environment (`PATH`, a temporary `TMPDIR`, the config directory variable and `HOME` — nothing else; on
  macOS `HOME`, `USER` and `LOGNAME` are the user's own, because the Keychain that holds the provider's login is not
  found without them),
  no tools, no MCP servers, no session persistence, a time limit, an output limit, and the whole process tree killed on
  cancel or timeout. No permission-bypass flag is ever passed. A provider whose CLI lacks a required flag is blocked.
- **Patches** may only modify allowed files: creation, deletion, renames, mode changes (including symlinks), binary
  patches and large deletions are rejected. The patch and the allowed test command run in an isolated copy holding only
  the allowed files — never the repository. Applying re-checks every file's hash and stops if anything changed since
  the agents saw it; applying the same run twice changes nothing.

## Run records

Kept outside the repository, readable only by you (`0700`/`0600`), separated by profile and project:
`~/Library/Application Support/SkillForge/agents` on macOS (override with `SKILLFORGE_AGENTS_HOME`). Each run records
only its anonymous id, start time, status, duration and error code — no prompt, output, diff or environment.
`--keep-summary` on `project bind` adds a content-free summary (counts and statuses). Records older than
`--retention-days` (default 30) are purged after each run.

```bash
skillforge agents logs list .
skillforge agents logs delete . --profile work
skillforge agents logs delete --all
```

## Turning it off and removing it

`skillforge agents disable` stops every run. Deleting the state directory above removes all settings and records.
