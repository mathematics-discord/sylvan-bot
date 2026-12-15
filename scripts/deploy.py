"""Run from the workflow revision. Read the deployment template as Git data."""
import difflib
import base64
import hashlib
import html
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile


def ssh(request):
    env = os.environ
    os.umask(0o077)
    with tempfile.TemporaryDirectory() as directory:
        key = Path(directory, "key")
        hosts = Path(directory, "known_hosts")
        key.write_text(env.pop("DEPLOY_SSH_PRIVATE_KEY") + "\n")
        hosts.write_text(env.pop("VPS_SSH_KNOWN_HOSTS") + "\n")
        return subprocess.check_output([
            "ssh", "-T", "-F", "/dev/null", "-i", str(key), "-p", env["VPS_PORT"] or "22",
            "-oBatchMode=yes", "-oIdentitiesOnly=yes", "-oStrictHostKeyChecking=yes",
            "-oUserKnownHostsFile=" + str(hosts), "-oConnectTimeout=15",
            env["DEPLOY_USER"] + "@" + env["VPS_HOST"]
        ], input=request)


def git(*args):
    return subprocess.check_output(["git", *args])


def public_hash(digest):
    # A numeric SSH port can match substrings of hex job outputs. Encode
    # only the public Git template checksums, never deployment credentials.
    return base64.b64encode(digest.encode("ascii")).decode("ascii")


def plan(target, sha, path, candidate, digest):
    response = ssh(b"check\n").decode().strip()
    match = re.fullmatch(rf"ok {target} ([a-f0-9]{{64}}) ([a-f0-9]{{40}})", response)
    if not match:
        sys.exit("Unexpected account or check response")
    baseline, blob = match.groups()
    changed = baseline != digest
    with open(os.environ["GITHUB_STEP_SUMMARY"], "a") as summary:
        print(f"### {target} · `{sha}`\n\nInstalled `{baseline}`\n\nCandidate `{digest}`", file=summary)
        if changed:
            # Only render a baseline available in Git, never arbitrary host files.
            old = git("cat-file", "blob", blob)
            if hashlib.sha256(old).hexdigest() != baseline:
                sys.exit("Unknown installed baseline. Inspect drift on the host.")
            diff = difflib.unified_diff(old.decode().splitlines(True), candidate.decode().splitlines(True),
                                        "installed", path)
            print(f"\nReview workflow and scripts at `{os.environ['GITHUB_SHA']}` before approval.",
                  "<pre>" + html.escape("".join(diff)) + "</pre>", sep="\n\n", file=summary)
        else:
            print("\nTemplate unchanged.", file=summary)
    with open(os.environ["GITHUB_OUTPUT"], "a") as output:
        print(f"changed={str(changed).lower()}", file=output)
        print("baseline=" + public_hash(baseline), file=output)
        print("digest=" + public_hash(digest), file=output)


def main(action):
    target = os.environ["TARGET"]
    sha = os.environ["SOURCE_SHA"]
    if target not in ("production", "staging") or not re.fullmatch("[a-f0-9]{40}", sha):
        sys.exit("Invalid deployment target")
    path = f"docker-compose.{target}.yml"
    candidate = git("show", f"{sha}:{path}")
    digest = hashlib.sha256(candidate).hexdigest()
    if action == "plan":
        return plan(target, sha, path, candidate, digest)
    if public_hash(digest) != os.environ["DIGEST"]:
        sys.exit("Candidate changed")
    if action == "apply":
        baseline = base64.b64decode(os.environ["BASELINE"], validate=True).decode("ascii")
        request = f"apply {target} {sha} {baseline} {digest}\n".encode() + candidate
    elif action == "verify":
        if not ssh(b"check\n").startswith(f"ok {target} {digest} ".encode()):
            sys.exit("Installed template differs")
        return
    elif action == "image":
        request = f"image {sha} {digest}\n".encode()
    else:
        sys.exit("Unknown action")
    if ssh(request) != f"ok {target} {sha} {digest}\n".encode():
        sys.exit("Unexpected deployment acknowledgement")
    print(f"{action} succeeded for {target} at {sha} with template {digest}")


if __name__ == "__main__":
    try:
        main(sys.argv[1])
    except subprocess.CalledProcessError as error:
        sys.exit(f"{error.cmd[0]} failed with status {error.returncode}")
