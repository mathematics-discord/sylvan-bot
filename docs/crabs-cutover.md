# Crabs cutover and Order 02

Use the [production release procedure](releases.md). Run the following commands over SSH on `ratvps`.
Keep logs filtered to startup, receipt IDs, and aggregate counts. Never print the environment or expanded Compose configuration.

## Before the push

* Check for queued or concurrent deployments. Record the running image, configured channels, officer and player totals, and open tenure.
* Run `sudo sylvan-backup backup-test production`. Require the encrypted backup and isolated restore to match all relation fingerprints.
* Confirm one production bot and no other writer. The locked Compose replacement stops the old bot before starting its successor. Never start a second instance. The first hosted service applies the additive schema and checks conversion even on restart. Gateway admission waits for a committed version 2 with all 5,000 identities, the original service and tenure records, and the complete player order checked in the transaction.

## Check the new process

Wait for scanning, deployment, and the technical announcement. Never replay an announcement. Match the selected full SHA and running image ID, check for later deployments, and require healthy dependencies.

```sh
sudo sylvan-compose production ps
sudo docker inspect -f '{{.Config.Image}} {{.Image}} {{.State.StartedAt}} {{.RestartCount}}' "$(sudo sylvan-compose production ps -q bot)"
sudo sylvan-compose production exec -T postgres pg_isready
sudo sylvan-compose production exec -T valkey valkey-cli ping
sudo sylvan-compose production exec -T postgres sh -c 'psql -X -U "$POSTGRES_USER" -d "$POSTGRES_DB"' <<'SQL'
SELECT "ActVersion", COALESCE("GameplayChannelId","ChannelId") AS gameplay,
       "BoardChannelId", "GazetteRoleId", "GazetteRoleCreation", "Proclamation"
FROM crab_settings WHERE "GuildId" = 268882317391429632;
SELECT p->'Identity'->>'Slot' AS slot, p->>'Id' AS message
FROM crab_settings, jsonb_array_elements("Publication"->'Active') p
WHERE "GuildId" = 268882317391429632 ORDER BY (p->>'Id')::numeric;
SQL
```

Require the new process's conversion check and `Crabs gateway Ready as 1047638135653285929` in the production info log, successful command registration for Mathematics Discord, and no outstanding startup or migration error. Confirm version 2, the live roster, and the continuing open tenure. Check Discord command access for the new `/crab2` group.

Expect slots 0, 4, 1, 2, then 3 once a Gazette is due. Repairs retain issue identity and stay silent. Check the bound ?? role and outstanding grants. Leave a temporary `crab-gazette-<intent>` intact for recovery. Resolve conflicting permissions or ambiguous receipts before intervening. The proclamation is independent of board and role availability.

## Release once

Recheck the image, guild, and current gameplay channel. Only for a healthy cutover and a **Pending** receipt in the guild above, run this command with the confirmed gameplay ID.

```sh
sudo sylvan-compose production exec -T bot dotnet SylvanBot.dll crabs-order-02 release 1583293086681800919
```

This queues a local request. Check the row again. If still Pending after container replacement, repeat the checks before reissuing. **Released** resumes automatically. **Attempting** pins the channel, history boundary, and marker. Sylvan searches that channel for one matching message. Leave it intact. If reads fail, restore access and wait for reconciliation. An absent or ambiguous match requires investigation. Never reset the receipt or send a copy.

For **Verified**, compare the saved message and marker with a fresh publisher readback. This command cannot send.

```sh
sudo sylvan-compose production exec -T bot dotnet SylvanBot.dll crabs-order-02 verify 1583293086681800919
```

Require a new `Order 02 verified by full text readback` log for the pinned author, channel, marker, and message. Deletion never reopens a verified receipt.

## Recovery

If startup fails, keep older binaries off the upgraded database. Correct the fault and restart the same release. Completed guilds are skipped. Before admission only, an explicitly coordinated restore requires a matching binary, proof that no subsequent activity would be lost, and reconciliation of all public effects. After play resumes, fix forward. Never downgrade the schema, flush Valkey, or restore over new activity.
