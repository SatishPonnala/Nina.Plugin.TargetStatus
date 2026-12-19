"""Empties Target Scheduler's database so targets can be imported from production.

Deletes every row (projects, targets, exposure plans, rule weights, exposure templates,
profile preferences, filter cadence/order, acquired images, image data, flat history).
The tables and the schema version stay, so TS opens it as normal.

A timestamped backup is written next to the database first. Close NINA before running.

Usage:
    python clear-ts-database.py                 # %LOCALAPPDATA%\\NINA\\SchedulerPlugin\\schedulerdb.sqlite
    python clear-ts-database.py path\\to\\schedulerdb.sqlite
    python clear-ts-database.py path --yes      # no prompt
"""
import datetime
import os
import shutil
import sqlite3
import subprocess
import sys

TABLES = [
    "acquiredimage", "imagedata", "flathistory",
    "filtercadenceitem", "overrideexposureorderitem",
    "exposureplan", "ruleweight", "target", "project",
    "exposuretemplate", "profilepreference",
]


def nina_running():
    if os.name != "nt":
        return False
    out = subprocess.run(["tasklist", "/FI", "IMAGENAME eq NINA.exe", "/NH"], capture_output=True, text=True).stdout
    return "NINA.exe" in out


def main():
    args = [a for a in sys.argv[1:] if a != "--yes"]
    yes = "--yes" in sys.argv
    path = args[0] if args else os.path.join(os.environ["LOCALAPPDATA"], "NINA", "SchedulerPlugin", "schedulerdb.sqlite")

    if not os.path.isfile(path):
        sys.exit(f"Not found: {path}")
    if nina_running():
        sys.exit("NINA is running. Close it first.")

    db = sqlite3.connect(path)
    present = {n for (n,) in db.execute("select name from sqlite_master where type='table'")}
    tables = [t for t in TABLES if t in present]
    unknown = sorted(present - set(TABLES) - {"sqlite_sequence"})

    print(f"Database: {path}")
    for t in tables:
        print(f"  {t:<28}{db.execute(f'select count(*) from {t}').fetchone()[0]:>8} rows")
    if unknown:
        print(f"  Not touched (unknown tables): {', '.join(unknown)}")

    if not yes and input("\nDelete all of these rows? Type YES: ").strip() != "YES":
        sys.exit("Cancelled. Nothing changed.")

    db.close()
    backup = f"{os.path.splitext(path)[0]}-{datetime.datetime.now():%Y-%m-%d-%H-%M-%S}-before-clear.sqlite"
    shutil.copy2(path, backup)
    print(f"Backup: {backup}")

    db = sqlite3.connect(path)
    with db:
        for t in tables:
            db.execute(f"delete from {t}")
        if "sqlite_sequence" in present:
            db.execute("delete from sqlite_sequence")
    db.execute("vacuum")
    db.close()
    print("Done. All rows deleted; schema and version kept.")


if __name__ == "__main__":
    main()
