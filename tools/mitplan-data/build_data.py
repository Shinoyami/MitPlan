"""Builds MitPlan/Data/<fight>.json from the mitigation sheets and cactbot timelines.

usage: build_data.py <sheets dir> <cactbot ui/raidboss/data dir> [report file]
"""
import hashlib, json, pathlib, re, sys
from collections import Counter, defaultdict

sys.path.insert(0, str(pathlib.Path(__file__).parent))
import openpyxl
from openpyxl.utils import column_index_from_string as col
from fights import FIGHTS
from timeline import BRANCHES, parse

OUT = pathlib.Path(__file__).resolve().parents[2] / "MitPlan" / "Data"
SKILLS = json.loads((OUT / "skills.json").read_text(encoding="utf8"))
BY_KEY = {s["key"]: s for s in SKILLS}
ALIAS = sorted(((a, s["key"]) for s in SKILLS for a in s["alias"]), key=lambda x: -len(x[0]))
JOBS = {"WARRIOR": "WAR", "PALADIN": "PLD", "DARK KNIGHT": "DRK", "GUNBREAKER": "GNB"}
JOB_RE = r"(?:WAR|PLD|DRK|GNB|MNK|DRG|NIN|SAM|RPR|VPR|BRD|MCH|DNC|BLM|SMN|RDM|PCT|WHM|AST|SCH|SGE)"
# Lines that explain rather than list presses.
PROSE = re.compile(r"^(if |use |you |press |be careful|free |note|save |hold aggro|delegate|first hit|second hit|earliest|see |do not|discuss|standard is|assist |place |carry over|drk should|can |after |before |late in|then |top to|hold |give |ot will|mt will)", re.I)
TO_BUDDY = {"tbn": "tbn_b", "oblation": "oblation_b", "hoc": "hoc_b", "aurora": "aurora_b", "bloodwhetting": "nascent",
            "short": "buddy"}
# UCoB's tank tab is written with a WAR and a GNB example; any tank uses the equivalent.
TO_GENERIC = {"thrill": "extra", "camouflage": "extra", "vengeance": "big", "nebula": "big", "bloodwhetting": "short", "hoc": "short",
              "shake": "partymit", "heartoflight": "partymit", "holmgang": "invuln", "superbolide": "invuln", "hoc_b": "buddy", "nascent": "buddy"}

unmatched, notes_seen = Counter(), []


def find_skill(token):
    low = token.lower()
    for a, k in ALIAS:
        if low.startswith(a) and (len(low) == len(a) or not low[len(a)].isalnum()):
            return k, token[len(a):].strip(" -:.,")
    return None, token


def parse_cell(text, generic=False):
    """-> (list of dict(skill, note, jobs, carry)), list of loose notes"""
    items, loose = [], []
    text = re.sub(r"[¹²³⁴⁵⁶⁷⁸⁹]", "", text.replace("’", "'"))
    text = text.replace("Unconsious", "Unconscious").replace("Expediant", "Expedient")
    text = re.sub(r"(?i)collective\s*\n\s*uncon", "Collective Uncon", text)
    text = re.sub(r"(?i)celestial\s*\n\s*opp", "Celestial Opp", text)
    text = re.sub(r"\s*\n\s*(\([^()]*\))", r" \1", re.sub(r"(?s)\([^()]*\)", lambda m: re.sub(r"\s*\n\s*", " ", m[0]), text))
    star_jobs = []
    m = re.search(rf"\*If ({JOB_RE}) or ({JOB_RE})", text)
    if m:  # "Reprisal + Party Mit*" followed by "*If WAR or PLD"
        star_jobs, text = [m[1], m[2]], text.replace(m[0], "")
    for line in (l.strip() for l in text.split("\n")):
        if not line:
            continue
        if re.fullmatch(r"(?i)\([^()]*active\)", line):  # "(Soil Active)": still running from the previous row
            line = "➔ " + re.sub(r"(?i)\s*active", "", line[1:-1])
        elif re.fullmatch(r"\([^()^]+\)", line) and find_skill(line[1:-1])[0]:  # "(Party Mit)": optional
            line = line[1:-1] + " (optional)"
        line = re.sub(r"^\d\w\w GCD (.+)$", r"\1 (use on the 2nd GCD)", line)
        carry_all = "active)" in line.lower()
        if line.startswith("➔"):
            carry_all, line = True, line.lstrip("➔ ")
        buddy = False
        if PROSE.match(line):
            loose.append(line)
            continue
        whole = re.fullmatch(r"(?i)mch\s*/\s*rdm\s*/\s*pct", line)
        parts = [line] if whole else [p for p in re.split(r"\s*(?:\+|,|&|/(?![^()]*\)))\s*(?![^()]*\))", line) if p.strip()]
        for part in parts:
            part = part.strip()
            m = re.match(r"(?i)buddy mit(?:igation)?\s*:\s*(.*)$", part)
            if m:
                buddy, part = True, m.group(1).strip()
                if not part:
                    items.append(dict(skill="buddy", note="", jobs=[], carry=carry_all))
                    continue
            carry = carry_all
            if part.startswith("➔"):
                carry, part = True, part.lstrip("➔ ")
            part = part.lstrip("*- ")
            jobs = star_jobs if part.endswith("*") else []
            part = re.sub(r"^\(([^()]*\?)\)", "", part)
            for p in re.findall(r"\(([^)]*)\)", part):
                if re.fullmatch(rf"{JOB_RE}(\s*/\s*{JOB_RE})*( MT| OT)?", p.strip()):
                    jobs = re.findall(JOB_RE, p)
                    part = part.replace(f"({p})", "").strip()
            part = re.sub(r"\s*\(active\)", "", part, flags=re.I)
            key, rest = find_skill(part)
            if not key:
                unmatched[part] += 1
                loose.append(part)
                continue
            if buddy:
                key = TO_BUDDY.get(key, key)
            if generic:
                key = TO_GENERIC.get(key, key)
            rest = rest.strip().strip("*").strip()
            if re.fullmatch(r"\([^()]*\)", rest):
                rest = rest[1:-1]
            items.append(dict(skill=key, note=rest, jobs=jobs, carry=carry))
    # A later explanatory line often repeats a skill from the list: keep one press, collect its note.
    out = {}
    for i in items:
        k = i["skill"]
        if k in out and out[k]["jobs"] == i["jobs"]:
            if i["note"] and i["note"] not in out[k]["note"]:
                out[k]["note"] = "; ".join(x for x in (out[k]["note"], i["note"]) if x)
            out[k]["carry"] = out[k]["carry"] and i["carry"]
        else:
            out[k if k not in out else k + str(len(out))] = i
    return list(out.values()), loose


def for_audience(key, who):
    """"Shields" and "GCD Shield" are written for both shield healers."""
    return "eukprog" if key == "succor" and who.get("jobs") == ["SGE"] else key


def audience(a):
    if a == "Any":
        return {}
    if a.startswith("Prio:"):
        return {"prio": a[5:].split(">")}
    if "@" in a:  # MT@WAR+DRK
        slot, jobs = a.split("@")
        return {"slots": [slot], "jobs": jobs.split("+")}
    parts = a.split("+")
    if parts[0] in ("WHM", "AST", "SCH", "SGE"):
        return {"jobs": parts}
    return {"slots": parts}


def times(v):
    return [(x, x) if not isinstance(x, tuple) else x for x in (v if isinstance(v, list) else [v])]


class Sheet:
    def __init__(self, ws):
        self.ws, self.merge = ws, {}
        for r in ws.merged_cells.ranges:
            self.merge[(r.min_row, r.min_col)] = r

    def span(self, cell):
        r = self.merge.get((cell.row, cell.column))
        return (r.min_row, r.max_row, r.min_col, r.max_col) if r else (cell.row, cell.row, cell.column, cell.column)

    def text(self, row, column):
        v = self.ws.cell(row, column).value
        return "" if v is None else str(v).strip()


def build(fid, f, sheets, cb):
    wb = openpyxl.load_workbook(sheets / f"{f.get('book', fid)}.xlsx")
    tl = [r for r in parse(cb / (f["zone"] + ".txt"), fid) if r.get("jump") != 0]
    phases, entries, seen_id, report = f["phases"], [], Counter(), []

    def phase_of(t):
        return max(i for i, (_, s) in enumerate(phases) if t >= s or i == 0)

    def add(who, item, span, mech, src, loose=(), kind=""):
        a, b = span
        note = "; ".join(x for x in [item["note"], *loose] if x)
        # The same press may be reached twice when a merged cell covers several columns or rows.
        item = {**item, "skill": for_audience(item["skill"], who)}
        ident = f"{fid}|{src}|{json.dumps(who, sort_keys=True)}|{item['skill']}|{'/'.join(item['jobs'])}|{a}"
        h = hashlib.sha1(ident.encode()).hexdigest()[:10]
        if seen_id[h]:
            return
        seen_id[h] += 1
        w = dict(who)
        if item["jobs"]:
            w["jobs"] = item["jobs"]
        e = dict(id=h, phase=phase_of(a), t=a, end=b, mech=mech, skill=item["skill"], who=w, src=src)
        if kind in ("tank", "duo"):  # tank plans: "tank" works for any pair and wins over "duo" in the same phase
            e["set"] = kind
        if note:
            e["note"] = note
        if item["carry"]:
            e["carry"] = True
        entries.append(e)

    for tab in f["tabs"]:
        ws = Sheet(wb[tab["tab"]] if tab["tab"] in wb.sheetnames else wb[next(n for n in wb.sheetnames if n.strip() == tab["tab"])])
        blocks = []  # (first row, last row, label, times)
        if tab["kind"] == "duo":
            lab, c1, c2 = (col(x) for x in tab.get("cols", ("B", "C", "G")))
            j1, j2 = tab["duo"].split()
            who = {c1: dict(jobs=[j1], co=[j2]), c2: dict(jobs=[j2], co=[j1])}
            if tab.get("ordered"):
                who[c1]["slots"], who[c2]["slots"] = ["MT"], ["OT"]
            phase, used = None, set()
            for r in range(1, min(tab["last_row"], ws.ws.max_row) + 1):
                m = re.match(r"(P\d)\s*:", ws.text(r, c1))
                if m:
                    phase = m.group(1)
                label = ws.text(r, lab)
                if not label or label.startswith("Notes") or not phase:
                    continue
                norm = label.split("\n")[0].strip().lower()
                t = tab["table"].get(phase, {}).get(norm)
                if t is None:
                    report.append(f"{fid} {tab['tab']} {tab['duo']}: no time for {phase} {norm!r}")
                    continue
                used.add((phase, norm))
                lo, hi, *_ = ws.span(ws.ws.cell(r, lab))
                blocks.append((lo, hi, label.split("\n")[0].strip(), t))
            missing = {(p, n) for p, d in tab["table"].items() for n in d} - used
            if missing:
                report.append(f"{fid} {tab['tab']} {tab['duo']}: rows not found {sorted(missing)}")
        else:
            who = {col(c): audience(a) for c, a in tab["who"].items()}
            lab = col(tab["label"])
            for r, t in tab["rows"].items():
                label = ws.text(r, lab)
                if not label:
                    report.append(f"{fid} {tab['tab']}: row {r} has no label")
                lo, hi, *_ = ws.span(ws.ws.cell(r, lab))
                blocks.append((lo, hi, re.sub(r"\s*\n\s*", " ", re.sub(r"[¹²³⁴⁵⁶]", "", label)).strip() or "?", t))
        skip, moved = tab.get("skip", set()), {c: audience(a) for c, a in tab.get("reaudience", {}).items()}
        for lo, hi, label, t in blocks:
            report.append(f"  {fid} {tab['tab']} r{lo}-{hi} {label!r} @ {t}")
        done = set()
        lo_all, hi_all = min(b[0] for b in blocks), max(b[1] for b in blocks)
        for row in ws.ws.iter_rows(min_row=lo_all, max_row=hi_all):
            for cell in row:
                if cell.value in (None, "") or cell.coordinate in done or cell.coordinate in skip:
                    continue
                r0, r1, k0, k1 = ws.span(cell)
                cols = [c for c in who if k0 <= c <= k1]
                hit = [b for b in blocks if b[0] <= r1 and b[1] >= r0]
                if not cols or not hit:
                    continue
                done.add(cell.coordinate)
                items, loose = parse_cell(tab.get("rewrite", {}).get(cell.coordinate, str(cell.value)), tab.get("generic", False))
                if cell.comment:
                    c = re.split(r"\n\s*-{2,}|\n\t-", cell.comment.text)[0].strip()
                    loose.append(re.sub(r"\s*\n\s*", " ", c))
                if not items and loose:
                    notes_seen.append(f"{fid} {tab['tab']}!{cell.coordinate}: {loose}")
                    if not all(re.fullmatch(r"\(.*\)|.*\)|\(.*", x) for x in loose):  # skip "(^on LL)" style fragments
                        items = [dict(skill="note", note="", jobs=[], carry=False)]
                for b in hit:
                    for c in cols:
                        for span in times(b[3]):
                            for it in items:
                                add(moved.get(cell.coordinate, who[c]), it, span, b[2], f"{tab['tab']}!{cell.coordinate}", loose, tab["kind"])
                                if r0 in tab.get("maybe", ()):
                                    entries[-1]["maybe"] = True
    for m in f["manual"]:
        w, skills, t, label, note, carry = (*m, *[""] * (5 - len(m)), *([False] if len(m) < 6 else []))
        maybe = label.startswith("?")
        label = label.lstrip("?")
        for token in skills.split("+"):
            key = token.strip().lower() if token.strip().lower() in BY_KEY else find_skill(token.strip())[0]
            assert key, (fid, m, token)
            for span in times(t):
                add(audience(w), dict(skill=key, note=note, jobs=[], carry=carry), span, label, "notes")
                if maybe:
                    entries[-1]["maybe"] = True

    # Merge the same press listed for several columns (e.g. a shared cell) into one entry.
    entries.sort(key=lambda e: (e["t"], e["skill"], e["id"]))
    prov, kill = f.get("prev_end", {}), f.get("after_kill", {})
    data = dict(id=fid, name=f["name"], cfc=f["cfc"], territory=f["territory"], level=f["level"],
                phases=[dict(name=n, start=s, **({"afterPrev": prov[n]} if n in prov else {}), **({"afterKill": kill[n]} if n in kill else {})) for n, s in phases],
                timeline=tl, entries=entries)
    if fid in BRANCHES:
        data["branches"] = [dict(name=n, start=a, end=b, shift=s) for n, a, b, s in BRANCHES[fid]]
    text = "{\n" + ",\n".join(f'"{k}": ' + (json.dumps(v, ensure_ascii=False) if k not in ("timeline", "entries", "phases") else
           "[\n" + ",\n".join(json.dumps(x, ensure_ascii=False) for x in v) + "\n]") for k, v in data.items()) + "\n}\n"
    (OUT / f"{fid}.json").write_text(text, encoding="utf8", newline="\n")
    print(f"{fid}: {len(entries)} entries, {len(tl)} timeline rows")
    return report


if __name__ == "__main__":
    sheets, cb = pathlib.Path(sys.argv[1]), pathlib.Path(sys.argv[2])
    lines = []
    for fid, f in FIGHTS.items():
        lines += build(fid, f, sheets, cb)
    lines.append("== unmatched tokens")
    lines += [f"{n:4} {t}" for t, n in unmatched.most_common()]
    lines.append("== cells that only hold notes")
    lines += notes_seen
    if len(sys.argv) > 3:
        pathlib.Path(sys.argv[3]).write_text("\n".join(lines), encoding="utf8")
