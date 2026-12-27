"""A bounded, single-session route from a sync prompt back to Regulation."""
import argparse
import os
from pathlib import Path
import re
import subprocess
import sys
import time

import cv2
import numpy as np

HOME, BRIEF, REPORT, PLAY, STOP = 10, 11, 12, 13, 14
# Each tap is gated by two fresh frames. No tap on a loading/unknown screen.
ACTIONS = {
    "config_error": (640, 490), "net": (640, 490), "daily": (640, 490), "version": (640, 490), "service": (640, 490),
    "title": (640, 513), "calendar": (1215, 68), "terminal": (982, 157),
    "event": (1095, 246), "resume": (1107, 651),
    "supply": (640, 640), "notice": (1200, 66)
}
DONE = {"home": HOME, "brief": BRIEF, "report": REPORT, "play": PLAY}
ERRORS = ("net", "daily", "service", "version", "config_error")
with np.load(Path(__file__).with_name("Markers.npz"), allow_pickle=False) as archive:
    BANK = {str(name): (box.tolist(), archive[name])
            for name, box in zip(archive["names"], archive["boxes"])}


def popup(frame, recognize):
    # Match the full title, never text from a notice body or a button.
    for x, y, width, height, labels, action in (
        (460, 100, 360, 110, ("今日配给",), "supply"),
        (300, 75, 580, 90, ("活动公告","系统公告"), "notice"),
    ):
        roi = frame[y:y+height, x:x+width]
        for mask in (roi.min(axis=2)>177, roi.max(axis=2)<74):
            ink = (mask.astype(np.uint8)*255)
            joined = cv2.morphologyEx(ink,cv2.MORPH_CLOSE,np.ones((3,16),np.uint8))
            for a,b,w,h,n in cv2.connectedComponentsWithStats(joined)[2][1:]:
                if not (18<=h<=62 and 3<w/h<5.5 and n>260):
                    continue
                crop=roi[max(0,b-3):b+h+3, max(0,a-3):a+w+3]
                if recognize(crop).strip() in labels:
                    return action
    return None


def classify(frame):
    if frame is None or frame.shape != (720, 1280, 3):
        return None
    gray = cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY)

    def hit(key, score=.93, limit=16):
        (x, y, xe, ye), ref = BANK[key]
        crop = cv2.resize(gray[y:ye, x:xe], ref.shape[::-1], interpolation=cv2.INTER_AREA)
        return (cv2.absdiff(crop, ref).mean() < limit and
                cv2.matchTemplate(crop, ref, cv2.TM_CCOEFF_NORMED)[0, 0] > score)

    if hit("okay"):
        return next((k for k in ERRORS if hit(k)), None)
    if hit("swipe", .8, 25):
        return None
    # This is the cached player screen. Never enter account management or
    # accept a licence, verification, update, sign-in or account switch dialog.
    if hit("title") and hit("manager") and hit("player"):
        return "title"
    if hit("calendar") and hit("checked") and hit("close"):
        return "calendar"
    if hit("terminal", .91, 17) and hit("base", .88, 21):
        return "terminal"
    if hit("event") and hit("event_icon"):
        return "event"
    if hit("regular"):
        if hit("resume") and hit("solo"):
            return "resume"
        if hit("independent"):
            return "home"
    if hit("start") and hit("difficulty"):
        return "home"
    if hit("report", .89, 20) and (hit("victory", .8, 33) or hit("defeat", .8, 33) or hit("rewardcap")):
        return "report"
    if hit("brief", .86, 20) and hit("ready", .85, 22):
        return "brief"
    if hit("squad") or hit("strategy") or (
            hit("round", .85, 22) and (hit("life", .86, 25) or
                (hit("exit") and (hit("rest") or hit("ready_label"))))) or (
            hit("exit") and hit("battle", .85, 22) and hit("enemy", .85, 22)):
        return "play"
    return None


class Route:
    def __init__(self):
        self.previous = None
        self.count = {}
        self.total = 0
        self.prompt = False

    def step(self, name):
        stable = name and name == self.previous
        self.previous = name
        if not stable:
            return None
        self.previous = None
        if name in DONE:
            return DONE[name]
        if name not in ACTIONS:
            return None
        if name in ERRORS:
            self.prompt = True
        if not self.prompt:
            return None
        if self.total >= 16 or self.count.get(name, 0) >= (2 if name in ("calendar", "resume") else 3):
            return STOP
        self.total += 1
        self.count[name] = self.count.get(name, 0) + 1
        return ACTIONS[name]


def pending(frame, recognize):
    # Only the network ribbon at the foot of a 16:9 frame. A slow loading
    # animation, a partially visible diamond or text in an announcement
    # cannot independently authorize an application restart.
    if (frame[642:689,608:672].min(axis=2)>180).sum()<170:
        return False
    for end in (919, 855, 887):
        label=recognize(frame[649:678,722:end]).strip().rstrip(".…")
        if label in ("正在提交反馈至神经", "等待重新连接", "正在重新连接"):
            return True
    return False


class Deadline:
    def __init__(self, confirmed_minute=False):
        self.start = self.last = None
        self.confirmed_minute = confirmed_minute

    def due(self, waiting, now):
        if not waiting or (self.last is not None and now-self.last>12):
            self.start = self.last = None
            self.confirmed_minute = False
        if not waiting:
            return False
        self.last=now
        if self.start is None:
            self.start=now
            return False
        return self.confirmed_minute or now-self.start>=60


def restart_client(device, run=subprocess.check_output):
    def shell(*args):
        return run([*device,"shell",*args],timeout=12,creationflags=0x08000000).decode("utf8","replace")
    def focused():
        match=re.search(r"mCurrentFocus=Window\{[^\n]*?\s(com\.hypergryph\.arknights(?:\.bilibili)?)/",
                        shell("dumpsys","window"))
        return match.group(1) if match else None
    package=focused()
    if not package:
        return False
    activity=shell("cmd","package","resolve-activity","--brief",package).strip().splitlines()
    if not activity or not re.fullmatch(re.escape(package)+r"/[A-Za-z0-9_.]+",activity[-1]):
        return False
    if focused()!=package:
        return False
    # Android stops and relaunches just the previously verified game package.
    # This never clears data or restarts ADB, networking or the emulator.
    result=shell("am","start","-S","-n",activity[-1])
    return "Starting: Intent" in result and "Error" not in result


def recover(adb, address, confirmed_minute=False):
    if not Path(adb).is_file() or not re.fullmatch(r"(?:127\.0\.0\.1:[1-9]\d{1,4}|emulator-\d{4,5})", address):
        return STOP
    route = Route()
    deadline = Deadline(confirmed_minute)
    restarted=False
    start = last = time.monotonic()
    device = [adb, "-s", address]
    from Layers import read_text
    while time.monotonic()-start < 440 and time.monotonic()-last < 175:
        data = subprocess.check_output(device+["exec-out", "screencap", "-p"], timeout=10, creationflags=0x08000000)
        image = cv2.imdecode(np.frombuffer(data, np.uint8), cv2.IMREAD_COLOR)
        if image is None or image.shape[0]*16 != image.shape[1]*9:
            return STOP
        frame = cv2.resize(image, (1280, 720), interpolation=cv2.INTER_AREA)
        stage = "pending" if pending(frame,read_text) else classify(frame)
        waiting=stage in ("pending","net","service","version","config_error")
        if deadline.due(waiting,time.monotonic()):
            if restarted or not restart_client(device):
                print("连接超时，已达重启上限或无法确认前台游戏，保留存档",flush=True)
                return STOP
            print(time.strftime("%H:%M:%S"),"连接等待超过一分钟，已重启当前游戏",flush=True)
            restarted=route.prompt=True
            route.previous=None
            route.count.clear()
            deadline=Deadline()
            last=time.monotonic()
            time.sleep(9)
            continue
        if waiting and (stage=="pending" or route.count.get(stage,0)>=3):
            route.previous=None
            time.sleep(1.5)
            continue
        if stage is None and route.prompt and not route.count.get("event"):
            stage = popup(frame, read_text)
        target = route.step(stage)
        if isinstance(target, int):
            print("result", stage, target, flush=True)
            return target
        if target is None:
            time.sleep(.75 if stage else 2)
            continue
        print(time.strftime("%H:%M:%S"), stage, route.count[stage], flush=True)
        xy = [str(round(coord*image.shape[1]/1280)) for coord in target]
        subprocess.run(device+["shell", "input", "swipe", *xy, *xy, "145"], timeout=10, check=True,
                       creationflags=0x08000000)
        last = time.monotonic()
        time.sleep(7 if stage in (*ERRORS, "title") else 3)
    return STOP


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--address", required=True)
    parser.add_argument("--owned", action="store_true")
    parser.add_argument("--pending-minute", action="store_true")
    args = parser.parse_args()
    if args.owned:
        from Engine import watch_parent
        watch_parent()
    if path := os.environ.get("MMU_MATCH_LOG"):
        sys.stdout = sys.stderr = open(path, "a", encoding="utf-8", buffering=1)
    sys.exit(recover(os.environ["STRONGHOLD_ADB_PATH"], args.address, args.pending_minute))
