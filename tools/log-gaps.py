"""Shows what NINA was doing while no sequence instruction was running (the Session Timeline's "Sequence running" bars).

    python log-gaps.py <nina.log> [--from HH:MM] [--to HH:MM] [--min SECONDS] [--extract out.log]

Reads the log line by line. A gap is time inside the sequence when no instruction ran, or when only a trigger's did.
--extract writes the lines that matter for the chosen window, without the per-second polling that fills a debug log.
"""
import argparse
import re
from collections import defaultdict
from datetime import datetime

LINE = re.compile(r"^(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d+)\|(\w+)\|([^|]*)\|([^|]*)\|(\d+)\|(.*)")
NOISE = {("DIYMeridianFlipTrigger.cs", "CheckTarget"), ("DIYMeridianFlipTrigger.cs", "ShouldTrigger"),
         ("TelescopeModelVM.cs", "LoadModel"), ("Position.cs", "TelescopeInfoToXYZ"),
         ("PHD2Guider.cs", "SendMessage"), ("PHD2Guider.cs", "ProcessEvent"), ("Symbol.cs", "OnMessageReceived")}


def item_name(message):
    m = re.search(r"Item: ([^,]+)", message)
    return m.group(1).strip() if m else None


def analyse(path, extract, start, end):
    gaps, running, trigger, awaiting, depth = [], [], None, False, 0
    idle_since, saving, saved, last_item, scheduler = None, False, False, "", False

    def close(now):
        nonlocal idle_since
        if idle_since and scheduler:
            what = ("Star detection + saving frame, then planning" if saving and saved else
                    "Star detection / saving frame" if saving else f"Nothing logged as running (after {last_item})")
            gaps.append((idle_since, now, what))
        idle_since = None

    with open(path, encoding="utf-8-sig", errors="replace") as log:
        keep = False
        for raw in log:
            m = LINE.match(raw)
            if not m:
                if extract and keep:
                    extract.write(raw)
                continue
            now = datetime.fromisoformat(m[1][:26])
            source, member, message = m[3], m[4], m[6]
            keep = start <= now.strftime("%H:%M") <= end and (source, member) not in NOISE
            if extract and keep:
                extract.write(raw)

            if source == "ImageSaveController.cs" and message.startswith("Enqueuing"):
                saving, saved = True, False
            elif message.startswith("Successfully saved file"):
                saved = True
            if message.startswith("Starting Trigger:"):
                close(now)
                trigger, awaiting, depth = (message[18:].split(",")[0].strip(), now), True, 0
            elif message.startswith(("Starting Category:", "Finishing Category:")):
                begins = message.startswith("Starting")
                if "Container: " in message:
                    if "TargetSchedulerContainer" in message:
                        scheduler = begins
                        if not begins:
                            idle_since = None
                    if trigger:                       # the trigger is done when its own container finishes
                        depth += 1 if begins else -1
                        if depth == 0:
                            gaps.append((trigger[1], now, f"Trigger: {trigger[0]}"))
                            trigger, idle_since = None, now
                    continue
                name = item_name(message)
                if not name or name in ("IfFailed", "IfConstant") or trigger:
                    continue
                if begins:
                    close(now)
                    running.append(name)
                    saving = saved = False
                else:
                    if name in running:
                        running.remove(name)
                    last_item = name
                    if not running:
                        idle_since = now
    return gaps


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("log")
    p.add_argument("--from", dest="start", default="00:00")
    p.add_argument("--to", dest="end", default="23:59")
    p.add_argument("--min", type=float, default=3)
    p.add_argument("--extract")
    a = p.parse_args()
    extract = open(a.extract, "w", encoding="utf-8") if a.extract else None
    gaps = analyse(a.log, extract, a.start, a.end)
    if extract:
        extract.close()
    totals = defaultdict(list)
    for begin, finish, what in gaps:
        seconds = (finish - begin).total_seconds()
        if seconds >= a.min and a.start <= begin.strftime("%H:%M") <= a.end:
            totals[what].append(seconds)
            print(f"{begin:%H:%M:%S} - {finish:%H:%M:%S}  {seconds:6.0f}s  {what}")
    print("\nTotals")
    for what, s in sorted(totals.items(), key=lambda kv: -sum(kv[1])):
        print(f"{len(s):4} x  {sum(s) / 60:6.1f} min  (longest {max(s):.0f}s)  {what}")


if __name__ == "__main__":
    main()
