using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using MitPlan.Core;
using MitPlan.Game;

namespace MitPlan.Ui;

/// <summary>The popup on entering a fight: job, role and co-tank.</summary>
public sealed class SetupWindow : Window
{
    private readonly Session session;
    private readonly IObjectTable objects;
    private bool touched;

    public SetupWindow(Session session, IObjectTable objects)
        : base("MitPlan encounter setup##MitPlanSetup", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse)
    {
        (this.session, this.objects) = (session, objects);
        PositionCondition = ImGuiCond.FirstUseEver;
        Position = new Vector2(500, 300);
    }

    public override void OnOpen() => touched = false;

    public override void Draw()
    {
        // Party members keep loading in after the popup opens, so the guess is refreshed until the player picks something.
        if (!touched)
            Guess();
        ImGui.TextUnformatted(session.Plan.Name);
        Widgets.Text(Widgets.Dim, "Choose the job and role MitPlan should use for this fight.");
        ImGui.Separator();
        var player = session.Player;
        if (Widgets.PickPlayer(ref player, session.Plan))
        {
            touched = true;
            session.SetPlayer(player);
        }
        if (Jobs.IsTank(player.Job))
        {
            var mine = Schedule.EntriesFor(session.Plan, session.Book, player);
            var omni = mine.Any(x => x.Set == "tank");
            var duo = mine.Any(x => x.Set == "duo");
            Widgets.Text(Widgets.Dim, (omni, duo) switch
            {
                (true, false) => "Personal mits: omnitank plan (same for every tank pair).",
                (false, true) => $"Personal mits: {player.Job} + {player.CoTank} plan.",
                (true, true) => $"Personal mits: omnitank plan where there is one, {player.Job} + {player.CoTank} plan for the rest.",
                _ => "This plan has no personal tank mits.",
            });
        }
        ImGui.Spacing();
        if (ImGui.Button("Confirm and close", new Vector2(Widgets.Px(160), 0)))
            IsOpen = false;
    }

    private void Guess()
    {
        var me = objects.LocalPlayer;
        var job = me?.ClassJob.ValueNullable?.Abbreviation.ExtractText();
        if (me is null || job is null || !Jobs.All.Contains(job))
            return;
        var now = session.Player;
        var co = !Jobs.IsTank(job) ? null : objects.PlayerObjects.OfType<Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter>()
            .Where(x => x.GameObjectId != me.GameObjectId)
            .Select(x => x.ClassJob.ValueNullable?.Abbreviation.ExtractText())
            .FirstOrDefault(x => x != null && x != job && Jobs.IsTank(x));
        var guess = new Player(job, now.Slot, co ?? now.CoTank).Normalised();
        if (guess != now)
            session.SetPlayer(guess);
    }
}
