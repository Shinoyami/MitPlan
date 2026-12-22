"""Turns a cactbot raidboss timeline (Apache-2.0, OverlayPlugin/cactbot) into MitPlan anchors."""
import re

# Extra or widened anchors. cactbot can rely on network lines the plugin does not read
# (map effects, director updates, head markers), so these fall back to casts it can see.
PATCHES = {
    "uwu": {"drop_from": 1300.0, "drop_to": 1599.9, "add": [
        # The three finale primals come in random order, so track them as 1st / 2nd / 3rd.
        dict(t=1300.0, name="Primal 1", type="Ability", ids=["2CD3", "2CD4", "2CD5"], before=24, after=5),
        dict(t=1320.0, name="Primal 2", type="Ability", ids=["2CD3", "2CD4", "2CD5"], before=10, after=8),
        dict(t=1340.0, name="Primal 3", type="Ability", ids=["2CD3", "2CD4", "2CD5"], before=10, after=8)]},
    "ucob": {"window": [(617.7, "26C1", 80, 5), (948.3, "26B6", 330, 5), (1814.1, "26BA", 300, 10),
                        (2228.1, "26BA", 390, 10)]},
    "fru": {"window": [(210.3, "9CFF", 210, 5)]},
    "dmu": {"window": [(320.1, "C24C", 320, 5), (1095.0, "C2DC", 500, 10)]},
}


def expand(pattern):
    m = re.search(r"\[([0-9A-F]+)\]", pattern)
    if not m:
        return [pattern]
    return [y for c in m.group(1) for y in expand(pattern[:m.start()] + c + pattern[m.end():])]


def parse(path, fight):
    rows, labels = [], {}
    for raw in open(path, encoding="utf8"):
        line = raw.strip()
        m = re.match(r'^(\d+(?:\.\d+)?)\s+(.*)$', line)
        if not m:
            continue
        t, rest = float(m.group(1)), m.group(2)
        lm = re.match(r'label "([^"]+)"', rest)
        if lm:
            labels[lm.group(1)] = t
            continue
        nm = re.match(r'"([^"]*)"\s*(.*)$', rest)
        if not nm:
            continue
        name, rest = nm.groups()
        e = dict(t=t, name=name)
        d = re.search(r'\bduration (\d+(?:\.\d+)?)', rest)
        if d:
            e["dur"] = float(d.group(1))
        j = re.search(r'\b(force)?jump (?:"([^"]+)"|(\d+(?:\.\d+)?))', rest)
        if j:
            e["jump"] = j.group(2) or float(j.group(3))
            e["force"] = bool(j.group(1))
        s = re.match(r'(Ability|StartsUsing|NpcYell|BattleTalk2|GainsEffect|InCombat|CombatantMemory) \{(.*)\}', rest)
        if s:
            kind, body = s.groups()
            field = {"Ability": "id", "StartsUsing": "id", "NpcYell": "npcYellId",
                     "BattleTalk2": "instanceContentTextId", "GainsEffect": "effectId"}.get(kind)
            ids = []
            if field:
                v = re.search(field + r""":\s*(\[[^\]]*["'][^\]]*\](?=\s*[,}]|\s*$)|"[^"]*"|'[^']*')""", body)
                ids = [y for x in re.findall(r"""["']([^"']+)["']""", v.group(1)) for y in expand(x)]
            if kind == "CombatantMemory":
                ids = re.findall(r"value: '([0-9A-F]+)'", body)
            e["type"] = {"BattleTalk2": "Dialogue", "CombatantMemory": "Spawn", "StartsUsing": "Cast",
                         "GainsEffect": "Status", "NpcYell": "Yell"}.get(kind, kind)
            e["ids"] = sorted(set(ids))
            w = re.search(r'\bwindow (\d+(?:\.\d+)?)(?:,(\d+(?:\.\d+)?))?', rest)
            before = after = 2.5
            if w:
                before = float(w.group(1))
                after = float(w.group(2)) if w.group(2) else before
                if not w.group(2):
                    before = after = before / 2
            e["before"], e["after"] = before, after
        rows.append(e)
    patch = PATCHES.get(fight, {})
    if "drop_from" in patch:
        rows = [r for r in rows if not patch["drop_from"] <= r["t"] <= patch["drop_to"]]
    rows += [dict(x) for x in patch.get("add", [])]
    for t, i, b, a in patch.get("window", []):
        hit = [r for r in rows if r["t"] == t and i in r.get("ids", [])]
        assert hit, (fight, t, i)
        hit[0]["before"], hit[0]["after"] = b, a
    out = []
    for r in rows:
        if isinstance(r.get("jump"), str):
            r["jump"] = labels[r["jump"]]
        # Enrage side-timelines carry no mitigation; staying put keeps the next phase anchor reachable.
        if r["t"] >= 10000 or r.get("jump", 0) >= 10000:
            continue
        if r.get("type") == "InCombat":
            continue
        if r["name"] == "--sync--" and "type" not in r and "jump" not in r:
            continue
        out.append(r)
    out.sort(key=lambda r: r["t"])
    return out
