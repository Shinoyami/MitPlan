# MitPlan

MitPlan tells you which mitigation to press, and when, in UCoB, UWU, TEA, DSR, TOP, FRU and DMU.

## How it works

- **One press, many hits.** A callout shows at the last moment that still covers every hit the skill can reach.
  Reprisal (15 s) for hits at 2:00, 2:05 and 2:10 is called at 1:55, give or take a second to react.
  A press for a single hit shows 10 s before it at most; you can change that in the settings.
- **Phases.** Every phase has its own clock. It starts when the game shows that the phase has started (a cast, an
  ability, a line of dialogue, or the boss leaving and the next one appearing), so kill time does not shift later callouts.
  Casts inside the phase keep the clock exact.
- **Tanks.** Party mits and personal mits are listed and shown apart. Where the sheet has an omnitank plan it is used;
  otherwise the plan of your job and your co-tank's job is.
- **Popup.** Entering a supported fight asks for your job and role, and for tanks the co-tank's job. The answers are
  filled in from the party when possible.
- **Editing.** Change, add or delete any mitigation in the main window. Changes are stored on top of the sheet's plan,
  so one entry or the whole plan can be put back. Plans can be copied and pasted between players.
- **Look.** Callouts can show the skill icon, the skill name, the description and the countdown in any combination.
- **Test.** "Test this phase" plays the callouts outside of combat.

A press that is still on cooldown from an earlier one in the same phase is marked in the list and not called out.

## Commands

- `/mitplan` opens the main window
- `/mitplan p` opens the job and role popup
- `/mitplan tl` shows or hides the mechanic timeline

MitPlan Recorder can send its recordings here; they arrive as custom plans.

## Code

- `Core` has the rules: schedule, clock, callouts, plan format. It does not use Dalamud and is tested in `tests/MitPlan.Tests`
  (`dotnet test`).
- `Game` reads the fight, `Ui` draws.
- `Data/*.json` are the plans. `tools/mitplan-data/build_data.py` builds them from exported sheets and cactbot timelines;
  `Data/skills.json` is written by hand.

## Credits

Plans come from the community mitigation sheets for each fight. Fight timelines and sync points are adapted from
[cactbot](https://github.com/OverlayPlugin/cactbot), Copyright the cactbot authors, under the
[Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0); they were converted to JSON and split by phase.
