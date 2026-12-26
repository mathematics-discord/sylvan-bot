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
batch after success. Discord announcements never ping anyone, even when the
notes contain mentions. Documentation deployment runs independently after scanning.

Deployment runs queue (up to 100 pending runs) without cancelling earlier runs.
GitHub orders them by when they enter the queue, not by push time. Rerunning a failed run
keeps its original push range and batch SHA; it does not pick up the latest
master. A rerun can redeploy that older release, and rerunning a successful
announcement can post it again. There is no manual arbitrary-image route.

## Recovering a release

If an amended push broke release detection, run **Deploy Sylvan Bot to VPS**
on `master`. Enter the current version in `release_version` and leave
`deploy_image` unchecked. For example, to recover v1.8.6, run

```sh
gh workflow run deploy-production.yml --ref master -f release_version=v1.8.6
```

The workflow finds the commit that added that version's notes, validates it
against its first parent, and scans, builds, and deploys that exact commit.
Later commits can fix the workflow without changing the image. A successful
deployment posts the announcement again, so check Discord before retrying.
If only the announcement failed, rerun the failed job.

Leave the version blank and tick `deploy_image` to deploy the tip of master
silently. Leave both inputs at their defaults to apply configuration only.
A configuration change can reconnect the bot.

## Reviewing a deployment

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

Verify release tooling locally with:

```sh
python -m unittest discover -s scripts/tests
actionlint
```

Actionlint 1.7.12 does not yet recognise GitHub's documented `queue: max`
property; its syntax warning for that property is a known tooling limitation.
