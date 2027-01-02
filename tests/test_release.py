"""使用本地 Git 远端和模拟的 GitHub 响应验证发布流程。"""

import hashlib
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import call, patch

from tools import release


class ReleaseTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        root = Path(temp.name) / "work tree"
        remote = Path(temp.name) / "remote.git"
        root.mkdir()
        self.patch(release, "ROOT", root)
        self.patch(sys, "argv", ["release.bat"])
        self.patch(release, "github_token", return_value="test")
        self.api = self.patch(release.GitHub, "request")
        self.build = self.patch(release, "build", return_value=b"exe")
        self.patch(release, "repository", return_value="example/yuc")
        release.git("init", "-q", "-b", "main")
        release.git("init", "-q", "--bare", str(remote))
        release.git("remote", "add", "origin", str(remote))
        release.git("config", "user.name", "Test")
        release.git("config", "user.email", "test@example.com")
        release.git("config", "commit.gpgsign", "false")
        release.git("commit", "-q", "--allow-empty", "-m", "first")
        self.head = release.git("rev-parse", "HEAD")
        self.draft = dict(id=7, tag_name="1.0", draft=True, assets=[], body=f"<!-- yuc-release:{self.head} -->")
        self.asset = dict(name="yuc.exe", state="uploaded", size=3,
                          digest="sha256:" + hashlib.sha256(b"exe").hexdigest())

    def patch(self, obj, field, *args, **kwargs):
        change = patch.object(obj, field, *args, **kwargs)
        self.addCleanup(change.stop)
        return change.start()

    def test_release_and_repeat(self):
        published = dict(self.draft, draft=False, assets=[self.asset], html_url="https://example.com/1.0")
        self.api.side_effect = [[], [], self.draft, self.asset, published, [published]]
        release.main()
        refs = release.git("ls-remote", "--refs", "origin").splitlines()
        self.assertEqual(refs, [f"{self.head}\trefs/heads/main", f"{self.head}\trefs/tags/1.0"])
        create = self.api.call_args_list[2].kwargs
        self.assertTrue(create["draft"])
        self.assertEqual(create["target_commitish"], self.head)
        self.assertEqual(create["tag_name"], "1.0")
        self.assertEqual(self.api.call_args_list[3:], [
            call("/7/assets?name=yuc.exe", "POST", data=b"exe"),
            call("/7", "PATCH", body="", draft=False, make_latest="true"),
        ])
        release.main()
        self.build.assert_called_once_with("1.0")

    def test_retry_after_bad_digest(self):
        bad = dict(self.asset, digest="sha256:wrong", id=8)
        self.api.side_effect = [[], [], self.draft, bad]
        with self.assertRaisesRegex(RuntimeError, "校验失败"):
            release.main()
        self.assertNotIn("PATCH", [item.args[-1] for item in self.api.call_args_list])
        retry = dict(self.draft, assets=[bad])
        self.api.side_effect = [[retry], [retry], None, self.asset,
                                dict(self.draft, draft=False, html_url="https://example.com/1.0")]
        release.main()
        self.api.assert_any_call("/assets/8", "DELETE")
        self.assertEqual(self.api.call_args_list.count(call("/7/assets?name=yuc.exe", "POST", data=b"exe")), 2)

    def test_resume_reuses_verified_exe(self):
        retry = dict(self.draft, assets=[self.asset])
        self.api.side_effect = [[retry], [retry], dict(retry, draft=False, html_url="https://example.com/1.0")]
        release.main()
        self.assertEqual(self.api.call_args_list[2:], [call("/7", "PATCH", body="", draft=False, make_latest="true")])

    def test_version_and_preview(self):
        release.git("tag", "-a", "1.9", "-m", "version")
        release.git("push", "-q", "origin", "refs/tags/1.9")
        self.assertEqual(release.version_for("origin", self.head), ("1.9", True, None))
        release.git("commit", "-q", "--allow-empty", "-m", "feat(view): next")
        head = release.git("rev-parse", "HEAD")
        self.assertEqual(release.version_for("origin", head), ("2.0", False, self.head))
        notes = release.release_notes("example/yuc", head, self.head)
        self.assertEqual(notes, "## 本版更新\n\n- next\n\n"
                         f"[全部变更](https://github.com/example/yuc/compare/{self.head}...{head})\n")
        sys.argv.append("--preview")
        release.main()
        self.build.assert_not_called()
        self.api.assert_not_called()
        self.assertNotIn("2.0", release.git("ls-remote", "--tags", "origin"))

    def test_other_draft_is_untouched(self):
        self.api.return_value = [dict(self.draft, body="manual draft")]
        with self.assertRaisesRegex(RuntimeError, "其他来源"):
            release.main()
        self.build.assert_not_called()
        self.api.assert_called_once()
        self.assertEqual(release.git("ls-remote", "origin"), "")

    def test_build_failure_and_workspace_changes_stop_push(self):
        self.api.return_value = []
        self.build.side_effect = subprocess.CalledProcessError(1, "publish-aot.bat")
        with self.assertRaises(subprocess.CalledProcessError):
            release.main()
        self.build.side_effect = lambda version: (release.ROOT / "new.cs").touch()
        with self.assertRaisesRegex(RuntimeError, "先提交"):
            release.main()
        self.assertEqual(release.git("ls-remote", "origin"), "")

    def test_local_only(self):
        sys.argv.append("--local-only")
        release.main()
        self.build.assert_called_once()
        self.api.assert_not_called()
