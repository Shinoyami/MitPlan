using System;
using System.Linq;
using Dalamud.Bindings.ImGui;

namespace MitPlan.Ui;

/// <summary>Asks for the name of a new plan or a copy.</summary>
public sealed class NamePopup(Configuration config)
{
    private Action<string>? save;
    private string title = "", about = "", name = "";
    private bool open;

    /// <param name="then">Gets the name once the player saves it.</param>
    public void Ask(string title, string about, string name, Action<string> then) => (this.title, this.about, this.name, save, open) = (title, about, name, then, true);

    /// <param name="then">Makes the copy, with the name the player gave it.</param>
    public void AskCopy(string plan, Action<string> then)
    {
        var taken = config.CustomPlans.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var free = $"{plan} (copy)";
        for (var i = 2; taken.Contains(free); i++)
            free = $"{plan} (copy {i})";
        Ask("Make a copy", $"Of {plan}. It is saved in My Plans, where you can change it.", free, then);
    }

    /// <summary>Call once a frame, outside of any table.</summary>
    public void Draw()
    {
        if (open)
            ImGui.OpenPopup("##name");
        if (!ImGui.BeginPopup("##name"))
        {
            open = false;
            return;
        }
        Widgets.Header(title);
        Widgets.Text(Widgets.Dim, about);
        if (open)
            ImGui.SetKeyboardFocusHere();
        open = false;
        ImGui.SetNextItemWidth(Widgets.Px(320));
        var enter = ImGui.InputTextWithHint("##text", "Write a name", ref name, 80, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
        var ok = name.Trim().Length > 0;
        ImGui.BeginDisabled(!ok);
        var done = ImGui.Button("Save") || (enter && ok);
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Cancel") || done)
            ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
        if (done)
            save?.Invoke(name.Trim());
    }
}

/// <summary>Asks before something is deleted.</summary>
public sealed class DeletePopup
{
    private Action? delete;
    private string title = "", about = "";
    private bool open;

    public void Ask(string title, string about, Action then) => (this.title, this.about, delete, open) = (title, about, then, true);

    /// <summary>Call once a frame, outside of any table.</summary>
    public void Draw()
    {
        if (open)
            ImGui.OpenPopup("##delete");
        open = false;
        if (!ImGui.BeginPopup("##delete"))
            return;
        Widgets.Header(title);
        ImGui.TextUnformatted(about);
        var done = ImGui.Button("Delete");
        ImGui.SameLine();
        if (ImGui.Button("Cancel") || done)
            ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
        if (done)
            delete?.Invoke();
    }
}
