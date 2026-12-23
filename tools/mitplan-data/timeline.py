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
    # Pure of Heart ends a little before the spear can be hit. In P7 the eyes' Resentment comes 17 s before Shockwave.
    "dsr": {"drop_from": 3809.4, "drop_to": 3999.9, "add": [
        dict(t=2036.4, name="--untargetable--"),
        dict(t=3983.0, name="Resentment", type="Ability", ids=["717A"], before=300, after=5)]},
    "fru": {"window": [(210.3, "9CFF", 210, 5)]},
    "dmu": {"window": [(320.1, "C24C", 320, 5), (1095.0, "C2DC", 500, 10)]},
}

# Which enemy becoming targetable opens each phase: (time, base ids, how far ahead of that time it may come).
# Ids are facts of the game, cross-checked with BossMod's encounter modules (BSD-3, awgil/ffxiv_bossmod).
BOSSES = {
    "ucob": [(421.1, ["1FE1"], 421), (1016.3, ["1FE8"], 600), (1505.1, ["1FDF"], 480), (2361.2, ["1FE8"], 850)],
    # Garuda needs none: the pull itself starts her phase.
    "uwu": [(307.1, ["221A"], 307), (605.3, ["2217"], 295), (802.0, ["221C"], 195), (1000.0, ["221E"], 195)],
    "tea": [(229.1, ["2C4C", "2C4E"], 229), (511.4, ["2C53"], 280), (845.4, ["2C55"], 330)],
    # 541.6 is also where a pull from the checkpoint starts: Thordan's first cast comes 8.4 s later either way.
    "dsr": [(541.6, ["313C"], 541.6), (1002.3, ["313D"], 460), (1502.9, ["3141", "3142"], 495), (2000.3, ["313B"], 490),
            (2995.9, ["3143"], 990), (3517.3, ["3144", "3145"], 500), (4024.8, ["3148"], 500)],
    "top": [(202.3, ["3D60", "3D61"], 202), (432.3, ["3D65"], 230), (715.6, ["3D68"], 110), (1154.7, ["3D6D"], 440)],
    "fru": [(204.1, ["459F"], 204), (514.3, ["45A7"], 300), (680.8, ["45A9"], 160), (1029.6, ["45AF"], 340)],
    "dmu": [(307.6, ["4C32"], 307), (640.3, ["4C34", "4C35"], 330), (1089.9, ["482B"], 440), (1393.0, ["4C37"], 300)],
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
    for t, ids, before in BOSSES.get(fight, []):
        row = next((r for r in rows if abs(r["t"] - t) < 0.3 and "targetable" in r["name"] and "untarg" not in r["name"]
                    and "type" not in r), None)
        if row is None:
            rows.append(row := dict(name="--targetable--"))
        row.update(t=t, type="Target", ids=ids, before=before, after=10)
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
