# Preparing a release

From the repository root, with Changie 1.26.0, Git, Bash and Python installed:

```sh
bash scripts/prepare-release.sh patch
# Or: bash scripts/prepare-release.sh custom 0.5.0-alpha.1
```

The helper batches pending fragments, merges `CHANGELOG.md` and updates
`version.json`. Review and commit those changes together, including the new
`.changes/v<version>.md` and consumed fragments. Push the release to `master`
when ready to deploy. CD does not run Changie or create commits.

Each master push checks its first-parent history. A batch must advance the
version and add matching, nonempty release notes in the same commit. Ordinary
changes, pending fragments and edits to existing notes do not deploy. Invalid
batches or unavailable history fail detection rather than guessing a release.
Merge commits are compared with their first parent.

If a push contains several batches, CD selects the newest valid one. It scans,
builds and deploys that exact commit; later changes in the push are excluded.
All three CodeQL scans must succeed before image or documentation publication.
Production deployment uses the SHA-tagged image and announces the selected
batch after success. Documentation deployment runs independently after scanning.

Deployment runs queue (up to 100 pending runs) without cancelling earlier runs.
GitHub orders them by when they enter the queue, not by push time. Rerunning a failed run
keeps its original push range and batch SHA; it does not pick up the latest
master. A rerun can redeploy that older release, and rerunning a successful
announcement can post it again. There is no manual arbitrary-image route.

## Reviewing a deployment

Staging selects the pushed commit. Production selects the batch commit.
To apply production configuration without publishing a release, run **Deploy
Sylvan Bot to VPS** manually on master. This keeps the installed image and
does not announce a release. A configuration change can reconnect the bot.

The plan compares the selected Git template with the installed base on
ratvps. Identical templates proceed automatically. For a change, open the
plan summary and check the target, selected SHA, hashes, and diff. Keep
templates free of secrets. If the installed blob is absent from Git, inspect
the drift privately on ratvps before retrying.

Only a human reviewer should approve **infrastructure**. Its key can control
the host through Compose. Inspect the caller, deploy-stack.yml, checkout
revision, scripts/deploy.py, and any other code with key access at the **run
commit**, which may differ from the selected commit. Check the proposed
images, mounts, privileges, logging, and data paths. Reject unexpected changes
or requests, even on an allowed branch. Never bypass the gate.

The host checks the baseline under the deployment lock, validates with the
private environment and overrides, and applies before replacing the base.
An image update requires the installed digest to match. Rerun all jobs for
a fresh comparison after drift or refusal. Inspect partial failures first.
Retrying the same approved template is safe if already installed.

## Host recovery

On ratvps, check `sylvan-storage-check` and the maintenance guard first.
Use `sudo sylvan-compose production ps` and `config --quiet` (or staging).
Never log expanded configuration. During repairs pause deployments and
hold `/var/lib/sylvan-deploy/lock` with flock. In the stack directory under
`/opt/sylvan-bot`, compare the installed base with the reviewed revision.
Failed apply can leave containers ahead of the file. Reconcile the installed
version with `sylvan-compose production up -d --no-deps --pull never bot`.
For a completed promotion, prefer reverting the template in Git and repeating
review. Emergency recovery can validate `.deploy-state/previous-compose.yaml`
via the absolute SYLVAN_TEMPLATE path, then restore it atomically with the
original base ownership and mode. For image rollback use the previous image
from `.deploy-state/previous-image.txt` in the protected .env and reconcile
the bot and image history. Check gateway connection and database health.

Production Valkey has its own sylvan-valkey.service. Keep the main supervisor
startup limited to postgres and bot. Stop the Valkey unit and container when
rolling back to a base without Valkey. Leave encrypted data in place.
Check authenticated health and RDB save status after recovery.

Keep the old deploy login and helper for historical runs until staging, an
approved promotion, and a real production image release have succeeded.
The old workflow only accepts its matching installed template. Before
authorised retirement check queued and active runs and organisation secret
consumers. Remove obsolete login access, sudo rules, helpers, and the legacy
client and solution entry. Revoke this repository's old VPS_USER and
VPS_SSH_PRIVATE_KEY access while preserving shared host settings, documentation
deployment, and recovery access.

Verify release tooling locally with:

```sh
python -m unittest discover -s scripts/tests
actionlint
```

Actionlint 1.7.12 does not yet recognise GitHub's documented `queue: max`
property; its syntax warning for that property is a known tooling limitation.
