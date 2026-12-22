using System;
using FFXIVClientStructs.FFXIV.Client.Game;
using MitPlan.Core;

namespace MitPlan.Game;

public static class Cooldown
{
    /// <summary>Seconds until the skill can be pressed, from the game itself.</summary>
    public static unsafe float Of(Skill skill)
    {
        if (skill.Def.Text)
            return 0;
        var actions = ActionManager.Instance();
        if (actions == null || !actions->IsRecastTimerActive(ActionType.Action, skill.ActionId))
            return 0;
        // With charges the timer spans all of them, and the first is ready after its share.
        var charges = Math.Max(1, (int)ActionManager.GetMaxCharges(skill.ActionId, 0));
        var one = actions->GetRecastTime(ActionType.Action, skill.ActionId) / charges;
        // The global cooldown is not worth a warning.
        return one < 4 ? 0 : one - actions->GetRecastTimeElapsed(ActionType.Action, skill.ActionId);
    }
}
