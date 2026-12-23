"""Hand-checked mapping from sheet rows to timeline times. Times are cactbot timeline seconds.

A row time is t, (first_hit, last_hit), or a list of those. `who` maps sheet columns to an audience."""

PARTY8 = lambda mt, ot, sch, sge, whm, ast, m1, m2, r1, r2, *rest: {
    mt: "MT", ot: "OT", sch: "SCH", sge: "SGE", whm: "WHM", ast: "AST", m1: "M1", m2: "M2", r1: "R1", r2: "R2",
    **dict(rest)}
STD = PARTY8("C", "D", "E", "F", "G", "H", "I", "J", "K", "L", ("M", "Any"))
DSRC = PARTY8("C", "D", "E", "F", "G", "H", "I", "J", "K", "M", ("L", "FR"), ("N", "FC"), ("O", "Any"))
TOPC = PARTY8("C", "D", "E", "F", "G", "H", "I", "J", "K", "L", ("M", "FC"), ("N", "Any"))
IKUYA = PARTY8("D", "F", "L", "N", "H", "J", "P", "R", "T", "V", ("X", "Any"))
DMUC = PARTY8("F", "H", "N", "P", "J", "L", "R", "T", "V", "X", ("Z", "Any"))

FIGHTS = {}

# ----------------------------------------------------------------------------- UCOB
AM = {115: (2373.3, 2376.6), 117: (2405.0, 2409.4), 119: (2467.9, 2473.4), 121: (2517.6, 2524.2)}
MA = [2367.2, 2422.5, 2455.8, 2505.5, 2556.2]
Q4S, Q4 = [738.0, 745.0, 755.0], [738.0, 745.0, 755.0, 765.3, 775.3]
ST1, ST2 = [1608.1, 1661.3, 1711.3], [2008.1, 2061.3, 2111.3]
MF1 = [1814.1, 1914.1]
FIGHTS["ucob"] = dict(
    name="The Unending Coil of Bahamut (UCOB)", cfc=280, territory=733, level=70, zone="04-sb/ultimate/unending_coil_ultimate",
    phases=[("P1 Twintania", 0), ("P2 Nael", 399), ("P3 Bahamut Prime", 1000), ("P4 Adds", 1488), ("P5 Golden Bahamut", 2300)],
    prev_end={"P2 Nael": 399.1, "P3 Bahamut Prime": 1000.0},
    tabs=[
        dict(tab="Tank", kind="tank", generic=True, who={"C": "MT", "G": "OT"}, label="B", rows={
            12: 6.5, 14: 23.9, 16: 132.3, 18: 236.4, 20: 239.4, 22: 254.4,
            35: (419.1, 424.4), 37: 446.2, 39: (457.3, 460.5), 41: 471.3, 43: (493.2, 496.4), 45: 532.4,
            47: [(617.7, 625.1), (664.7, 675.1)], **AM}),
        dict(tab="Tank", kind="party", generic=True, who={"M": "MT", "Q": "OT"}, label="L", rows={
            12: 15.8, 14: 227.4, 37: 446.2, 39: 471.3, 41: Q4S, 64: 1053.6, 68: 1145.7, 72: (1268.5, 1276.5),
            95: MF1, 115: MA[0], 117: MA[1], 119: MA[2], 121: MA[3], 123: MA[4]},
            skip={"Q68", "Q72"}),  # Gigaflare only: timed in the manual list below
        dict(tab="Healer", kind="party", who={"C": "AST", "G": "WHM", "K": "SCH", "O": "SGE"}, label="B", rows={
            7: 15.8, 9: 227.4, 22: 407.5, 24: 446.2, 26: 471.3, 28: Q4, 41: (1008.3, 1013.3), 43: 1053.6,
            45: (1094.5, 1102.8), 47: (1145.7, 1153.8), 53: 1335.9, 70: ST1, 72: MF1, 74: ST2, 76: 2228.1,
            89: MA[0], 91: MA[1], 93: MA[2], 95: MA[3], 97: MA[4]},
            skip={"C45", "G45"}),
        dict(tab="DPS", kind="party", who={"C": "M1+M2", "F": "R2", "I": "R1", "L": "Any"}, label="B", rows={
            7: 15.8, 9: 227.4, 22: 407.5, 24: 446.2, 26: 471.3, 41: 1008.3, 43: 1070.0, 45: (1094.5, 1102.8), 47: 1153.8,
            49: 1216.8, 51: 1276.5, 70: ST1, 72: MF1, 74: ST2, 76: 2228.1, 89: MA[0], 91: MA[1], 93: MA[2], 95: MA[3], 97: MA[4]},
            # Feint/Addle 1/3/5 with a second melee on 2/4; ranged and Dismantle 1/4, per the sheet notes.
            skip={"F91", "F95", "I91", "I97", "L91", "L97"},
            reaudience={"C89": "M1", "C93": "M1", "C97": "M1", "C91": "M2", "C95": "M2"}),
    ],
    manual=[
        ("MT", "Short + Reprisal", 1022.3, "Flare Breath"), ("MT", "Invuln", 1030.3, "Flatten"), ("OT", "Buddy", 1030.3, "Flatten"),
        ("MT", "Rampart", (1062.0, 1070.0), "Flare Breath + Flatten (Quickmarch)"), ("MT", "Extra + Short", 1070.0, "Flatten (Quickmarch)"),
        ("OT", "Reprisal + Buddy", 1070.0, "Flatten (Quickmarch)"),
        ("MT", "Reprisal", 1102.8, "Gigaflare (Blackfire)"), ("OT", "Reprisal", (1111.8, 1115.8), "Triple Flare Breath (Blackfire)"),
        ("OT", "PartyMit", (1094.5, 1102.8), "Stack + Gigaflare (Blackfire)"),
        ("OT", "Big + Rampart + Extra + Short", (1111.8, 1115.8), "Triple Flare Breath (Blackfire)"),
        ("AST", "Collective Unconscious", 1085.5, "Thermionic Beam (Blackfire)"), ("WHM", "Plenary Indulgence", 1085.5, "Thermionic Beam (Blackfire)"),
        ("MT", "Short", 1144.7, "Tempest Wing (Fellruin)"), ("OT", "Short", 1144.7, "Tempest Wing (Fellruin)"),
        ("MT", "Rampart + Big", (1159.1, 1168.1), "Flare Breath + Flatten (Fellruin)"), ("MT", "Extra + Short", 1168.1, "Flatten (Fellruin)"),
        ("OT", "Reprisal", 1153.8, "Gigaflare (Fellruin)"),
        ("OT", "Reprisal", 1216.8, "Gigaflare (Heavensfall)"), ("OT", "PartyMit", (1211.8, 1216.8), "Fireball + Gigaflare (Heavensfall)"),
        ("MT", "Reprisal", (1225.8, 1229.8), "Triple Flare Breath (Heavensfall)"), ("OT", "KitchenSink", (1225.8, 1229.8), "Triple Flare Breath (Heavensfall)"),
        ("AST", "Collective Unconscious", (1211.8, 1216.8), "Fireball + Gigaflare (Heavensfall)"), ("WHM", "Plenary Indulgence", (1211.8, 1216.8), "Fireball + Gigaflare (Heavensfall)"),
        ("SCH", "Spreadlo", 1195.0, "Heavensfall initial hit"), ("SCH", "Succor + Fey Illumination + Soil", (1211.8, 1216.8), "Fireball + Gigaflare (Heavensfall)"),
        ("SGE", "ZoeShield", 1195.0, "Heavensfall initial hit"), ("SGE", "EukProg + Kerachole", (1211.8, 1216.8), "Fireball + Gigaflare (Heavensfall)"),
        ("AST", "Collective Unconscious", 1276.5, "Gigaflare (Tenstrike)"), ("WHM", "Plenary Indulgence", 1276.5, "Gigaflare (Tenstrike)"),
        ("SCH", "Succor", 1250.6, "Tenstrike dives"), ("SCH", "Soil", (1268.5, 1276.5), "Earth Shaker + Gigaflare (Tenstrike)"),
        ("SGE", "EukProg", 1250.6, "Tenstrike dives"), ("SGE", "Kerachole", (1268.5, 1276.5), "Earth Shaker + Gigaflare (Tenstrike)"),
        ("OT", "Reprisal", 1276.5, "Gigaflare (Tenstrike)"), ("OT", "Buddy", 1287.5, "Flatten (Tenstrike)"),
        ("MT", "Big + Short + Reprisal", (1287.5, 1290.5), "Flatten + Flare Breath (Tenstrike)"),
        ("MT", "TankLB3", 1337.8, "Grand Octet towers"), ("OT", "TankLB3", 1337.8, "Grand Octet towers"),
        ("MT", "Rampart + Reprisal + Extra + Short", (1513.1, 1516.3), "Plummet + Bahamut's Claw"),
        ("OT", "Rampart + Extra + Short", (1513.1, 1516.3), "Plummet + Bahamut's Claw"),
        ("MT", "Big + Short", [1822.2, 1922.2], "Death Sentence + Ravensbeak"), ("OT", "Big + Short", [1822.2, 1922.2], "Death Sentence + Ravensbeak"),
        ("OT", "Reprisal", MF1, "Megaflare"), ("MT", "Rampart + Short", 2215.2, "Death Sentence 2 + Ravensbeak 2"), ("OT", "Rampart + Short", 2215.2, "Death Sentence 2 + Ravensbeak 2"),
    ])

# ----------------------------------------------------------------------------- UWU
FIGHTS["uwu"] = dict(
    name="The Weapon's Refrain (UWU)", cfc=539, territory=777, level=70, zone="04-sb/ultimate/ultima_weapon_ultimate",
    phases=[("P1 Garuda", 0), ("P2 Ifrit", 300), ("P3 Titan", 600), ("P4 Magitek Bits", 800), ("P5 Ultima Weapon", 960)],
    tabs=[
        dict(tab="Garuda", kind="party", who=STD, label="B", rows={7: 11.4, 8: 27.6, 9: 42.2, 10: 51.5, 11: 57.6, 12: 63.0, 13: 76.8, 14: 99.8, 15: 125.0}),
        dict(tab="Ifrit", kind="party", who=STD, label="B", rows={7: 310.1, 9: 331.5, 10: 342.7, 11: (356.0, 362.0), 13: 409.6}),
        dict(tab="Titan", kind="party", who=STD, label="B", rows={7: 603.0, 8: 608.3, 9: 619.5, 10: 632.8, 11: (654.2, 661.9), 12: 686.3, 13: (708.0, 713.5), 14: 719.6, 15: 744.0}, skip={"C9", "D9", "C14"}),
        dict(tab="Magitek Bits", kind="party", who=STD, label="B", rows={7: 803.0, 8: 850.4}, skip={"G8"}),
        dict(tab="The Ultima Weapon", kind="party", who=STD, label="B", rows={
            7: 1004.0, 8: 1004.0, 9: 1017.4, 11: (1079.3, 1086.2), 12: 1089.3, 14: 1115.4, 15: 1118.6, 16: 1119.5, 17: 1136.0, 18: 1138.8,
            20: 1228.0, 21: 1233.2, 23: 1244.5, 24: 1254.7, 25: 1314.5, 26: 1334.5, 27: 1354.5}),
        dict(tab="Tank Mit", kind="tank", who={"C": "MT", "G": "OT"}, label="B", rows={
            5: 11.4, 6: 27.6, 7: 99.8, 8: 125.1, 17: (321.2, 328.4), 18: 356.0, 19: 362.0, 20: (433.6, 440.8), 29: 719.6, 30: 744.0,
            45: 1012.4, 46: 1094.5, 47: 1154.2, 48: 1209.8, 49: 1254.7}, skip={"C45", "C47", "G46"}),
    ],
    manual=[("MT", "Arm's Length", 318.3, "Vulcan Burst"), ("OT", "Arm's Length", 318.3, "Vulcan Burst"),
            ("MT", "KitchenSink", 619.5, "Rock Slide + Mountain Buster", "If the final Incinerate was skipped (WAR can invuln)"),
            ("OT", "KitchenSink", 619.5, "Rock Slide + Mountain Buster", "If you saw the final Incinerate")])

# ----------------------------------------------------------------------------- TEA
wave = lambda n: round(705.7 + 3.125 * n, 1)
FIGHTS["tea"] = dict(
    name="The Epic of Alexander (TEA)", cfc=694, territory=887, level=80, zone="05-shb/ultimate/the_epic_of_alexander",
    phases=[("P1 Living Liquid", 0), ("P2 Brute Justice + Cruise Chaser", 194), ("P3 Alexander Prime", 484), ("P4 Perfect Alexander", 840)],
    prev_end={"P2 Brute Justice + Cruise Chaser": 194.8, "P3 Alexander Prime": 484.5}, after_kill={"P3 Alexander Prime": 773.8},
    tabs=[
        dict(tab="LLBJCC", kind="party", who=STD, label="B", rows={
            12: 0.0, 14: 11.4, 16: 19.5, 18: 37.7, 20: (39.7, 50.3), 22: 56.7, 24: 69.8, 26: (81.1, 86.7), 28: 91.7, 30: 107.0, 32: 207.4,
            48: 226.1, 50: 238.3, 52: 262.5, 54: 277.3, 56: (288.6, 292.7), 58: 306.7, 60: 315.5, 62: 327.6, 64: 336.2, 66: 356.5, 68: 366.8, 70: 374.8, 72: 395.0}),
        dict(tab="Alex PrimePA", kind="party", who=STD, label="B", rows={
            11: 500.0, 13: (521.5, 528.8), 15: 581.0, 17: 598.3, 19: 610.9, 21: (616.0, 620.2), 23: 650.9, 25: 674.6, 27: (682.9, 690.0), 29: 705.7,
            31: wave(1), 33: wave(4), 35: wave(6), 37: wave(8), 39: 787.3,
            52: (938.6, 944.7), 54: (1008.0, 1013.3), 56: (1081.5, 1088.6), 58: (1106.8, 1112.1), 60: 1142.5, 62: (1152.6, 1157.9), 64: 1187.9}),
    ], manual=[])

# ----------------------------------------------------------------------------- DSR
DUO_DSR = {  # label (normalised) -> times inside each phase heading
    "P2": {"ascalon's might 1": (556.2, 559.4), "strength of the ward": (599.4, 604.0), "ascalon's might 2": (624.4, 627.7)},
    "P3": {"soul tether": 1084.0},
    "P5": {"ascalon's might 1": (3071.0, 3074.2), "ascalon's might 2": (3221.4, 3224.6)},
    "P6": {"wyrmsbreath 1": 3535.0, "hallowed wing 1": 3567.4, "hallowed wing 2": 3635.4, "wyrmsbreath 2": 3655.1, "cauterize": 3668.4},
    "P7": {"ahk morn 1": (4057.0, 4062.5), "ahk morn 2": (4135.6, 4142.2), "ahk morn 3": (4215.5, 4223.2)}}
FIGHTS["dsr"] = dict(
    name="Dragonsong's Reprise (DSR)", cfc=788, territory=968, level=90, zone="06-ew/ultimate/dragonsongs_reprise_ultimate",
    phases=[("P1 Vault Knights", 0), ("P2 Thordan", 540), ("P3 Nidhogg", 993), ("P4 Eyes", 1485), ("P4.5 Rewind", 1980), ("P5 Dark Thordan", 2980),
            ("P6 Double Dragons", 3500), ("P7 Dragon King", 3972)],
    prev_end={"P3 Nidhogg": 993.1, "P4 Eyes": 1485.6, "P4.5 Rewind": 1980.4, "P5 Dark Thordan": 2980.7, "P7 Dragon King": 3972.7},
    after_kill={"P1 Vault Knights": 495.9},
    tabs=[
        dict(tab="Vault Knights", kind="tank", who={"G": "MT", "H": "OT"}, label="D", rows={
            3: 10.0, 5: (25.3, 27.8), 6: 28.2, 8: 44.8, 9: 51.9, 11: 60.9, 13: 69.1, 14: 75.0, 15: 88.2, 17: 94.0, 18: 102.2, 20: 114.0,
            24: 535.9, 25: 513.0, 27: (523.8, 533.8)}),
        dict(tab="Thordan", kind="party", who=DSRC, label="B", rows={15: 598.1, 17: 611.0, 19: (652.2, 657.6), 21: 706.1, 23: 1002.3}),
        dict(tab="NidhoggEyes", kind="party", who=DSRC, label="B", rows={10: 1030.5, 12: 1052.0, 14: 1084.0, 1001: 1510.2, 1003: (1526.4, 1532.4), 1005: (1545.5, 1560.8), 1007: 1570.6}),
        dict(tab="RewindDark Thordan", kind="party", who=DSRC, label="B", rows={10: 2015.9, 12: 2021.0, 14: 2026.1, 16: 2031.1, 18: 2036.3,
            31: (3042.2, 3050.3), 33: 3057.4, 35: 3102.3, 37: 3208.1}, skip={"C12", "D12"}),
        dict(tab="Double Dragons", kind="party", who=DSRC, label="B", rows={11: 3535.0, 13: 3554.3, 15: (3593.2, 3607.2), 17: 3623.4, 19: 3655.1, 21: 3668.4}, skip={"I15"}),
        dict(tab="Dragon King Thordan", kind="party", who=DSRC, label="B", rows={11: 4015.8, 13: (4057.0, 4062.5), 15: (4083.9, 4091.8), 17: (4135.6, 4142.2), 19: (4162.6, 4170.5), 21: (4215.5, 4223.2)}),
        *[dict(tab=t, kind="duo", duo=d, table=DUO_DSR, last_row=71) for t, d in
          [("WARDRK", "WAR DRK"), ("WARGNB", "WAR GNB"), ("WARPLD", "WAR PLD"), ("GNBDRK", "GNB DRK"), ("GNBPLD", "GNB PLD"), ("PLDDRK", "PLD DRK")]],
    ],
    manual=[("MT", "PartyMit", 611.0, "Ancient Quaga", "Carry over from Strength of the Ward", True), ("OT", "PartyMit", 611.0, "Ancient Quaga", "Carry over from Strength of the Ward", True),
            ("R1", "PartyMit", 611.0, "Ancient Quaga", "Carry over from Strength of the Ward", True),
            ("M1", "Feint", 3635.4, "Hallowed Wings 2 (on Hraesvelgr)", "Optional"),
            ("M1", "Feint", 3218.3, "Heavenly Heel", "Late in the castbar")])

# ----------------------------------------------------------------------------- TOP
DUO_TOP = {
    "P1": {"prepull": 0.0, "diffuse wave cannon": (108.0, 116.0)},
    "P2": {"solar ray": 214.5, "autos after party synergy": 265.0, "tank tethers": 306.7},
    "P3": {"post-hello world": 446.0, "patch 1": 466.9, "patch 2": 487.9, "patch 3": 509.0, "patch 4": (527.5, 533.5), "critical error": 555.0, "monitors": 571.4},
    "P4": {},
    "P5": {"delta solar ray": (723.6, 726.8), "sigma solar ray": (805.2, 808.5), "omega solar ray": (894.3, 897.4), "omega autos": 918.0, "final buster": (976.8, 979.9)},
    "P6": {"cosmo memory": (1172.8, 1176.0), "cosmo dive 1": 1199.3, "wave cannon 1": 1244.3, "wave cannon 2": 1278.2, "cosmo dive 2": 1312.4}}
FIGHTS["top"] = dict(
    name="The Omega Protocol (TOP)", cfc=908, territory=1122, level=90, zone="06-ew/ultimate/the_omega_protocol",
    phases=[("P1 Beetle Omega", 0), ("P2 Omega-M/F", 198), ("P3 Final Omega", 400), ("P4 Blue Screen", 600), ("P5 Run: Dynamis", 700), ("P6 Alpha Omega", 1100)],
    prev_end={"P2 Omega-M/F": 198.9, "P3 Final Omega": 400.0, "P4 Blue Screen": 600.0},
    tabs=[
        dict(tab="Beetle", kind="party", who=TOPC, label="B", rows={18: (38.1, 56.1), 20: 81.3, 22: 81.3, 25: 87.3, 28: 93.3, 30: 99.3}),
        dict(tab="MF", kind="party", who=STD, label="B", rows={15: [309.7, 318.8]}),
        dict(tab="Final Omega", kind="party", who=TOPC, label="B", rows={11: 441.3, 13: (464.4, 466.9), 15: (485.4, 487.9), 17: (506.5, 509.0), 21: (527.5, 533.5), 23: 550.1,
            1010: (621.4, 626.7), 1012: 627.0, 1014: (631.5, 636.6), 1016: 636.8, 1018: (641.6, 646.7), 1020: 646.9, 1022: 661.6}, skip={"C23"}),
        dict(tab="Dynamis", kind="party", who=TOPC, label="B", rows={10: 740.0, 12: 774.0, 14: 821.7, 16: 852.4, 18: 910.7, 20: 945.6, 22: (961.6, 965.4), 24: (976.8, 979.9), 26: 998.5}),
        dict(tab="Alpha Omega", kind="party", who=TOPC, label="B", rows={11: 1167.8, 14: 1199.3, 17: (1236.0, 1238.0), 19: 1244.3, 21: (1269.9, 1271.9), 23: 1278.2, 25: 1312.4,
            27: (1335.6, 1343.7), 29: 1354.7, 31: 1366.7, 33: 1382.8}, skip={"C21", "I21", "C13"}),
        *[dict(tab=t, kind="duo", duo=d, ordered=o, table=DUO_TOP, last_row=1000) for t, d, o in
          [("WARDRK", "WAR DRK", True), ("WARGNB", "WAR GNB", True), ("WARPLD", "WAR PLD", True), ("GNBDRK", "GNB DRK", True), ("GNBPLD", "GNB PLD", False), ("PLDDRK", "PLD DRK", True)]],
        *[dict(tab="Weird Tank Combos", kind="duo", duo=d, ordered=True, table=DUO_TOP, last_row=1000, cols=c) for d, c in
          [("PLD WAR", ("B", "C", "G")), ("DRK WAR", ("L", "M", "Q")), ("GNB WAR", ("V", "W", "AA")),
           ("DRK PLD", ("AF", "AG", "AK")), ("DRK GNB", ("AP", "AQ", "AU"))]],
    ],
    manual=[("MT", "TankLB3", 1167.8, "Cosmo Memory", "3rd GCD. Priority: WAR > DRK > PLD"), ("OT", "TankLB3", 1167.8, "Cosmo Memory", "3rd GCD. Priority: WAR > DRK > PLD")])

# ----------------------------------------------------------------------------- FRU
FIGHTS["fru"] = dict(
    name="Futures Rewritten (FRU)", cfc=1006, territory=1238, level=100, zone="07-dt/ultimate/futures_rewritten",
    phases=[("P1 Fatebreaker", 0), ("P2 Usurper of Frost", 199), ("P3 Oracle of Darkness", 485), ("P4 Enter the Dragon", 675), ("P5 Pandora", 950)],
    prev_end={"P2 Usurper of Frost": 199.7, "P3 Oracle of Darkness": 488.8, "P4 Enter the Dragon": 675.3},
    tabs=[
        dict(tab="Fatebreaker (P1)", kind="party", who=IKUYA, label="B", rows={8: (14.6, 16.6), 12: (56.6, 58.6), 14: 86.0, 16: (105.5, 108.4), 18: (110.8, 113.3), 20: 121.3}),
        dict(tab="Usurper of Frost (P2)", kind="party", who=IKUYA, label="B", rows={8: (215.3, 219.4), 10: 235.9, 12: (255.5, 260.1), 14: 283.3, 16: (307.1, 317.2), 18: 323.3, 20: 332.7,
            22: 349.8, 24: (361.9, 370.8), 26: 390.1, 28: 500.0}),
        dict(tab="Oracle of Darkness (P3)", kind="party", who=IKUYA, label="B", rows={8: 532.4, 10: 544.2, 12: 554.3, 14: 564.3, 16: (580.1, 588.5), 18: (643.7, 652.8), 20: (658.2, 672.0)}),
        dict(tab="Enter the Dragon (P4)", kind="party", who=IKUYA, label="B", rows={8: 714.9, 10: 727.0, 12: (750.7, 754.6), 14: 776.3, 16: 794.3, 18: (833.3, 837.2), 20: 843.3}),
        dict(tab="Pandora (P5)", kind="party", who=IKUYA, label="B", rows={8: 1040.8, 10: 1067.8, 12: (1107.4, 1121.2), 14: 1141.7, 16: 1153.8, 18: 1180.7, 20: (1219.2, 1233.0), 22: 1244.3, 24: 1271.3}),
        dict(tab="Tank Mitigation (All Comps)", kind="tank", who={"D": "MT", "H": "OT"}, label="B", rows={
            8: 24.4, 10: 40.6, 12: 129.9, 14: 146.0, 26: (215.3, 219.4), 38: 596.8, 40: (646.0, 648.9), 52: (737.7, 741.0), 64: 1040.8, 66: (1086.0, 1089.9), 68: 1153.8, 70: (1203.0, 1206.9), 72: 1244.3}),
    ],
    manual=[("MT", "KitchenSink", (307.1, 317.2), "Mirror, Mirror", "Provoke during Hallowed Ray"),
            *[(w, sk, 760.8, "Morn Afah", "Carry over from Akh Morn", True) for w, sk in
              [("OT", "Reprisal + PartyMit"), ("M1", "Feint"), ("R2", "Addle"), ("WHM", "Temperance"), ("AST", "Neutral Sect")]],
            ("MT", "KitchenSink", 819.4, "Hallowed Wings (rewind)", "Before the rewind"),
            ("OT", "KitchenSink", 819.4, "Hallowed Wings (rewind)", "Before the rewind")])

# ----------------------------------------------------------------------------- DMU
CH, EX = "Prio:WAR>DRK>GNB>PLD", "Prio:PLD>GNB>DRK>WAR"
FIGHTS["dmu"] = dict(
    name="Dancing Mad (DMU)", cfc=1094, territory=1363, level=100, zone="07-dt/ultimate/dancing_mad",
    phases=[("P1 Kefka", 0), ("P2 Forsaken Kefka", 297), ("P3 Chaos & Exdeath", 594), ("P4 Kefka Says", 1085), ("P5 Kefka Reimagined", 1355)],
    prev_end={"P2 Forsaken Kefka": 297.3, "P3 Chaos & Exdeath": 594.6, "P4 Kefka Says": 1085.5},
    tabs=[
        dict(tab="P1 | Kefka", kind="party", who=DMUC, label="B", rows={8: 37.4, 10: 42.5, 12: 49.6, 14: 62.7, 16: 87.2, 18: 105.8, 20: 118.1, 22: 132.4, 24: 170.6, 26: 173.4, 28: 186.3}),
        dict(tab="P2 | Forsaken Kefka", kind="party", who=DMUC, label="B", rows={8: 320.1, 10: 335.3, 12: 349.1, 14: 358.4, 16: 369.4, 18: 379.4, 20: 390.5, 22: 400.5, 24: 411.4, 26: 421.4, 28: 441.1, 30: 469.5, 32: 476.7}),
        dict(tab="P3 | Chaos & Exdeath", kind="party", who=DMUC, label="B", rows={8: 662.9, 10: 683.0, 12: (691.3, 694.3), 14: 710.0, 16: 720.1, 18: 727.4, 20: 731.3, 22: 757.7, 26: 772.0, 28: 790.8, 30: 821.2,
            32: 828.7, 34: 833.8, 36: 838.9, 38: (849.8, 852.8), 40: 863.0, 42: 889.2, 44: (918.3, 923.8)}),
        dict(tab="P4 | Kefka Says", kind="party", who=DMUC, label="B", rows={8: 1113.9, 10: 1118.9, 12: 1128.7, 14: 1133.7, 16: 1143.6, 18: 1155.7, 20: 1164.5, 22: 1182.5, 24: 1189.4, 26: [1221.7, 1362.0]}),
        dict(tab="P5 | Kefka Reimagined", kind="party", who=DMUC, label="B", rows={8: (1401.3, 1403.6), 10: (1406.2, 1412.5), 12: (1419.0, 1422.0), 14: (1431.0, 1435.1), 16: (1443.2, 1446.3), 18: (1461.8, 1473.8),
            20: (1483.2, 1485.5), 22: (1488.1, 1491.3), 24: 1514.7, 26: (1523.0, 1527.1), 28: (1535.2, 1541.4), 32: 1552.7, 34: 1558.7, 36: 1560.9, 38: 1565.9, 40: 1569.0, 42: 1574.0, 44: 1577.2, 46: 1582.2}),
        dict(tab="Omnitank", kind="tank", who={"E": "MT", "I": "OT"}, label="B", rows={8: (15.6, 18.7), 10: (65.8, 69.8), 12: (97.1, 100.2), 14: (135.6, 139.7), 27: 320.1, 29: (459.4, 469.5), 31: 476.7, 71: 1102.0}),
        dict(tab="Omnitank", kind="tank", who={"E": CH, "I": EX}, label="B", rows={47: (749.7, 752.7), 51: (808.5, 811.5), 55: 903.8, 83: (1406.2, 1412.5), 85: (1431.0, 1434.2), 87: 1438.6, 89: (1443.2, 1446.3),
            91: (1488.1, 1491.3), 93: (1523.0, 1526.2), 95: 1530.6, 97: 1535.2, 99: 1538.3, 101: 1541.4}),
        # "First hit" / "Second hit" busters differ by column.
        dict(tab="Omnitank", kind="tank", who={"E": CH}, label="B", rows={45: 691.3, 49: 769.9, 53: 852.8}),
        dict(tab="Omnitank", kind="tank", who={"I": EX}, label="B", rows={45: 694.3, 49: 766.9, 53: 849.8}),
    ], manual=[])
