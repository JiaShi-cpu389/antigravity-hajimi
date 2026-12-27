"""Manual test on an idle Linux X11 desktop with a floating EWMH window manager.

python3 -I -B tests/x11_smoke.py --run ./bin/Hajimi
Requires Python 3.9+, xdotool, xmessage, xprop and xwininfo. Leave the small
test window focused. No Antigravity, credentials or installed plugin needed.
"""

import argparse
import os
from pathlib import Path
import re
import subprocess as sp
import sys
import tempfile
import time


STOP = ('{"hookEventName":"Stop","conversationId":"12345678-1234-1234-1234-123456789abc",'
        '"fullyIdle":true,"terminationReason":"NO_TOOL_CALL"}')
ASK = ('{"hookEventName":"PreToolUse","conversationId":"12345678-1234-1234-1234-123456789abc",'
       '"toolCall":{"name":"ask_question"}}')


def geometry(info):
    if re.search(r"Map State:\s+Is(UnMapped|Unviewable)", info, re.I):
        return None
    fields = ("Absolute upper-left X", "Absolute upper-left Y", "Width", "Height")
    values = [re.search(r"^\s*" + field + r":\s*(-?\d+)", info, re.M) for field in fields]
    if not all(values) or not re.search(r"Map State:\s+IsViewable", info):
        raise RuntimeError("无法解析 xwininfo 输出")
    return tuple(int(value[1]) for value in values)


def check_anchor(before, after):
    # Stock portrait: 183 DIP collapsed, 307.8 DIP expanded. Compare physical
    # bottom-right corners, not origins. Losing the move costs ~124 px at 1x.
    delta = [after[i] + after[i + 2] - before[i] - before[i + 2] for i in (0, 1)]
    if max(map(abs, delta)) > 2:
        raise RuntimeError(f"角色右下角偏移 {delta} px，允许每轴 2 px")


def exercise(binary, home):
    # Allowlist just the X11 connection. In particular, no sidecar endpoint,
    # CLI profile, session bus, proxy, or login variables from the parent.
    env = dict(HOME=str(home), TMPDIR=str(home), XDG_RUNTIME_DIR=str(home),
               PATH=os.defpath, LC_ALL="C.UTF-8", DISPLAY=os.environ["DISPLAY"],
               XAUTHORITY=os.path.abspath(os.getenv("XAUTHORITY") or Path.home() / ".Xauthority"))
    data = home / ".gemini/antigravity/sidecar_data/antigravity-hajimi/hajimi/data-linux"
    data.mkdir(parents=True)
    (data / "settings.json").write_text('{"DesktopOnly":true,"Sound":0}', encoding="utf-8")

    def run(*args, payload=""):
        return sp.run(args, env=env, cwd=home, input=payload, stdout=sp.PIPE,
                      encoding="utf-8", errors="replace", check=True, timeout=10).stdout.strip()

    def stacking():
        ids = run("xprop", "-root", "_NET_CLIENT_LIST_STACKING")
        return [int(x, 16) for x in re.findall("0x[0-9a-fA-F]+", ids)]

    def observe(label, expected, timeout=5):
        deadline = time.monotonic() + timeout
        last, count = None, 0
        while time.monotonic() < deadline:
            if run("xdotool", "getactivewindow") != probe:
                raise RuntimeError(f"{label}时测试窗口失去焦点")
            rect = geometry(run("xwininfo", "-id", window))
            count = count + 1 if rect == last else 1
            last = rect
            if count >= 4 and expected(rect):
                print(label, rect if rect else "已隐藏", flush=True)
                if rect:
                    stack = stacking()
                    if int(probe) not in stack or int(window) not in stack:
                        raise RuntimeError("窗口管理器未提供两个测试窗口的堆叠顺序")
                    if stack.index(int(window)) < stack.index(int(probe)):
                        raise RuntimeError(f"{label}时挂件被前台窗口遮挡")
                    if "_NET_WM_STATE_ABOVE" not in run("xprop", "-id", window, "_NET_WM_STATE"):
                        raise RuntimeError(f"{label}时窗口管理器未保留挂件置顶状态")
                return rect
            time.sleep(0.12)
        raise RuntimeError(f"{label}超时，最后的窗口状态为 {last}")

    if not re.search(r"0x0*[1-9a-fA-F]", run("xprop", "-root", "_NET_SUPPORTING_WM_CHECK")):
        raise RuntimeError("请在支持 EWMH 的窗口管理器中运行")

    name = "hajimiprobe" + os.urandom(6).hex()
    peer = sp.Popen(["xmessage", "-name", name, "-geometry", "390x330-8-8",
                     "Hajimi X11 test - keep this window focused"],
                    env=env, cwd=home, stdin=sp.DEVNULL)
    pet = None
    try:
        probe = run("xdotool", "search", "--sync", "--onlyvisible", "--classname", f"^{name}$")
        run("xdotool", "windowactivate", "--sync", probe)
        pet = sp.Popen([binary], env=env, cwd=home, stdin=sp.DEVNULL)
        deadline = time.monotonic() + 10
        while time.monotonic() < deadline:
            candidates = run("xdotool", "search", "--sync", "--onlyvisible", "--pid", str(pet.pid)).splitlines()
            window = next((str(x) for x in reversed(stacking()) if str(x) in candidates), None)
            if window:
                break
            time.sleep(0.12)
        else:
            raise RuntimeError("未找到由窗口管理器管理的挂件窗口")
        initial = observe("初始", bool)
        if not (data / ".instance.lock").is_file():
            raise RuntimeError("未确认临时实例，停止发送指令")

        def collapsed(rect):
            return rect and all(abs(rect[i] - initial[i]) <= 2 for i in (2, 3))

        def expanded(rect):
            return rect and all(rect[i] > 1.5 * initial[i] for i in (2, 3))

        run(binary, "--hook", payload=STOP)
        check_anchor(initial, observe("回答展开", expanded))
        check_anchor(initial, observe("自动收起", collapsed, timeout=11))

        # Only change the WM_CLASS of our disposable foreground window.
        run("xdotool", "set_window", "--class", "Antigravity", probe)
        time.sleep(1.5)
        run("xdotool", "set_window", "--class", "Xmessage", probe)
        observe("切离模拟宿主", lambda rect: rect is None)
        run("xdotool", "set_window", "--class", "Antigravity", probe)
        check_anchor(initial, observe("切回模拟宿主", collapsed))
        run("xdotool", "set_window", "--class", "Xmessage", probe)
        observe("再次切离", lambda rect: rect is None)
        run(binary, "--hook", payload=STOP)
        check_anchor(initial, observe("回答唤醒", expanded))
        observe("回答结束", lambda rect: rect is None, timeout=11)
        run(binary, "--hook", payload=ASK)
        check_anchor(initial, observe("提问唤醒", expanded))
        observe("提问结束", lambda rect: rect is None, timeout=14)
        run(binary, "--show")
        check_anchor(initial, observe("重新显示", collapsed))
    finally:
        if pet and pet.poll() is None and (data / ".instance.lock").is_file():
            try:
                run(binary, "--exit")
                pet.wait(timeout=3)
            except (OSError, sp.SubprocessError):
                pass
        for child in (pet, peer):
            if child and child.poll() is None:
                child.kill()
                child.wait()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True, type=Path, metavar="HAJIMI")
    args = parser.parse_args()
    if (sys.platform != "linux" or not os.getenv("DISPLAY") or os.getenv("WAYLAND_DISPLAY")
            or os.getenv("XDG_SESSION_TYPE", "x11").lower() != "x11"):
        parser.error("请在 Linux X11 桌面手动运行")
    if not args.run.is_file() or not os.access(args.run, os.X_OK):
        parser.error("请指定编译后的 Hajimi 可执行文件")
    try:
        with tempfile.TemporaryDirectory(prefix="hajimi-x11-", dir="/tmp") as folder:
            exercise(args.run.resolve(), Path(folder))
    except (OSError, RuntimeError, sp.SubprocessError) as error:
        sys.exit(f"FAIL: {error}")
    print("PASS: X11 右下角锚点、显示状态、相对堆叠及前台焦点")
