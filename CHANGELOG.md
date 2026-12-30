# Changelog

Release notes are curated by hand with [Changie](https://changie.dev/).

# v1.8.9 - 2026-12-30
## General
### Changed
- [Issue #81](<https://github.com/mathematics-discord/sylvan-bot/issues/81>) (/poll result clarity improvements) closed
- Poll results now reply to the original poll and include the full question and vote totals. If more than 100 people vote in a public poll, Sylvan mentions voters across several replies, each with the complete result.
# v1.8.8 - 2026-12-29
## General
### Changed
- The Admiralty Gazette now lists promotions to Captain (OF-5) and above only. Longer issues continue across multiple posts without an attached supplement.
### Fixed
- The Admiralty Gazette now only pings the subscriber role, <@&1584250203668615328>. Members mentioned in an issue no longer receive individual pings.
# v1.8.7 - 2026-12-29

## Moderation

### Fixed

- Sylvan no longer creates moderation tickets for an automated app removal. <@&1328097118644338779> and above can still find earlier
  records in ticket history. They no longer appear in the review queue.

# v1.8.6 - 2026-12-26

## Moderation

### Fixed

- Fixed a ModMail delivery issue that could leave staff with a ping and no message. ModMail now pings only when a conversation starts or a member’s DM
  reopens a resolved conversation. Further messages and staff replies stay quiet. `/modmail resolve` marks the post **Resolved** and archives it
  immediately. `/modmail unresolve` reopens it quietly. The `close-after` setting is gone. On existing **Unread** posts, replace the tag with
  **Unresolved** manually.
# v1.8.5 - 2026-12-25

## General

### Changed

- ModMail now confirms each delivery with **Delivered to the Moderation Team**. If staff temporarily silence you, you can message them again at the
  time shown in your DM. You’ll only get a second notice if staff lift the silence early.

### Fixed

- [Issue #75](<https://github.com/mathematics-discord/sylvan-bot/issues/75>) (Sylvianmail should reply with a different emoji to distinguish anonymous
  replies from signed replies visually for other mods) closed

## Administration

### Changed

- Administrators now need to create the `Unread`, `Unresolved`, and `Resolved` tags before selecting a forum with `/config sylvanmail`. The names are
  case-sensitive. You can use any emoji or none.

## Moderation

### Changed

- <@&1522665207225127034> and above with ModMail access can now tell how a reply was sent from the reaction left on it. 🕴️ means anonymous and 🧍 means
  signed. Drafts expire after 30 minutes. Write a fresh post after cancellation, expiry, a restart, or a failed send. Delivery errors now include
  Discord’s explanation when available. Sylvan pings the configured role only for new posts and when a post becomes **Unread**. Resolved posts are
  archived on schedule. ModMail leaves thread locks alone.

## Internal

### Changed

- ModMail now tracks recent DM IDs and reply drafts in memory. It no longer writes or reads individual delivery records. Existing records remain in
  place, and conversations and silences still persist across restarts.
# v1.8.4 - 2026-12-21
## General
### Fixed
- Sylvan no longer repeatedly deletes and reposts the last page of the Admiralty Gazette when it includes a supplement.
# v1.8.3 - 2026-12-21
## General
### Fixed
- Crabs now shows usernames without profile links to prevent unwanted Discord previews. Promotion and command notices still mention the person who named the officer.

# v1.8.2 - 2026-12-21
## General
### Fixed
- You can now subscribe or unsubscribe using the buttons on any issue of the Admiralty Gazette, including the first issue.
# v1.8.1 - 2026-12-21
## General
### Fixed
- Crabs promotion and naming notices now link to the user's Discord profile without showing a profile preview.
# v1.8.0 - 2026-12-21
## General
### Added
- The Admiralty Gazette brings the morning and evening news at 08:00 and 20:00 UTC. One subscription covers both editions. Each issue records changes of command, promotions, and the closing watch.
### Changed
- Crabs now credits the people who named officers with linked Discord usernames. Promotion and command notices mention the namer. The Gazette mentions each namer once for promotions, taking command, or keeping the watch. Service numbers, ranks, and private manifests are easier to read.
### Fixed
- Restarting Sylvan or reconnecting to Discord no longer starts an extra seal hunt.
## Internal
### Changed
- The Gazette saves the closing watch and service totals, reconciles interrupted sends, and retires the previous issue only after verifying every part of its successor.
# v1.7.5 - 2026-12-20
## General
### Fixed
- Crabs results ping the caller, and boards use Discord usernames.
## Internal
### Fixed
- Restricted Crabs result mentions to the summoner and resolved board usernames from the socket cache.
# v1.7.4 - 2026-12-20
## General
### Fixed
- Fixed the role check used to render Crabs posts.
## Internal
### Fixed
- Skip inherited thread permissions when checking the Crabs subscription role.
# v1.7.3 - 2026-12-20
## General
### Changed
- Updated Crabs result rendering.
## Internal
### Changed
- Updated Crabs roster persistence, score calculation, and publication recovery.
# v1.7.2 - 2026-12-20
## General
### Fixed
- When you call or name a crab, Sylvan now pings you in each public reply that mentions you, including your `/crab2` result and any new personal best. Each crab appears in manifest order with the portrait for its rank at dispatch. The **View expedition manifest** button is temporarily hidden.
# v1.7.1 - 2026-12-20
## Administration
### Changed
- Administrators can use `/config crabs2` to configure separate gameplay and leaderboard channels.
# v1.7.0 - 2026-12-20
## General
### Changed
- `/crab2` now calls officers from a Navy of 5,000. Open an expedition’s private manifest for 24 hours, or name an unnamed officer during a Service Inspection. AutoMod checks submissions and can time you out or ban you permanently. Use `/crab inspect`, `/crab named`, `/crab history`, and `/crab statistics` for private records. The Expedition Register ranks the top 50 players. The Office and Navy List show the Admiral of the Fleet and the top 50 officers. Read yesterday’s changes of command and promotions in the Admiralty Gazette at noon UTC, with a daily editorial on supreme command and a full supplement for busy days.
## Moderation
### Added
- <@&1522665207225127034> and above can use `/mod crab2 service_number:` to remove a name privately and free the naming slot. Sylvan then updates the boards and current Gazette. A replacement supplement needs Attach Files. Enabled AutoMod Ban and Mute rules apply to submissions with the usual exemptions. If enforcement is unconfirmed, check the member’s status and audit log before acting on a notice in the private tickets channel.
## Internal
### Changed
- Persist Navy service, personal bests, promotions, and tenures in PostgreSQL. Freeze daily proceedings and editorial copy without names. Checkpoint the search for interrupted sends across history pages and prune covered promotions only after verification. Temporary manifests and naming offers expire in Valkey. AutoMod ban records can identify a naming interaction without a message ID.
# v1.6.3 - 2026-12-19
## General
### Added
- If staff temporarily silence you in ModMail, you can still receive replies. ModMail tells you when you can send messages again and lets you know when access returns.
## Moderation
### Added
- <@1431034012239138946> can use `/modmail silence` with a duration and an optional reason sent to the user. Staff can still reply. Use `/modmail unsilence` to restore access early.
### Fixed
- <@&1328097118644338779> and above can review overlapping rules with `/automod list`. On new messages and content edits, Automod now gives Ban priority over Mute, Mute over Delete, and Delete over Note. Even a temporary Ban wins over an earlier Mute. Within the same action, the earliest match wins, with ties going to the lowest rule ID. Note alone takes no action.
# v1.6.2 - 2026-12-19

## General

### Changed

- If you call upon the crabs too soon, `/crab2` now tells you how long you have to wait.

### Fixed

- [Issue #74](<https://github.com/mathematics-discord/sylvan-bot/issues/74>) (Crabs2 countdown) closed
# v1.6.1 - 2026-12-18
## General
### Added
- We (ratgirl) am pleased to confirm that we have secured a contract with a paramilitary NGO (known as CRABS) which conducts covert Discord operations. Members may now use `/crab2` once every 6/7 minutes to request the aid of CRAB agents. We (ratgirl) didn't read the contract so we don't know what they actually _do_. Anyway, the leaderboard recognises the twenty members who have received the most CRABs in a single call. Where two or more members have received the same number of CRABs, we will recount them to two decimal places. We (ratgirl) are grateful to <@233993116418441216> for raising this suggestion and for arranging the CRABS contract. Blame her.
# v1.6.0 - 2026-12-17
## General
### Added
- <@&1570956911912812624> You can now look up English words and phrases with `/dict word:`, powered by Wiktionary. Definitions are visible only to you by default. Set `share:True` to share your discovery with the rest of the channel.
# v1.5.0 - 2026-12-17
## Moderation
### Added
- <@&1522665207225127034> and above can now create polls with `/poll`. Choose between public voting, public voting with optional comments, and anonymous voting, with durations ranging from 12 hours to 5 days. Anyone who can see the poll can vote YEA, NAY, or ABSTAIN and change their vote until the poll closes. Sylvan announces the final results and pings voters unless the poll was anonymous.
# v1.4.11 - 2026-12-15
## Internal
### Changed
- When you look up a ticket by ID or message link, `/ticket show` now displays the same embed and comment attachment as the tickets thread, without Edit or Hide buttons.
# v1.4.10 - 2026-12-14
## General
### Changed
- [Issue #64](<https://github.com/mathematics-discord/sylvan-bot/issues/64>) (Add mod history overview to ticket fill in requests in dms) closed
## Moderation
### Added
- <@&1328097118644338779> and above can now add comments to the current ticket by replying to Sylvan's DM, in the same way as the legacy bot.
- Incomplete ticket DMs now show the member's other visible tickets in an orange box, including expired and reverted actions. Entries show the action, status, and whether a comment is missing, with a link to the ticket message where available.
# v1.4.9 - 2026-12-14
## Internal
### Changed
- I LOVE UNION TYPES
# v1.4.8 - 2026-12-14
## Internal
### Changed
- Remove automatic adoption of legacy ModMail posts. Exclude v1.4.7 unresolved posts from maintenance until a new DM or an explicit status change, and use Unicode escapes for status-tag emoji.
# v1.4.7 - 2026-12-14
## General
### Changed
- Messages and help text now use the name ModMail. The first delivery confirmation tells you that your DM reached the senior moderation team. If you need to make a correction, send another DM: edits and deletions are not relayed.
## Moderation
### Changed
- New DMs mark ModMail cases unread and reopen them when needed. <@&1328097118644338779> can use `/modmail resolve` to schedule a case to close and `/modmail unresolve` to keep it open. Resolved cases stay open for 24 hours by default. Administrators can change the delay with `/config sylvanmail`.
## Internal
### Changed
- Process queued ModMail events in order and share the mailbox lock with commands and maintenance.
# v1.4.6 - 2026-12-13
## General
### Changed
- Messages and help text now use the name ModMail. The first delivery confirmation tells you that your DM reached the senior moderation team. If you need to make a correction, send another DM: edits and deletions are not relayed.
## Moderation
### Changed
- New DMs mark ModMail cases unread and reopen them when needed. <@&1328097118644338779> can use `/modmail resolve` to schedule a case to close and `/modmail unresolve` to keep it open. Resolved cases stay open for 24 hours by default. Administrators can change the delay with `/config sylvanmail`.
# v1.4.5 - 2026-12-09
## Administration
### Changed
- Working Hours now uses the Timeout Members permission for eligibility. Administrators only need to configure the ping role. The eligible-role and exemption settings have been removed.
## Moderation
### Added
- <@&1522665207225127034>, <@&1522665074571870419>, and <@&1328097118644338779> can use `/mod on` to give themselves the <@&268886789983436800> ping role and `/mod off` to remove it. If a change would conflict with your schedule, run `/working-hours enable:False` first. With your schedule off, the role stays as you set it.
# v1.4.4 - 2026-12-08
## Moderation
### Changed
- <@&1522665207225127034> and above with access to deletion logs can now find bulk deletions by affected user ID. Each author is mentioned without being notified.
# v1.4.3 - 2026-12-07
## General
### Added
- Let it be proclaimed: the noble game of Rock, Paper, and Scissors has come to <#488104216678760469>. Issue a challenge with `/rps challenge`, declare your play as honour or cunning dictates, and stake your Elo on the reveal.
# v1.4.2 - 2026-12-06
## General
### Fixed
- Fixed a bug that prevented some images sent to ModMail by DM from reaching the staff thread.
## Moderation
### Added
- <@&1328097118644338779> and above can use `/smod activity view` to see a member’s activity XP and `/smod activity set` to set their score and update their activity roles. Replies are private by default. Set `ephemeral` to `False` to show the score in the channel.
## Internal
### Fixed
- Moderators can reopen their own ticket edit form immediately. Other moderators see who is editing the ticket and when it unlocks, or whether a save is in progress.
# v1.4.1 - 2026-12-01
## Moderation
### Added
- <@&1522665207225127034> and above with access to ModMail can see new tickets in a member’s existing conversation. Sylvan forwards the original ticket message as soon as it is posted in the tickets channel and reopens archived posts that are unlocked.
# v1.4.0 - 2026-11-28
## Moderation
### Changed
- <@&1328097118644338779> and above can use `/automod edit` to change an active rule's punishment. It disables the old rule and creates a replacement with the same pattern and a new ID. The private reply gives both IDs. `/automod disable` replaces `/automod remove` and keeps the rule for ticket review. Use `/automod show id:12` to privately see the full rule for an ID from a ticket or the list. The public list shows active rules only. An edit can change which rule wins when two rules match at the same position.
- <@&1328097118644338779> and above must enter a duration each time they add or edit a Mute or Ban rule. Mutes require a positive duration of up to 28 days. For bans, use a positive duration such as `duration:2 days` or enter `duration:permanent` for a permanent ban.
### Fixed
- By default, only <@&1522665207225127034> and above see `/ticket` in the command picker.
## Internal
### Changed
- Removed Result wrappers from command refusals in role colours, Working Hours, and image-spam configuration. Emoji import retains its diagnostic codes and categories, and message chunking reports invalid chunk sizes directly.
# v1.3.4 - 2026-11-26
## General
### Fixed
- pls just 🦭
# v1.3.3 - 2026-11-26
## General
### Fixed
- 🦭🦭🦭🦭🦭🦭🦭🦭🦭🦭🦭🦭🦭🦭🦭🦭🦭🦭
# v1.3.2 - 2026-11-25

## General

### Changed

- 🦭
# v1.3.1 - 2026-11-22
## Moderation
### Changed
- Member logs now include global display name and account username changes, with old and new values. Member logs use compact entries with bold event labels, UTC dates and times, and account details. Joins and departures show account identity; name changes show the old and new names, including setting or clearing a nickname or display name.
# v1.3.0 - 2026-11-21
## Administration
### Added
- Administrators can use `/config logs setup member-log-channel` to choose a separate channel for joins, departures, and server nickname changes. Member logging can be enabled without configuring edit or delete logging.
## Moderation
### Added
- <@&1522665207225127034> and above, including <@&1522665074571870419> and <@&1328097118644338779>, can see member joins, departures, and server nickname changes in the configured staff channel. Entries include the member's account username, user ID, server nickname, and an absolute timestamp. Nickname changes show the old and new values, including when a nickname is set or cleared.
## Internal
### Changed
- Updated EF Core, PostgreSQL integration, hosting, test, and analyzer packages.
- Aligned C# formatting across the solution and configured Rider and analyzers to omit optional braces, including for single statements that span several lines.
# v1.2.2 - 2026-11-19
## Internal
### Added
- Added seals
# v1.2.1 - 2026-11-15
## Moderation
### Fixed
- <@&1522665207225127034> and above can complete timeout details after a member leaves, so reminders can stop. Ticket records can be created, edited, approved, reverted, or hidden after departure, subject to the usual permissions. Reverting cancels future timeout enforcement and saved role restoration. Staff with Mute Members or Deafen Members can also use Revert Ticket to lift voice restrictions.
- <@&1328097118644338779> and above can hide active voice tickets, lifting the restriction at the same time. They now receive a specific explanation when ticket approval is blocked by missing details, a pending Discord change, a hidden ticket, or an outdated view.
# v1.2.0 - 2026-11-14
## General
### Added
- Members can use Subscribe and Unsubscribe at the bottom of the announcements channel to choose whether they receive announcement notifications.
## Administration
### Added
- Administrators can use `/config announcements channel:` to select the announcements channel. Sylvan creates and manages the 📯 subscription role and keeps the subscription buttons below new messages.
## Moderation
### Added
- <@&1328097118644338779> and above can use `/announce` to send a titled announcement to subscribers. The form supports Discord Markdown and mentions, with a 100-character title and a 3,850-character body; only the 📯 subscription role is notified.
# v1.1.3 - 2026-11-13
## Moderation
### Fixed
- <@&1522665074571870419> and above: When you revert a ban, Sylvan confirms that the user has been unbanned before reporting success.
- <@&1328097118644338779> and above: When you hide a ticket, the reply now tells you whether its restriction was lifted or only an old record was hidden. Hiding an old ticket does not remove a newer timeout or ban.
- <@&1522665207225127034> and above: Reverted tickets now show (REVERTED) instead of (UNAPPROVED) and leave the approval queue automatically. When you revert a timeout, Sylvan confirms that the timeout has been removed before reporting success.
# v1.1.2 - 2026-11-11
## Administration
### Added
- Administrators can set XP weights for individual threads with `/config activity weight`. Thread weights override their channel and category weights; omit the weight to restore inheritance. `/config activity show` includes saved thread weights.
# v1.1.1 - 2026-11-11
## Moderation
### Changed
- <@&1522665207225127034> and above: Tickets should now feel snappier and more responsive.

## Internal
### Changed
- Use scoped ticket operations with shared locks and delivery state. Separate moderator reminders from channel publication, process publication copies independently, and distinguish channel, moderator, and confirmed global cooldowns. Reuse permission resolution, skip unchanged prompt revisions, retain one-attempt reaction cleanup, and refresh dirty review summaries with periodic reconciliation.

# v1.1.0 - 2026-11-11

## General

### Added

- Members earn XP for new messages once activity rewards are configured, with channel and category weights controlling how much each message earns.
  Reaching the lower threshold grants an activity role; reaching the higher threshold replaces it with the higher role. Everyone can use
  `/activity optout` to stop earning XP, erase their progress, and remove their activity roles, or `/activity optin` to start again from zero.

## Administration

### Added

- Administrators can configure activity rewards with `/config activity scores`, set channel or category XP weights from 0 to 100 with
  `/config activity weight`, and limit earnings over any rolling 24 hours with `/config activity max_daily`. Omit a weight to restore inheritance; set
  the daily cap to 0 for unlimited earnings. `/config activity show` displays roles, thresholds, the daily cap, and customised weights in a paginated
  message; `private:true` makes it visible only to you.
# v1.0.5 - 2026-11-10
## Moderation
### Fixed
- Restore Sylvan's availability after the ticket update, including `/ticket show` for <@&1522665207225127034> and above.
## Internal
### Fixed
- Give startup migrations a ten-minute command timeout so large historical ticket backfills can finish. Ordinary application queries retain their existing timeout.
# v1.0.4 - 2026-11-10
## Moderation
### Changed
- For <@&1522665207225127034> and above, `/ticket show` now names its ticket lookup option `ticket_id` and clarifies that it accepts a ticket ID, not a user ID.
- Administrators control new ticket capture and Automod with the same enabled switch. Disabling it pauses normal ticket management and delivery while existing bans, tracked roles, and long timeouts continue to be checked and lifted or renewed. `/ticket repair` can inspect an uncertain publication, adopt an existing Sylvan message, or explicitly retry sending, including while the system is disabled.
- <@&1328097118644338779> and above can edit and approve anyone's tickets; their own actions are accepted automatically through View Audit Log, with no exemption role list. Sylvan's Automod bans and timeouts require approval, including extensions of accepted timeouts. Image-detector bans remain automatically accepted, and notes never require approval. Duration changes by other moderators return tickets to review; comment edits and automatic renewals preserve approval. The review summary stays at the bottom of the tickets channel.
- <@&1522665207225127034> and above receive an Edit DM for every captured human action, even when its details are complete. Failed initial DMs retry without holding up other tickets. Timeout extensions and reductions keep the same active ticket, including timeouts longer than 28 days. Moderators can edit their own notes; editing another moderator's note requires View Audit Log.
- <@&1522665074571870419> and above must lift server voice mutes and deafens manually in Discord. Their tickets remain available for review, but durations are descriptive and no longer trigger automatic removal. Wait for the recorded reversal before hiding a voice ticket.
### Fixed
- <@&1522665207225127034> and above can change the duration of an active timeout even when its imported record is paused or differs from Discord. A successful edit resumes automatic enforcement. Paused tickets now explain how to resume them.
## Internal
### Changed
- Replace ticket strategy dispatch with direct capture and enforcement operations, separate enforcement from publication and DM delivery, and use typed pending operation kinds. Retire completed import flags, ordered publication, and legacy format parsing. Forward migrations preserve ticket records, raw history, existing publication references, prior review acceptance, and pending initial prompts.
- Keep chained-call dots aligned with C# continuation indentation and put object initializer members on separate lines. Apply the readability cleanup to ticket tests.
- Split ticket audit parsing and recording into focused methods on the reader and coordinator, replace compound control-flow conditions with named predicates, initialise observations through required named properties, and use Discord.NET's snowflake timestamp helper.
- Use namespace-scoped DotNext imports to write Optional<T> without qualification in Discord-facing code, retaining the existing optional type and behaviour.
# v1.0.3 - 2026-11-09
## Moderation
### Added
- <@&1328097118644338779> and above can approve an unapproved ticket by reacting with ✅, 👍, or :ratified: to its current ticket-channel entry. Sylvan records the reacting moderator as the approver and clears all reactions once after approval. Later reactions do nothing; reactions on old copies or DM reminders do not approve tickets.
### Changed
- Releases with moderation changes now ping <@&268886789983436800>. Staff-role mentions in release announcements also notify the named roles, once per role for each release.
### Fixed
- <@&1522665207225127034> and above can save ticket comments while leaving the duration unchanged, including when a timeout has changed on Discord. Duration changes remain available in the same editor. Comment edits preserve expiry times and paused expiry. Notes in DMs show only a comment field. Working on one ticket no longer holds up unrelated tickets, and DM reminders retain the latest saved details. SylvanMail's anonymous, signed, and cancel controls avoid unnecessary pauses.
## Internal
### Added
- Record ticket lock wait and hold times with the resource and operation identifiers, plus reaction approval queue delays and processing stages.
### Changed
- Submit independent SylvanMail draft-reaction changes concurrently and use Discord's precise relative rate-limit reset instead of the SDK's timestamp-based estimate. Keep per-reaction timings and log the SDK's estimated lag.
# v1.0.2 - 2026-11-08
## General
### Fixed
- SylvanMail now handles separate conversations concurrently, so a slow reply or reaction in one conversation no longer holds up every other conversation.
## Moderation
### Fixed
- <@&1328097118644338779> and above can read hidden tickets, review the queue, and approve tickets without access to their publication channels. Reviewing tickets avoids repeated access checks, and the approval summary includes pending tickets from other ticket channels.
- <@&1522665207225127034> and above can look up tickets, create notes, correct or revert tickets they are authorised to change, and receive ticket reminders without access to the ticket publication channel. Apps -> List Tickets replies only to you; /ticket show remains public in the channel where it is used.
## Internal
### Added
- Add correlated end-to-end interaction timings and stage timings for ticket processing and SylvanMail, including queue and lock waits, database work, Discord requests, publication, attachment downloads, and reaction rate-limit diagnostics.
# v1.0.1 - 2026-11-08
## Moderation
### Changed
- Make /ticket show and /ticket showhidden responses public, including comment attachments.
- ModMail drafts now offer three reactions: levitate sends anonymously, person_standing sends with your username, and x cancels. Mentioning Sylvan or replying with the reply ping enabled prepares the same draft.
# v1.0.0-rc.9 - 2026-11-08
## Moderation
### Fixed
- Ticket numbers in the approval summary link to their messages again. An imported ticket links to its original legacy post until its Sylvan copy is available.
# v1.0.0-rc.8 - 2026-11-08
## Moderation
### Fixed
- The approval summary now counts the same pending tickets as /ticket review, including archived cases. Each entry shows the ticket number, member, action and responsible moderator.
# v1.0.0-rc.7 - 2026-11-08
## Moderation
### Changed
- New ticket embeds show the user and moderator IDs as plain text. Only bans show the thumbnail GIF. The 250 most recent Mathematics tickets also use this format.
# v1.0.0-rc.6 - 2026-11-08
## Moderation
### Changed
- For the November cutover, the live channel is reserved for new tickets and recent legacy notes or active temporary restrictions issued in the preceding 24 months. Other visible legacy records belong in the archive.
# v1.0.0-rc.5 - 2026-11-08
## Moderation
### Fixed
- Staff notes now use the same embed layout as the other moderation tickets, with the legacy white colour, original timestamp, subject, moderator and comment. Use Apps → Manage Ticket to edit a note.
# v1.0.0-rc.4 - 2026-11-08
## Moderation
### Changed
- For the November ticket cutover, Sylvan posts the remaining imported notes and active temporary restrictions in the live staff channel first, then resumes the archive. Newly issued tickets continue to appear immediately.
### Fixed
- Omit empty code blocks from attachment-only message deletion logs.
# v1.0.0-rc.3 - 2026-11-08
## Moderation
### Changed
- For the November Mathematics cutover, visible legacy notes and restrictions still active with a future expiry were assigned to the live channel. They keep their place after expiry. Other visible records from the old bot were assigned to the archive.

# v1.0.0-rc.2 - 2026-11-08
## Moderation
### Changed
- During the Mathematics cutover, newly issued tickets can reach staff while Sylvan posts the legacy records in number order.

# v1.0.0-rc.1 - 2026-11-08
## Administration
### Added
- Use /config tickets to choose the staff channel, set the DM reminder interval, track role grants and exempt moderators with selected roles from review.
## Moderation
### Added
- Sylvan records bans, kicks, timeouts, voice mutes, voice deafens and configured role grants. Use /ticket note to add a staff note, including for a member who has left. Look up a case by ticket number, user or Sylvan message link.
- Complete a ticket from the Edit button in your DM or use /ticket edit. Newest prompts arrive first. Use /ticket append to add a follow-up while keeping the original comment.
- Open the review queue from the summary at the bottom of the tickets channel or with /ticket review. Senior moderators can approve, edit or skip a ticket. Approval survives later comment and duration edits.
- Use Revert Ticket to lift an active restriction and keep the record visible. Hide Ticket lifts an active restriction before removing the channel post. Restoring the record leaves the sanction lifted.
- Timed restrictions show the full expiry date and time alongside a relative timestamp. Timeout tickets support durations beyond 28 days and preserve the intended end time across rejoins. Direct Discord edits update the ticket.
- Automod ban tickets retain the rule’s original deadline. Editing the ticket changes when Sylvan lifts the ban.
- New SylvanMail staff threads include the member’s visible ticket list. The staff guide covers ticket lookup, corrections, review, reversals and troubleshooting.
# v0.4.0-rc.5 - 2026-11-07
## Administration
### Changed
- Administrators now manage role persistence with /config persistence add, remove and list. The role list is public and uses bullet points, including blocked or deleted roles.
# v0.4.0-rc.4 - 2026-11-06
## Moderation
### Changed
- Bulk deletion logs attach a readable text chat log with UTC message times, channel names and usernames instead of a JSONL file.
# v0.4.0-rc.3 - 2026-11-06
## Moderation
### Fixed
- Automod bans and mutes use the legacy reason text: the matched pattern number followed by a quoted excerpt of the message.
# v0.4.0-rc.2 - 2026-11-06
## Internal
### Fixed
- Validate SylvanMail's authenticated application before connecting and its bot identity after gateway readiness, avoiding a startup failure in Discord.NET's socket REST wrapper.
# v0.4.0-rc.1 - 2026-11-06
## General
### Changed
- Contact staff by messaging the dedicated SylvanMail bot. Main Sylvan no longer relays DMs. Existing cases and staff reply controls are preserved; Discord privacy settings and shared-server eligibility may limit who can contact the new bot.
## Internal
### Changed
- Run SylvanMail's DM connection alongside main Sylvan with a separately provisioned token and verified bot ID. Preserve protected deployment environment-file ownership and permissions when updating the image.
# v0.4.0-alpha.2 - 2026-11-03
## Moderation
### Added
- Senior Moderators: automod Ban rules now ban users whose messages match a rule. Set a duration for a temporary ban or leave it blank for a permanent ban.
### Changed
- Senior Moderators: show automod rules in a public paginated list with up to 20 entries per page and spoilered patterns. Administrators: split automod configuration into set, exempt and show; choose an action from the selector or omit it to enable or disable all four actions together.
## Internal
### Changed
- Deploy committed release batches automatically on master; prepare releases locally instead of batching changes in CD.
# v0.4.0-alpha.1 - 2026-11-02
## Administration
### Fixed
- Allow valid Working Hours ping, eligible and exempt role changes to save successfully.
## Moderation
### Added
- Add configurable word and regex automod rules, message deletion and timeouts, with role exemptions. Viewing and managing rules requires View Audit Log; administrators manage role exemptions and can enable or disable each action separately without losing rules.
## Internal
### Changed
- Use CsCheck properties for Working Hours interval membership and equivalent fractional times, replacing repetitive fixed-offset examples.
- Support numbered alpha, beta and release-candidate versions with optional build metadata in the deployment workflow, and colour release announcements by release channel.
# v0.3.0 - 2026-10-29
## Administration
### Added
- Add senior moderator commands to persist safe roles across member departures and rejoins.
# v0.2.1 - 2026-10-28
## Moderation
### Fixed
- Respect Discord reaction rate limits so pending SylvanMail replies show both 📤 to send and ❌ to cancel, and successful delivery leaves ✅ on the original forum message after clearing its reactions.
# v0.2.0 - 2026-10-28
## General
### Added
- You can now DM @Sylvan to contact the moderators as an alternative to @ModMail. SylvanMail is out of beta and will replace @ModMail as the sole way to send a private message to the moderation team.
## Moderation
### Changed
- SylvanMail is out of beta. Authors can cancel pending replies with ❌ and edit them to prepare them again. Successful delivery clears all reactions and leaves a single ✅. Explicit mentions remain anonymous; replies with the reply ping enabled include the author's username.
# v0.1.19 - 2026-10-28
## Moderation
### Added
- Request a ticket summary after the opening message and attachments in each new SylvanMail post. Lookup failures do not affect mail delivery.
# v0.1.18 - 2026-10-28
## General
### Removed
- Remove /emoji usage and automatic emoji usage tracking. The database migration drops EmojiUsageCounts and permanently deletes the stored counts.
## Administration
### Changed
- Move logging, Working Hours, role-colour and image-spam settings under /config. All configuration commands now require Administrator permission. Logging setup is available at /config logs setup; personal /working-hours and /colour commands are unchanged.
### Removed
- Remove the Quorum commands and their saved configuration. The database migration deletes Quorum settings and voter-role mappings; back up the database before upgrading if these records are needed.
## Internal
### Changed
- Replace ErrorOr and the custom Option type with DotNext results and optional values, preserving descriptive failures and explicit-null message edits.
# v0.1.17 - 2026-10-28
## Moderation
### Added
- Retain eligible message snapshots for 24 hours across bot restarts so edit and deletion logs can preserve recent evidence after deployments.
# v0.1.16 - 2026-10-27
## Administration
### Added
- Add administrator-only `/config rolereact` with `add` and `remove` actions for configuring message reaction roles. Members gain the selected role when reacting and lose it when unreacting. Removing a mapping keeps existing roles. Roles with staff or moderation permissions, including channel overrides, are rejected.
# v0.1.15 - 2026-10-27
## Internal
### Fixed
- Remove redundant permission preflights from outgoing SylvanMail replies. Trust Discord to enforce forum access while preserving mapped-case validation, author-only confirmation and duplicate-send protection. Stop reopening threads for outgoing DMs and surface unexpected draft failures in logs.
# v0.1.14 - 2026-10-27
## Internal
### Changed
- Require author confirmation for SylvanMail reply drafts, re-read edited content at confirmation, support anonymous and signed replies, and separate thread write permissions from the ping role. Replace routine thread receipts with success reactions and delivery errors, retain DM outcome notices, format inbound member mentions, and derive three-hour gap pings from DM history.
### Fixed
- Create a new SylvanMail case for incoming DMs when the mapped forum post is deleted, inaccessible or outside the configured forum, retaining historical mappings.
- Include recovery instructions with every SylvanMail DM error: correct rejected content, retry a busy service later, or contact user 203864799870844928 directly by DM or another staff member. Ask staff to reconcile partial and uncertain deliveries before resending.
# v0.1.13 - 2026-10-27
## Internal
### Fixed
- Allow SylvanMail forums to grant View Channel access to additional non-administrator roles.
# v0.1.12 - 2026-10-27
## Internal
### Changed
- SylvanMail is now available as an untested beta for private Senior Moderator correspondence. Bugs, incomplete delivery and lost messages are possible; live Discord behaviour has not been verified.
# v0.1.11 - 2026-10-26
## General
### Changed
- Move colour selection to /colour set and make configured colour mappings available to everyone through /colour list, replacing /colour-admin list.
# v0.1.10 - 2026-10-26
## Internal
### Changed
- Add five-minute message-cache occupancy samples and write general file logs as JSONL with rendered messages and structured context. Retain 'human-readable' console output.
# v0.1.9 - 2026-10-26
## Moderation
### Added
- Attribute bulk deletions using matching audit-log entries, including ban-related deletions when identifiable.
### Changed
- Replace bulk deletion summaries and media attachments with JSONL exports containing cached message authors, channels, and full content.
### Fixed
- Skip deletion logs for messages missing from the cache (this preserves legacy bot behaviour).
# v0.1.8 - 2026-10-25
## Moderation
### Added
- Add /working-hours for recurring daily availability and administrator-only /working-conditions for persisted per-guild settings. Global disable restores ordinary staff ping-role defaults while exempt staff retain manual control; saved schedules resume when re-enabled. Changing the ping role requires disabling first and leaves old role assignments unchanged. Time input uses the documented [RFC 3339 time-only profile](https://www.rfc-editor.org/rfc/rfc3339.html#section-5.6), with fixed offsets or named zones from the [IANA Time Zone Database](https://www.iana.org/time-zones).
# v0.1.7 - 2026-10-25
## Internal
### Removed
- Remove Bridge, including its WebSocket API and /bridge commands. Remove the stored Bridge channel configuration and the requirement for a dedicated Bridge credential.
# v0.1.6 - 2026-10-23
## Internal
### Added
- Add Bridge, an authenticated WebSocket API for explicitly bot-mentioned messages in configured channels, with scoped typing and replies. Manage channels using /bridge add, /bridge remove, and /bridge list. Set a dedicated BRIDGE__CREDENTIAL before starting the bot. Discord intents and automatic member downloading can now be configured for deployments without privileged intents.
### Changed
- Downversion SDK from net11.0-(preview) to net10.0
# v0.1.5 - 2026-10-21
## General
### Fixed
- Failed commands now complete pending responses where possible, explain expected failures, and show a generic message for unexpected errors.
## Moderation
### Fixed
- Concurrent quorum voter-role edits now preserve other roles and proportion changes.
- Quorum commands now acknowledge requests before database queries and member lookups, reducing interaction timeouts during slow operations.
## Internal
### Changed
- Simplified quorum commands, configuration and member counting using Discord.NET member access.
- Moved shared persistence models, the database context, and quorum logic into a separate application project, keeping Discord integration in the bot project.
- Mapped existing quorum tables in EF Core and replaced the Dapper configuration store.
- Replaced Meziantou.Analyzer with StyleCop, updated Roslynator and standardised C# formatting across the codebase.
# v0.1.4 - 2026-10-16
## Moderation
### Changed
- Edit and deletion logs can only show message history the bot still remembers; restarts or older messages may leave it unavailable. Deleted-message attachments are included only when they can still be retrieved.
### Fixed
- Fixed failures when displaying long exclusion lists or large bulk-deletion summaries.
- Fixed moderation logging holding up other bot activity.
### Removed
- Removed the retention-period option from `/logging config`.
## Internal
### Changed
- Consolidated bot and test projects and organised code by feature.
# v0.1.3 - 2026-10-15
## General
### Removed
- Removed the `/meta` and associated proposals commands due to lack of usage.
## Moderation
### Fixed
- Use cached Discord text in single-delete logs.
- Use cached Discord text in bulk-delete logs.
- Preserve empty and whitespace-only message text.
- Refresh edit evidence before log delivery.
- Send deletion logs only once.
- Unsubscribe the registered message handler.
- Capture text and attachment metadata before downloads.
- Preserve text evidence when metadata writes fail.
- Prevent delayed creates from overwriting edit evidence.
- Ignore stale attachment downloads.
- Preserve text when the attachment cache is full.
- Reuse downloaded attachments across text edits.
# v0.1.2 - 2026-10-11
## General
### Added
- WE .NET 11 NOW. UNION TYPE `Option<T>` IS NOW MANDATORY.
### Removed
- Removed Grafana, Loki, and OpenTelemetry. This was... not being used.
# v0.1.1 - 2026-10-11

## General

### Changed

- `/colour` replaces `/colour swap` and `/colour remove`. Pick a colour to apply it, or choose Reset to clear it. Available colours depend on your server roles. If you lose access to your current colour, it’s removed automatically.

## Administration

### Changed

- `/colour-admin upsert` replaces `/colour-admin add` for creating grants from source roles to colour roles. Use the `id` shown by `/colour-admin list` to update or delete a grant. A source role can grant several colours, several sources can grant the same colour, and `@everyone` can be a source.

## Moderation

### Changed

- The `/yoink` command now accepts a single custom server emoji anywhere in the selected message, including among surrounding text, and rejects messages with multiple custom emojis

# v0.1.0 - 2026-10-11
