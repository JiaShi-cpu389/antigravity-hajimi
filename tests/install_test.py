"""Offline installer checks with a synthetic binary and a private config directory."""

from contextlib import redirect_stdout
import importlib.util
import io
import json
import os
from pathlib import Path
import shutil
import sys
import tempfile
import unittest
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("installer", ROOT / "scripts/install.py")
installer = importlib.util.module_from_spec(spec)
with patch.object(sys, "dont_write_bytecode", True):
    spec.loader.exec_module(installer)


def fake_binary(folder, version, rid):
    for item in ("Hajimi", "assets/hajimi.png", "assets/gemini.png", "assets/quotes.json", "libtest.so"):
        path = folder / item
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(version)
    target = {"runtimeTarget": {"name": ".NETCoreApp,Version=v10.0/" + rid}}
    (folder / "Hajimi.deps.json").write_text(json.dumps(target), encoding="utf-8")


class InstallTests(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory(prefix="Hajimi 安装 [] ")
        self.addCleanup(work.cleanup)
        self.config = Path(work.name) / "config dir"
        self.config.mkdir()
        self.settings = self.config / "config.json"
        self.live = self.config / "plugins" / installer.NAME
        self.source = Path(work.name) / "source dir"
        for name in (".platform", "plugin.json", "hooks.json", "LICENSE", "NOTICE", installer.SIDECAR):
            dest = self.source / name
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(ROOT / name, dest)
        shutil.copytree(ROOT / "skills", self.source / "skills")
        self.system = (self.source / ".platform").read_text(encoding="utf-8-sig").strip()
        self.rid = "linux-x64" if self.system == "linux" else "osx-arm64"
        override = patch.object(installer, "ROOT", self.source)
        override.start()
        self.addCleanup(override.stop)
        fake_binary(self.source / "bin", b"initial", self.rid)

    def change(self, installing=True):
        with redirect_stdout(io.StringIO()):
            installer.change(self.config, installing, self.system, self.rid)

    def test_package_reinstall_and_remove(self):
        self.settings.write_bytes(b'{"plugins":{"other":{"enabled":false}},"keep":42}')
        self.change()
        original = self.settings.read_bytes()
        config = json.loads(original)
        self.assertTrue(config["plugins"][installer.NAME]["enabled"])
        self.assertTrue(config["sidecars"][installer.NAME + "/hajimi"]["enabled"])
        self.assertEqual((self.live / "hooks.json").read_bytes(), (ROOT / "hooks.json").read_bytes())
        self.assertEqual((self.live / "bin/libtest.so").read_bytes(), b"initial")
        fake_binary(self.source / "bin", b"update", self.rid)
        self.change()
        self.assertEqual(self.settings.read_bytes(), original)
        self.assertEqual((self.live / "bin/Hajimi").read_bytes(), b"update")
        self.change(False)
        self.change(False)
        self.assertFalse(self.live.exists())
        config = json.loads(self.settings.read_bytes())
        self.assertEqual(config["plugins"], {"other": {"enabled": False}})
        self.assertNotIn(installer.NAME + "/hajimi", config["sidecars"])
        self.assertEqual(config["keep"], 42)

    def test_rollback_on_config_failure(self):
        self.change()
        fake_binary(self.source / "bin", b"update", self.rid)
        for installing in (True, False):
            self.settings.write_bytes(b'{}' if installing else b'{"plugins":{"antigravity-hajimi":{"enabled":true}}}')
            before = self.settings.read_bytes()
            with patch.object(os, "replace", side_effect=PermissionError("locked")):
                with self.assertRaises(PermissionError):
                    self.change(installing)
            self.assertEqual(self.settings.read_bytes(), before)
            self.assertEqual((self.live / "bin/Hajimi").read_bytes(), b"initial")
            self.assertEqual(list(self.config.rglob(".hajimi-*")), [self.live / installer.MARKER])

    def test_invalid_package_and_unmanaged_directory(self):
        (self.source / "bin/assets/quotes.json").unlink()
        with self.assertRaises(ValueError):
            self.change()
        self.assertFalse(self.live.exists())
        self.assertFalse(self.settings.exists())
        self.live.mkdir(parents=True)
        user_file = self.live / "keep.txt"
        user_file.write_bytes(b"personal")
        for installing in (True, False):
            with self.assertRaises(ValueError):
                self.change(installing)
            self.assertEqual(user_file.read_bytes(), b"personal")

    def test_wrong_architecture(self):
        for system, rid, wrong in (("linux", "linux-x64", "linux-arm64"), ("macos", "osx-arm64", "osx-x64")):
            (self.source / ".platform").write_text(system, encoding="utf-8")
            fake_binary(self.source / "bin", b"package", rid)
            with self.assertRaises(ValueError):
                installer.change(self.config, True, system, wrong)
            self.assertFalse(self.live.exists())
            self.assertFalse(self.settings.exists())
            installer.prepare(self.config / rid, system, rid)
            self.assertEqual((self.config / rid / "bin/Hajimi").read_bytes(), b"package")

    def test_platform_and_source_build(self):
        (self.source / "bin").rename(self.source / "old")
        (self.source / "app").mkdir()
        (self.source / "app/Hajimi.csproj").touch()
        for system, platform, arch, rid in (
                ("linux", "linux", "x86_64", "linux-x64"), ("linux", "linux", "aarch64", "linux-arm64"),
                ("macos", "darwin", "x86_64", "osx-x64"), ("macos", "darwin", "arm64", "osx-arm64")):
            (self.source / ".platform").write_text(system, encoding="utf-8")
            with patch.object(sys, "platform", platform), patch.object(installer.platform, "machine", return_value=arch):
                self.assertEqual(installer.current_target(), (system, rid))
            with patch.object(sys, "platform", "linux" if platform == "darwin" else "darwin"):
                with self.assertRaises(ValueError):
                    installer.current_target()

            def publish(argv, **kwargs):
                self.assertEqual(argv[:2], ["dotnet", "publish"])
                self.assertEqual(argv[argv.index("-r") + 1], rid)
                output = Path(argv[argv.index("-o") + 1])
                self.assertIn(self.config, output.parents)
                fake_binary(output, b"built", rid)

            with patch.object(shutil, "which", return_value="dotnet"), \
                    patch.object(installer.subprocess, "run", side_effect=publish):
                installer.prepare(self.config / rid, system, rid)
            self.assertEqual((self.config / rid / "bin/Hajimi").read_bytes(), b"built")

    @unittest.skipUnless(os.name == "posix", "Unix directory lock")
    def test_cli_in_isolated_directory(self):
        for action in ("install", "uninstall"):
            with patch.object(sys, "argv", ["install.py", action, "--config-dir", str(self.config)]), \
                    patch.object(installer, "current_target", return_value=(self.system, self.rid)), \
                    redirect_stdout(io.StringIO()):
                installer.main()
            self.assertEqual(self.live.exists(), action == "install")


if __name__ == "__main__":
    unittest.main()
