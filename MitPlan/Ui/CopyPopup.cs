using System;
using System.Linq;
using Dalamud.Bindings.ImGui;

namespace MitPlan.Ui;

/// <summary>Asks for the name of a copy of a plan.</summary>
public sealed class CopyPopup(Configuration config)
{
    private Action<string>? save;
    private string of = "", name = "";
    private bool open;

    /// <param name="then">Makes the copy, with the name the player gave it.</param>
    public void Ask(string plan, Action<string> then)
    {
        (of, save, open) = (plan, then, true);
        var taken = config.CustomPlans.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        name = $"{plan} (copy)";
        for (var i = 2; taken.Contains(name); i++)
            name = $"{plan} (copy {i})";
    }

    /// <summary>Call once a frame, outside of any table.</summary>
    public void Draw()
    {
        if (open)
            ImGui.OpenPopup("##copy");
        if (!ImGui.BeginPopup("##copy"))
        {
            open = false;
            return;
        }
        Widgets.Header("Make a copy");
        Widgets.Text(Widgets.Dim, $"Of {of}. It is saved in My Plans, where you can change it.");
        if (open)
            ImGui.SetKeyboardFocusHere();
        open = false;
        ImGui.SetNextItemWidth(Widgets.Px(320));
        var enter = ImGui.InputTextWithHint("##name", "Name of the copy", ref name, 80, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
        var ok = name.Trim().Length > 0;
        ImGui.BeginDisabled(!ok);
        var done = ImGui.Button("Save") || (enter && ok);
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
            ImGui.CloseCurrentPopup();
        if (done)
            ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
        if (done)
            save?.Invoke(name.Trim());
    }
}
