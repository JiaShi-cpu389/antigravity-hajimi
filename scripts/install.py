"""Per-user Antigravity installer. The running widget does not require Python."""

import argparse
import json
import os
from pathlib import Path
import platform
import shutil
import subprocess
import sys
import tempfile


ROOT = Path(__file__).resolve().parents[1]
NAME = "antigravity-hajimi"
SIDECAR = "sidecars/hajimi/sidecar.json"
MARKER = ".hajimi-installed"


def read_json(path):
    obj = json.loads(path.read_text(encoding="utf-8-sig"))
    if not isinstance(obj, dict):
        raise ValueError(f"{path.name} 必须是 JSON 对象。")
    return obj


def current_target():
    os_name = {"linux": "linux", "darwin": "macos"}.get(sys.platform)
    if not os_name or (ROOT / ".platform").read_text(encoding="utf-8-sig").strip() != os_name:
        raise ValueError("请使用与当前系统匹配的 Linux 或 macOS 版本。")
    arch = {"x86_64": "x64", "amd64": "x64", "arm64": "arm64", "aarch64": "arm64"}.get(
        platform.machine().lower())
    if not arch:
        raise ValueError("目前仅支持 x64 和 arm64。")
    return os_name, ("osx" if os_name == "macos" else "linux") + "-" + arch


def config_bytes(original, install):
    obj = {} if original is None else json.loads(original.decode("utf-8-sig"))
    if not isinstance(obj, dict):
        raise ValueError("config.json 必须是 JSON 对象。")
    changed = False
    for section, key in (("plugins", NAME), ("sidecars", NAME + "/hajimi")):
        table = obj.get(section, {})
        if not isinstance(table, dict) or not isinstance(table.get(key, {}), dict):
            raise ValueError(f"config.json 中的 {section} 配置格式异常。")
        if install:
            entry = obj.setdefault(section, {}).setdefault(key, {})
            if entry.get("enabled") is not True:
                entry["enabled"] = True
                changed = True
        elif key in table:
            table[key].pop("enabled", None)
            if not table[key]:
                del table[key]
            changed = True
    if not changed:
        return original
    return (json.dumps(obj, ensure_ascii=False, indent=2, allow_nan=False) + "\n").encode()


def read_config(path):
    if path.is_symlink():
        raise ValueError("config.json 为符号链接，未覆盖。")
    return path.read_bytes() if path.exists() else None


def commit_config(path, before, after):
    temp = None
    try:
        if before != after:
            with tempfile.NamedTemporaryFile(dir=path.parent, prefix=".hajimi-", delete=False) as stream:
                temp = Path(stream.name)
                stream.write(after)
        if read_config(path) != before:
            raise ValueError("安装期间 Antigravity 设置发生了变化，请重试。")
        if temp is not None:
            os.replace(temp, path)
    finally:
        if temp is not None:
            temp.unlink(missing_ok=True)


def prepare(folder, os_name, rid):
    meta = read_json(ROOT / "plugin.json")
    if meta.get("name") != NAME or read_json(ROOT / SIDECAR).get("command") != "../../bin/Hajimi":
        raise ValueError("安装包的插件名称或启动入口不匹配。")
    read_json(ROOT / "hooks.json")
    binary = folder / "bin"
    if (ROOT / "bin/Hajimi").is_file():
        shutil.copytree(ROOT / "bin", binary)
    else:
        project = ROOT / "app/Hajimi.csproj"
        if not project.is_file() or not shutil.which("dotnet"):
            raise ValueError("需要包含 bin/Hajimi 的安装包，或完整源码及 .NET 10 SDK。")
        # Keep generated binaries and the RID-specific lock file out of the checkout.
        build = folder.parent / "build"
        subprocess.run(["dotnet", "publish", str(project), "-c", "Release", "-r", rid,
                        "--self-contained", "true", "--artifacts-path", str(build),
                        "-p:NuGetLockFilePath=" + str(build / "publish.lock.json"),
                        "-o", str(binary)], cwd=ROOT, check=True)
    for name in ("Hajimi", "assets/hajimi.png", "assets/gemini.png", "assets/quotes.json"):
        if not (binary / name).is_file():
            raise ValueError(f"安装包缺少 bin/{name}。")
    runtime = read_json(binary / "Hajimi.deps.json").get("runtimeTarget")
    if not isinstance(runtime, dict) or str(runtime.get("name", "")).rsplit("/", 1)[-1] != rid:
        raise ValueError(f"安装包架构与系统不匹配。请使用 {rid} 的安装包。")
    exe = binary / "Hajimi"
    exe.chmod(exe.stat().st_mode | 0o100)
    for name in ("plugin.json", "hooks.json", SIDECAR, "LICENSE", "NOTICE", ".platform"):
        target = folder / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(ROOT / name, target)
    notices = ROOT / "THIRD-PARTY-NOTICES.txt"
    if notices.is_file():
        shutil.copy2(notices, folder)
    shutil.copytree(ROOT / "skills", folder / "skills")
    if meta.get("logo") == "assets/hajimi.png":
        (folder / "assets").mkdir()
        shutil.copy2(binary / "assets/hajimi.png", folder / "assets")
    (folder / MARKER).write_text(os_name + "\n", encoding="utf-8")


def change(config, install, os_name, rid):
    plugins = config / "plugins"
    live = plugins / NAME
    settings = config / "config.json"
    if live.is_symlink():
        raise ValueError(f"安装目标为符号链接，未改动 {live}")
    existing = live.exists()
    if existing:
        marker = live / MARKER
        if not (marker.is_file() and marker.read_text(encoding="utf-8").strip() == os_name
                and read_json(live / "plugin.json").get("name") == NAME):
            raise ValueError(f"目标不属于本平台的哈基米安装器，未改动 {live}")
    elif not install:
        print("当前配置目录未安装哈基米。")
        return
    before = read_config(settings)
    after = config_bytes(before, install)
    plugins.mkdir(exist_ok=True)
    # Both renames stay on the destination filesystem. Never let cleanup
    # remove the old installation if the attempt to restore it also fails.
    stage = Path(tempfile.mkdtemp(prefix=".hajimi-", dir=plugins))
    ready, previous = stage / "new", stage / "previous"
    committed = False
    try:
        if install:
            prepare(ready, os_name, rid)
        if existing:
            live.rename(previous)
        try:
            if install:
                ready.rename(live)
            commit_config(settings, before, after)
            committed = True
        except BaseException:
            if install and not ready.exists():
                live.rename(ready)
            if existing:
                previous.rename(live)
            raise
    finally:
        if committed or not previous.exists():
            try:
                shutil.rmtree(stage)
            except OSError:
                print(f"未能清理临时目录 {stage}", file=sys.stderr)
        else:
            print(f"旧副本保留在 {previous}", file=sys.stderr)
    print(("已安装" if install else "已卸载") + f"哈基米额度挂件。请重新打开 Antigravity。\n{live}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("install", "uninstall"))
    parser.add_argument("--config-dir", type=Path, default=Path.home() / ".gemini/config")
    args = parser.parse_args()
    os_name, rid = current_target()
    install = args.action == "install"
    config = args.config_dir.expanduser().resolve()
    if not install and not config.exists():
        print("当前配置目录未安装哈基米。")
        return
    config.mkdir(parents=True, exist_ok=True)
    import fcntl
    fd = os.open(config, os.O_RDONLY)
    try:
        fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        change(config, install, os_name, rid)
    finally:
        os.close(fd)


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(f"哈基米未能完成操作。{error}")
