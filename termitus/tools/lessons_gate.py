#!/usr/bin/env python3
"""Lessons gate helper (canonical file: termitus-platform/docs/LESSONS.md).

  lessons_gate.py ids      --lessons F --platforms android,server,site
  lessons_gate.py template --lessons F --platforms ... --version 0.1.4 [--out FILE]
  lessons_gate.py check    --lessons F --platforms ... --file dist/lessons_check_0.1.4.md

The canonical table is: | ID | Платформы | Где | Что было | Корень | Правило | Как проверить |
The checklist table is: | ID | Статус | Заметка / доказательство | ... (status OK / N/A / FIXED; TODO and FAIL block).
Never prints secrets: it only reads the two markdown files.
"""
import argparse, re, sys

ALLOWED = {"OK", "N/A", "FIXED"}


def load(path, wanted):
    rows = []
    for line in open(path, encoding="utf-8"):
        m = re.match(r"\|\s*(L\d+)\s*\|([^|]*)\|", line)
        if not m:
            continue
        cells = [c.strip() for c in line.strip().strip("|").split("|")]
        plats = {p.strip() for p in cells[1].split(",")}
        if plats & wanted:
            rows.append((cells[0], cells[1], cells[3] if len(cells) > 3 else "", cells[-1]))
    return rows


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("cmd", choices=["ids", "template", "check"])
    ap.add_argument("--lessons", required=True)
    ap.add_argument("--platforms", required=True)
    ap.add_argument("--version")
    ap.add_argument("--out")
    ap.add_argument("--file")
    a = ap.parse_args()
    wanted = {p.strip() for p in a.platforms.split(",") if p.strip()}
    rows = load(a.lessons, wanted)
    if not rows:
        print("REFUSING: no lessons for platforms %s in %s" % (a.platforms, a.lessons), file=sys.stderr)
        return 2
    if a.cmd == "ids":
        print("\n".join(r[0] for r in rows))
        return 0
    if a.cmd == "template":
        out = ["# Lessons check %s (platforms: %s)" % (a.version, a.platforms), "",
               "Статус: OK / N/A / FIXED, заметка с доказательством (файл:строка, имя теста, ручной шаг). TODO и FAIL блокируют релиз.",
               "В заметке нельзя использовать символ вертикальной черты.", "",
               "| ID | Статус | Заметка / доказательство | Что было (кратко) | Как проверить |", "|---|---|---|---|---|"]
        for i, plats, what, chk in rows:
            out.append("| %s | TODO |  | %s | %s |" % (i, what.replace("|", "/")[:110], chk.replace("|", "/")))
        text = "\n".join(out) + "\n"
        if a.out:
            open(a.out, "w", encoding="utf-8").write(text)
        else:
            sys.stdout.write(text)
        return 0
    # check
    want_ids = [r[0] for r in rows]
    got = {}
    for line in open(a.file, encoding="utf-8"):
        m = re.match(r"\|\s*(L\d+)\s*\|", line)
        if m:
            cells = [c.strip() for c in line.strip().strip("|").split("|")]
            got[cells[0]] = (cells[1] if len(cells) > 1 else "", cells[2] if len(cells) > 2 else "")
    bad = []
    for i in want_ids:
        if i not in got:
            bad.append("%s: missing" % i)
            continue
        st, note = got[i]
        if st not in ALLOWED:
            bad.append("%s: status %r (need OK / N/A / FIXED)" % (i, st))
        elif len(note) < 8 or note.upper() in ("TODO", "FAIL", "-", "N/A", "OK"):
            bad.append("%s: note is empty or a placeholder" % i)
    extra = [i for i in got if i not in want_ids]
    for i in bad:
        print("   " + i, file=sys.stderr)
    if extra:
        print("   (note: ids not applicable to %s: %s)" % (a.platforms, ", ".join(extra)), file=sys.stderr)
    if bad:
        print("REFUSING: %d of %d lessons not satisfied" % (len(bad), len(want_ids)), file=sys.stderr)
        return 1
    print("   all %d lessons for [%s] have a status and a note" % (len(want_ids), a.platforms))
    return 0


sys.exit(main())
