# MitPlan

MitPlan tells you which mitigation to press, and when, in UCoB, UWU, TEA, DSR, TOP, FRU, DMU and M9S to M12S.

## Install

1. Open Dalamud Settings with `/xlsettings` and go to the **Experimental** tab.
2. Add this custom plugin repository:

   `https://raw.githubusercontent.com/Shinoyami/DalamudPlugins/main/pluginmaster.json`

3. Save, open `/xlplugins` and install **MitPlan**.

## How it works

- **One press, many hits.** A callout shows at the last moment that still covers every hit the skill can reach.
  Reprisal (15 s) for hits at 2:00, 2:05 and 2:10 is called at 1:55, give or take a second to react.
  A press for a single hit shows 10 s before it at most; you can change that in the settings.
- **Phases.** Every phase has its own clock, so kill time does not shift later callouts. A phase starts when the
  boss before it leaves (where the gap to the next one is fixed) and is confirmed when its own boss, known by id, can be
  targeted. Casts, abilities and dialogue then keep the clock exact. DSR and M12S pulled from the checkpoint start in phase 2.
- **Tanks.** Party mits and personal mits are listed and shown apart. Where the sheet has an omnitank plan it is used;
  otherwise the plan of your job and your co-tank's job is.
- **Random orders.** Where the fight picks an order, the callouts follow what the boss casts (Spread or Amp first in M9S).
  Where it picks a player, both get the callout with the condition in its name (Red Hot or Deep Blue in M10S).
- **Popup.** Entering a supported fight asks for your job and role, and for tanks the co-tank's job. The answers are
  filled in from the party when possible.
- **Editing.** Official plans cannot be changed. Press "Make a copy" on any plan, give it a name, and change the copy as you like.
  Plans can also be copied as text and pasted between players.
- **Look.** Callouts can show the skill icon, the skill name, the description and the countdown in any combination.
- **Test.** "Test this phase" plays the callouts outside of combat.

## Plans

"Current Plan" shows the plan that is playing. "Mit Plan List" has all of them:

- **My Plans.** Your own, for any fight. See below.
- **Official Mit Plan.** The ones that come with MitPlan. They cannot be changed, but "Make a copy" gives you your own version that can.
- **Community Mit Plan.** The ones players shared. "Make a copy" saves one to My Plans, no account needed.

When you enter a fight, MitPlan changes to its official plan. To use your own instead, press "Use as priority" on it in My Plans. You can still pick any other
plan once you are inside.

To share a plan, press "Upload to community" in My Plans. No account is needed, and your name is optional. The plan is public and in the
list about a minute later. You can upload one plan a day for each fight, change an uploaded one at any time with "Update my uploaded plan", and delete it in the community list.
Vote for other plans with the arrows, and sort them by votes, downloads or date. Making a copy counts as a download, once for each player. MitPlan makes a random key to know your uploads, votes and downloads by, so they are
lost if you delete its settings. Plans are kept in [MitPlanCommunity](https://github.com/Shinoyami/MitPlanCommunity).

### Your own plan

My Plans adds a fight MitPlan does not have, or your own plan for one it has. Everything in it also works inside a duty and during a pull:

1. Write a name in My Plans and press "New plan". It opens right away, and "Edit" in the list opens it again.
2. Press "Select the fight ID", click a fight and press Save. Every fight you enter is saved in that list, and you can search all others.
   From then on the plan is used whenever you enter that fight. If the fight also has an official plan, press "Use as priority" to use yours.
3. Write the plan in the plugin, or fill it from a sheet: under "Mit sheet", open the
   [preset](https://docs.google.com/spreadsheets/d/1QbOP9eVYx2NPoiG_qFn-ni-81Uwux69X4tbCo4HBERs/), make a copy and write in the mechanics, their times and the mits.
   Then paste the link of your copy, shared with anyone who has the link, or choose the .xlsx file from your PC.

What else there is:

- **Sheet.** Every fight has its own sheet: "Party mits" and "Personal mits", with a column for every job and a row for every
  mechanic. Click a cell to pick skills, and say who they are for (MT, D1, only with a PLD co-tank...). It is saved right away.
- **Timeline.** Use a logged pull, pick a timeline from cactbot's or BMR's GitHub, paste a cactbot timeline or lines such as `0:45 Raidwide`, or add rows by hand.
- **Open timeline.** Turn on logging and pull the boss. This button then opens every cast, hit and enemy of that pull in a window. Press Sync on a
  line and pick the part of your plan it belongs to, or the phase that starts with it. It needs nothing from cactbot or BossMod, so it works for
  new fights. Only parts of the plan within 2 minutes are offered, and in the fight the same action only counts around that time.
- **Separate phase.** Press it in Party mits or Personal mits, then click the mechanic the new phase begins with. It and everything below it become a new phase with a tab of
  its own. Then you have to pick what the phase begins with in a logged pull, so it always starts at the right moment.
- **Phases.** Give each one its start and its boss. Without a boss or other syncs the clock only counts from the pull.
- **Mit sheet.** The preset is read exactly, and any other planner can be read too. Write one skill per line, such as `Reprisal`, `Reprisal (WAR)` or `Feint: after the stack`.
  Its columns can be roles (MT, OT, Regen Healer, Shield Healer, M1, M2, Physical Ranged, Caster) or jobs.
  Nicknames such as "Invul", "Big CD", "Spreadlo" or "Adlo + Deploy" work too. Under a role, every job gets its own skill of the same
  group: "Divine Veil" is Shake It Off for a warrior and "Sacred Soil" is Kerachole for a sage, unless it says `Divine Veil (PLD)`. In other
  layouts each row is matched to the timeline by name. Yellow rows are guesses and red ones have no time yet.

### Logging

"Start logging" (or `/mitplan log`) writes down what the enemies do in every pull, until you stop it. It is off
by default. Players are not logged. The files are in `pluginConfigs/MitPlan/pulls`, at most 60 for each duty.

The **Timelines** tab lists every recorded pull. Press Copy, click the first cell below "Phase" in your copy of the preset (A4) and paste.
That fills in Phase, Time, Last hit and Mechanic, so only the mits are left to add. It works in both the Party mits and the Personal mits tab.

No pull yet? The same tab can pick a timeline from cactbot's GitHub or from BossMod Reborn's (BMR) and copies it in the same format.
BMR has no timeline files, so MitPlan adds up the seconds between the steps of its encounter modules. Those can be
some seconds off late in a phase, and BMR does not know when a phase begins, so the start of each phase is a guess. If a fight can go in more than one order, you get the first one.

The game does not contain a fight's timeline, only the names of its duties and actions, so the first timeline of a new fight has to
come from a pull.

MitPlan only goes online for the cactbot timeline, BMR timeline or sheet you ask for, and for the community plans when you open that tab. It uploads a plan or a vote only when you press the button for it.

A press that is still on cooldown from an earlier one in the same phase is marked in the list and not called out.

## Commands

- `/mitplan` opens the main window
- `/mitplan p` opens the job and role popup
- `/mitplan tl` shows or hides the mechanic timeline
- `/mitplan log` starts or stops logging

## Code

- `MitPlan/Core` has the rules: schedule, clock, callouts, plan format. It does not use Dalamud and is tested in `tests/MitPlan.Tests`
  (`dotnet test`).
- `MitPlan/Game` reads the fight, `MitPlan/Ui` draws.
- `MitPlan/Data/*.json` are the plans. `tools/mitplan-data/build_data.py` builds them from exported sheets and cactbot timelines;
  `MitPlan/Data/skills.json` is written by hand.

## Credits

Plans come from the community mitigation sheets for each fight. M12S follows Ikuya Kirishima's sheet; M9S to M11S follow
Silacy Alaseia's, with Sage skills matched to its Scholar column and tank mits added by hand. Fight timelines and sync points are adapted from
[cactbot](https://github.com/OverlayPlugin/cactbot), Copyright the cactbot authors, under the
[Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0); they were converted to JSON and split by phase.

Boss ids and the gaps between phases were checked against [BossMod](https://github.com/awgil/ffxiv_bossmod)'s encounter
modules (BSD 3-Clause, Copyright Andrew Gilewsky).

Timelines picked from BMR are read from [BossMod Reborn](https://github.com/FFXIV-CombatReborn/BossmodReborn) (BSD 3-Clause, Copyright
Andrew Gilewsky) when you ask for them. None of its code is in MitPlan.
