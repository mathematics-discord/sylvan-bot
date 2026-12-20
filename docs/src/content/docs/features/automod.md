---
title: Automod
description: Match message text against rules and apply automatic moderation.
---

Automod checks new messages and content edits against the server's rules, including in threads. It ignores bots, webhooks, and empty text.
It does not inspect the contents of attachments.

## How matching works

Plain patterns match whole words or phrases, ignoring case. Backtick-delimited patterns are regexes, also ignoring case. Automod skips disabled
rules and rules whose action is switched off. If a regex takes too long, Automod skips it for that message and continues checking other rules.

When several rules match, Automod selects one rule. Actions take priority in the following order, from highest to lowest.

1. **Ban** attempts to ban the author permanently or for the rule's duration.
2. **Mute** attempts to time out the author for the rule's duration. An existing longer timeout is kept.
3. **Delete** only attempts to delete the message.
4. **Note** takes no action and leaves the message in place.

Even a temporary Ban wins over a Mute that matches earlier in the message. Among rules with the winning action, the earliest match wins.
If those matches start at the same position, the lowest rule ID wins. Editing a rule gives it a new ID, which can change the outcome of a tie.

For Ban, Mute, or Delete, Automod first makes one attempt to delete the message. If the message is already gone, that counts as success.
If deletion fails, Automod still attempts the selected ban or timeout. It never falls back to another rule.

## Crab names

When someone [names a crab](../../commands/crabs/#inspections-and-expeditions),
Sylvan checks the submitted text against enabled Ban and Mute rules before
checking the name format. The same priority, durations, and exemptions apply.
A match rejects the name. The inspection stays in place. Staff can identify
the rule and interaction in the audit reason without seeing the submitted text.
If a regex times out and no rule matches, the member can retry within the
original naming window.

If Sylvan cannot confirm a ban or timeout, it tries to send a private
notice to the enabled [tickets channel](../../commands/config-tickets/).
Check the member’s current ban or timeout and the Discord audit log for
the interaction before intervening. The notice omits the submitted name.
It does not open a ticket or repeat the action.

Keep this channel separate from crab gameplay and the boards. Deny
**View Channel** to `@everyone` and grant it only to staff roles and
Sylvan. If Sylvan cannot verify staff-only access, it logs a delivery
error and sends nothing publicly.

## Exemptions and settings

Members holding any configured exempt role are skipped. Staff are not automatically exempt: configure their roles if they should be excluded. If
required member-role information cannot be obtained, Automod skips enforcement rather than guessing whether an exemption applies.

Use [/automod](../../commands/automod/) to add, edit, disable, show, and list rules. Edits leave the old version disabled with its original pattern and
punishment. To see which version produced a ticket, use `/automod show` with the ID from the ticket. `/automod list` shows only active versions.

Use [/config automod](../../commands/automod-admin/) to switch actions on or off and manage exemptions. Switching an action on applies it only to active
rules. Omitting `action` changes the shared ticket-capture and Automod switch. Existing restrictions continue to expire and renew when that switch is
off. Saved changes normally take effect immediately. If a reply reports an unsuccessful refresh, the previous active configuration remains in use.

## Ticket review

Sylvan's Automod bans and timeouts require staff approval in the ticket review
queue. If Automod extends an existing timeout, that ticket returns to review.
Bans from the separate image detector are automatically accepted.

## Timed bans and failures

When adding or editing a Ban rule, enter a duration such as `2 days` for a timed ban or `permanent` for a permanent ban.

Timed bans are recorded across restarts. Sylvan removes a ban when it expires only when it can confirm that it still owns that ban. A later ban or
unban can supersede it; missing or unreadable audit history can delay removal or require manual review. A ban reaching its nominal expiry is therefore
not a guarantee that the member has already been unbanned.

Editing or disabling a rule leaves recorded bans and their expiry handling in effect, as does switching off Ban. Messages received while Sylvan is
offline are not replayed for moderation. Ask staff to review an unresolved outcome.
