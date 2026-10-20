#!/usr/bin/env python3
"""Exercise deployment control flow with fake Docker/curl commands, without a daemon."""

import json
import os
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parent.parent
image = "ghcr.io/example/library-lens@sha256:" + "a" * 64
with tempfile.TemporaryDirectory(prefix="library-lens-deployment-") as temporary:
    directory = Path(temporary)
    log = directory / "commands"
    docker = directory / "docker"
    docker.write_text('''#!/usr/bin/env python3
import json,os,sys
with open(os.environ["DEPLOY_TEST_LOG"], "a") as stream:
    stream.write(json.dumps({"args": sys.argv[1:], "image": os.environ["LIBRARY_IMAGE"],
        "volume": os.environ["LIBRARY_DATA_VOLUME"], "project": os.environ["LIBRARY_DEPLOY_PROJECT"],
        "port": os.environ["LIBRARY_PORT"], "retention": os.environ["LIBRARY_SYNC_HISTORY_RETENTION_DAYS"],
        "applicationUrl": os.environ["LIBRARY_APPLICATION_URL"]}) + "\\n")
if sys.argv[1:3] == ["image", "inspect"]:
    print(json.dumps([os.environ["DEPLOY_TEST_CHANNEL_IMAGE"]]))
''')
    curl = directory / "curl"
    curl.write_text('''#!/usr/bin/env python3
import json,os
print(json.dumps({"status": "healthy", "version": os.environ["DEPLOY_TEST_HEALTH_VERSION"]}))
''')
    docker.chmod(0o700)
    curl.chmod(0o700)
    base = dict(os.environ, PATH=str(directory) + os.pathsep + os.environ["PATH"],
                DEPLOY_TEST_LOG=str(log), LIBRARY_IMAGE=image, EXPECTED_VERSION="0.2.1",
                DEPLOY_ENVIRONMENT="production", LIBRARY_DATA_VOLUME="existing-private-data",
                LIBRARY_DEPLOY_PROJECT="", LIBRARY_PORT="", LIBRARY_SECURE_COOKIES="false", LIBRARY_SYNC_HISTORY_RETENTION_DAYS="", LIBRARY_APPLICATION_URL="",
                DEPLOY_TEST_CHANNEL_IMAGE=image, DEPLOY_TEST_HEALTH_VERSION="0.2.1")

    def execute(overrides=None, expected=0):
        log.write_text("")
        result = subprocess.run(["bash", "scripts/deploy-container.sh"], cwd=ROOT, env=base | (overrides or {}),
                                capture_output=True, text=True, timeout=10)
        assert result.returncode == expected, (result.returncode, result.stdout, result.stderr)
        return [json.loads(row) for row in log.read_text().splitlines()], result.stdout

    commands, _ = execute()
    updates = [call for call in commands if "up" in call["args"]]
    assert len(updates) == 1 and updates[0]["image"] == image
    assert updates[0]["volume"] == "existing-private-data"
    assert updates[0]["project"] == "library-lens" and updates[0]["port"] == "8080"
    assert updates[0]["retention"] == "30"
    assert updates[0]["applicationUrl"] == ""
    assert "--no-build" in updates[0]["args"] and "--wait" in updates[0]["args"]

    commands, output = execute({"DEPLOY_TEST_CHANNEL_IMAGE": "ghcr.io/example/library-lens@sha256:" + "b" * 64})
    assert "superseded" in output and not any("compose" in call["args"] for call in commands)

    commands, _ = execute({"DEPLOY_ENVIRONMENT": "beta", "EXPECTED_VERSION": "0.3.0-beta.1",
                            "DEPLOY_TEST_HEALTH_VERSION": "0.3.0-beta.1", "LIBRARY_DATA_VOLUME": ""})
    update = next(call for call in commands if "up" in call["args"])
    assert update["project"] == "library-lens-beta" and update["port"] == "8081"
    assert update["volume"] == "library-lens-beta_library-data"
    assert commands[0]["args"] == ["pull", "ghcr.io/example/library-lens:beta"]
    commands, _ = execute({"LIBRARY_SYNC_HISTORY_RETENTION_DAYS": "14"})
    assert all(command["retention"] == "14" for command in commands)
    commands, _ = execute({"LIBRARY_APPLICATION_URL": "https://library.example.test"})
    assert all(command["applicationUrl"] == "https://library.example.test" for command in commands)
    for value in ("0", "-1", "3651", "invalid", "999999999999999999999999"):
        commands, _ = execute({"LIBRARY_SYNC_HISTORY_RETENTION_DAYS": value}, expected=1)
        assert not commands

    commands, _ = execute({"LIBRARY_IMAGE": "ghcr.io/example/library-lens:latest"}, expected=1)
    assert not commands
    commands, _ = execute({"LIBRARY_PORT": "99999"}, expected=1)
    assert not commands
    execute({"DEPLOY_TEST_HEALTH_VERSION": "0.1.0"}, expected=1)

print("Deployment digest, superseded-job, existing-volume, beta-isolation and health safeguards passed.")
