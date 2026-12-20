# Sylvan code review

Review Procedure:

1. Leave the tree and index untouched.
2. Report regressions introduced or worsened by the diff.
3. For each finding, include the trigger, the responsible line, and the observable consequence.
4. When findings depend on context, verify the caller or check the installed framework version.
5. Note that an empty findings list is a valid outcome.

## Review guidelines

- Use `Optional<T>` when absence carries meaning in internal contracts.
- Convert nullable types only at user-facing API boundaries.
- Maintain the distinction between omitted and explicitly cleared values.
- Standard C# idioms like `TryGet` are permitted.
- Moderation/Persistence Changes: Preserve existing contracts (guild isolation, permission checks, audit history).
- Data Safety: Do not drop deployed data when removing EF models.
- Respect the requested scope and accepted trade-offs.
- Do not report findings for:
    - Direct workflows.
    - Concrete dependencies.
    - Changes lacking new tests.
    - Architectural or stylistic preferences (unless specifically requested).
- Do not introduce raw SQL into application code. Use EF Core for persistence and standard .NET synchronisation primitives for in-process concurrency.
- Do not introduce database-level locking mechanisms for application workflow coordination.

# Sylvan local development

For a code review, read the adjacent `AGENTS.md` and apply its review policy. For implementation, work in the affected feature. Preserve unrelated
staged, unstaged, and untracked work.

## Code and verification

- Sylvan runs with Administrator. Do not pre-emptively check the bot's own Discord permissions.
- Keep Discord parsing and presentation in the module. Keep persistence out of Discord modules and substantial rules in feature-local application
  code. Use Discord.NET and `BotDbContext` directly where owned. Introduce an interface or service when the feature needs it.
- Use `DotNext.Optional<T>` for meaningful absence inside bot contracts. Preserve omitted, set, and cleared states where they differ. Use ordinary
  returns and exceptions for new code.
- Follow `.editorconfig`. Write explicit constructor types and put each LINQ/EF operator on its own line, even for a single operator. Lay out
  multi-call fluent chains vertically. Name nontrivial control-flow predicates.
- Preserve guild boundaries, authority, and deployed data. For legacy imports, retain attribution and history and never replay sanctions. When a
  durable record drives a Discord action, persist it first and report partial success accurately.
- Verify the affected behaviour. For C# changes, use the relevant Release build or existing tests. Add tests for concrete regressions or meaningful
  rules. Use plain bot-owned inputs. Keep Discord.NET types and persistence infrastructure out of unit tests. Avoid framework mocks and wrappers
  introduced for testing. For prose-only changes, review the text and affected links.
- When running SylvanBot.Tests in ratgirl’s Windows checkout, run from the repo root using
  `"C:/Program Files/dotnet/dotnet.exe" test "C:/Users/ratgirl/home/proj/git/sylvan-bot/tests/SylvanBot.Tests/SylvanBot.Tests.csproj" --configuration Release`
  (PowerShell needs a leading `&`). Use the supported `sylvan-tests.rules` escalation on the first invocation. Sandboxed NUnit cannot enumerate the
  profile directory. Filter to the affected tests when useful.
- Do NOT introduce raw SQL into application code. Use EF Core for persistence and standard .NET synchronisation primitives for in-process concurrency.
  Do not introduce database-level locking mechanisms for application workflow coordination.

## Git and releases

- Continue the current feature branch. When creating a branch, use `feature/<lowercase-kebab-name>`, `hotfix/<lowercase-kebab-name>`, or
  `release/<version>`.
- Stage new task files intended for Git individually with `git add -- <path>` so Rider sees them. Leave tracked edits unstaged unless asked. Keep this
  override local via `.git/info/exclude`. Commit, push, open a PR, or deploy only when authorised.
- For requested commits, use a lowercase imperative subject, optionally prefixed with the area. Aim for 50 characters, maximum 70. Use a body when the
  reason needs explaining.
- “Push and deploy” authorises a patch release unless another version is specified. Follow `docs/releases.md`. Reuse an already committed batch or
  commit the release batch, verify remote master, and fast-forward push only the completed work to `mathematics-discord/sylvan-bot` master. Monitor
  the push-triggered run through announcement. Verify the deployed image, running bot, and healthy database in the job logs. Report the version and
  run link.

## Staff-facing copy

Use the Oxford comma. For staff mentions in public docs, follow the Role mentions section of `docs/README.md`. Staff access is permission-based. Trial
means `ModerateMembers`, Community means `BanMembers`, Senior means `ViewAuditLog`, and Administrators means `Administrator`.

For Changie, write user-visible behaviour in ordinary language and put implementation details in `Internal`. Group `Moderation` fragments by minimum
audience unless a different count is requested. Use the literal tier mention and “and above” where applicable. Role IDs are in
`docs/src/data/roles.json`. Refer to Administrators by name. Release announcements ping each affected staff role once, including Moderators when
moderators are affected.

For each GitHub issue closed by a change, add a separate `General` Changie fragment with the exact body
`[Issue #id](<github_url>) (GITHUB_ISSUE_TITLE) closed`, substituting the issue number, URL, and exact GitHub issue title.
Preserve the angle brackets around the URL to suppress Discord link previews.
Include `Closes #<id>` in the commit body for issues in this repository.
