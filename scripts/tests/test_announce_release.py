import importlib.util
import io
import json
from pathlib import Path
import unittest
from unittest.mock import patch
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))


SPEC = importlib.util.spec_from_file_location(
    "announce_release", Path(__file__).resolve().parents[1] / "announce-release.py")
announce = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(announce)
NOTES_URL = "https://github.com/ratgirl-laboratories/sylvan-bot/blob/" + "a" * 40 + "/.changes/v1.2.3.md"


def texts(messages):
    return [child["content"] for message in messages
            for child in message["components"][0]["components"] if child["type"] == 10]


class ReleaseAnnouncementTests(unittest.TestCase):
    def test_successful_master_deployment_announces_selected_batch(self):
        for event in ("push", "workflow_dispatch"):
            with self.subTest(event=event):
                self.check_announcement(event)

    def check_announcement(self, event):
        env = {"GITHUB_EVENT_NAME": event, "GITHUB_REF": "refs/heads/master",
               "DEPLOY_RESULT": "success", "RELEASE_BEFORE": "a" * 40,
               "RELEASE_AFTER": "b" * 40, "DISCORD_RELEASE_WEBHOOK_URL": "https://example.invalid"}
        notes = "# v1.2.3\n## General\n### Changed\n- Visible change.\n"
        with patch.dict(announce.os.environ, env, clear=True), \
                patch.object(announce, "release_from_commits", return_value=(("1.2.3", notes), "")) as release, \
                patch.object(announce, "post") as post:
            announce.main()
        release.assert_called_once_with("a" * 40, "b" * 40)
        post.assert_called_once()

    def test_missing_webhook_fails_the_announcement_job(self):
        env = {"GITHUB_EVENT_NAME": "workflow_dispatch", "GITHUB_REF": "refs/heads/master",
               "DEPLOY_RESULT": "success"}
        with patch.dict(announce.os.environ, env, clear=True), \
                patch.object(announce, "release_from_commits", return_value=(("1.2.3", "notes"), "")), \
                self.assertRaisesRegex(RuntimeError, "DISCORD_RELEASE_WEBHOOK_URL"):
            announce.main()

    def test_other_events_nonmaster_and_failed_deployments_do_not_announce(self):
        for event, ref, result in [("pull_request", "refs/heads/master", "success"),
                                   ("workflow_dispatch", "refs/heads/master", "failure"),
                                   ("workflow_dispatch", "refs/heads/staging", "success"),
                                   ("push", "refs/heads/feature/test", "success"),
                                   ("push", "refs/heads/master", "failure")]:
            with self.subTest(event=event, ref=ref, result=result), \
                    patch.dict(announce.os.environ, {"GITHUB_EVENT_NAME": event,
                               "GITHUB_REF": ref, "DEPLOY_RESULT": result}, clear=True), \
                    patch.object(announce, "post") as post:
                announce.main()
                post.assert_not_called()

    def test_release_channel_colours_every_announcement_container(self):
        for suffix, colour in [("-alpha.1", 0x9B59B6), ("-beta.2", 0xF0B232),
                               ("-rc.10", 0x5865F2), ("", 0x57F287),
                               ("-alpha.1+build-ABC.001", 0x9B59B6),
                               ("-beta.2+build-ABC.001", 0xF0B232),
                               ("-rc.10+build-ABC.001", 0x5865F2),
                               ("+build-ABC.001", 0x57F287)]:
            for entry_count in [1, 60]:
                with self.subTest(suffix=suffix, entry_count=entry_count):
                    version = f"1.2.3{suffix}"
                    notes = (f"# v{version}\n## General\n### Changed\n"
                             + "".join(f"- Change {number}: " + "x" * 200 + "\n"
                                       for number in range(entry_count)))
                    messages = announce.build_messages(version, notes, NOTES_URL)

                    if entry_count == 1:
                        self.assertEqual(len(messages), 1)
                    else:
                        self.assertGreater(len(messages), 1)
                    for message in messages:
                        self.assertEqual(message["components"][0]["accent_color"], colour)

    def test_mixed_release_keeps_public_entries_and_links_to_internal_details(self):
        notes = """# v1.2.3
## General
### Added
- A visible feature.
## Internal
### Changed
- Private implementation detail.
## Moderation
### Fixed
- A visible fix.
"""
        messages = announce.build_messages("1.2.3", notes, NOTES_URL)
        output = "\n".join(texts(messages))

        self.assertIn("- A visible feature.", output)
        self.assertIn("- A visible fix.", output)
        self.assertNotIn("Private implementation detail", output)
        self.assertNotIn("## Internal", output)
        self.assertEqual(texts(messages)[-1],
                         f"-# Internal changes are listed in the [full release notes]({NOTES_URL}).")

    def test_internal_only_release_announces_maintenance(self):
        notes = "# v1.2.3\n## Internal\n### Changed\n- Move some classes.\n"

        messages = announce.build_messages("1.2.3", notes, NOTES_URL)
        output = "\n".join(texts(messages))

        self.assertEqual(len(messages), 1)
        self.assertIn("Maintenance release; no user-facing changes.", output)
        self.assertIn(NOTES_URL, output)
        self.assertNotIn("Move some classes", output)

    def test_public_only_release_preserves_existing_message(self):
        notes = "# v1.2.3\n## Moderation\n### Fixed\n- A visible fix.\n"

        messages = announce.build_messages("1.2.3", notes, NOTES_URL)

        self.assertEqual(messages, [announce.container_message(
            "1.2.3", ["## Moderation\n### Fixed\n- A visible fix."])])

    def test_explicit_mentions_never_ping_in_any_webhook_payload(self):
        entry = "- <@&1328097118644338779> <@123> @everyone @here " + "x" * 200 + "\n"
        notes = "# v1.2.3\n## Moderation\n### Fixed\n" + entry * 30
        messages = announce.build_messages("1.2.3", notes, NOTES_URL)
        self.assertGreater(len(messages), 1)

        def receipt(request, timeout):
            response = io.BytesIO(b'{"id": "123"}')
            response.status = 200
            return response

        with patch.object(announce, "urlopen", side_effect=receipt) as send:
            announce.post("https://example.invalid", messages)
        self.assertEqual(send.call_count, len(messages))
        for call in send.call_args_list:
            payload = json.loads(call.args[0].data)
            self.assertEqual(payload["allowed_mentions"], {"parse": []})

    def test_large_release_keeps_footer_once_at_end_within_discord_limits(self):
        notes = ("# v1.2.3\n## Moderation\n### Fixed\n"
                 + "".join(f"- Fix {number}: " + "🐀" * 140 + "\n" for number in range(60))
                 + "## Internal\n### Changed\n- Hidden detail.\n")

        messages = announce.build_messages("1.2.3", notes, NOTES_URL)
        output = "\n".join(texts(messages))

        self.assertGreater(len(messages), 1)
        self.assertEqual(output.count(NOTES_URL), 1)
        self.assertIn(NOTES_URL, texts(messages)[-1])
        self.assertNotIn("Hidden detail", output)
        for number in range(60):
            self.assertEqual(output.count(f"- Fix {number}:"), 1)
        for message in messages:
            self.assertLessEqual(sum(announce.length(text) for text in texts([message])), 4000)
            self.assertLessEqual(1 + len(message["components"][0]["components"]), 40)
            self.assertEqual(message["allowed_mentions"], {"parse": []})

    def test_footer_can_move_to_next_message_without_overflow(self):
        header = "# v1.2.3\n## Moderation\n### Fixed\n- "
        entry = "x" * (4000 - announce.length(header.rstrip("\n")))
        notes = header + entry + "\n## Internal\n### Changed\n- Hidden detail.\n"

        messages = announce.build_messages("1.2.3", notes, NOTES_URL)

        self.assertGreater(len(messages), 1)
        self.assertIn(NOTES_URL, texts(messages)[-1])
        for message in messages:
            self.assertLessEqual(sum(announce.length(text) for text in texts([message])), 4000)


if __name__ == "__main__":
    unittest.main()
