using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using MitPlan.Core;

namespace MitPlan.Ui;

public static class Widgets
{
    public static readonly Vector4 Soon = new(1, 0.78f, 0.2f, 1), Now = new(1, 0.42f, 0.25f, 1), Dim = new(0.65f, 0.65f, 0.65f, 1),
        Good = new(0.45f, 0.9f, 0.5f, 1);

    /// <summary>A width that follows the interface scale.</summary>
    public static float Px(float width) => width * ImGui.GetFontSize() / 13;

    public static bool Pick(string label, IReadOnlyList<string> values, ref string selected, Func<string, string>? name = null, float width = 280)
    {
        var changed = false;
        ImGui.SetNextItemWidth(Px(width));
        if (!ImGui.BeginCombo(label, name?.Invoke(selected) ?? selected))
            return false;
        foreach (var value in values)
        {
            if (ImGui.Selectable($"{name?.Invoke(value) ?? value}##{value}", value == selected) && value != selected)
            {
                selected = value;
                changed = true;
            }
            if (value == selected)
                ImGui.SetItemDefaultFocus();
        }
        ImGui.EndCombo();
        return changed;
    }

    /// <summary>Job, role and co-tank pickers, shared by the popup and the main window.</summary>
    public static bool PickPlayer(ref Player player, PlanData plan)
    {
        string job = player.Job, slot = player.Slot, co = player.CoTank;
        var changed = Pick("Job", Jobs.All, ref job);
        player = new Player(job, slot, co).Normalised();
        (slot, co) = (player.Slot, player.CoTank);
        changed |= Pick("Role", Jobs.Slots(job), ref slot, Jobs.SlotName);
        if (Jobs.IsTank(job))
        {
            changed |= Pick(slot == "MT" ? "Co-tank job (OT)" : "Co-tank job (MT)", Array.FindAll(Jobs.Tanks, x => x != job), ref co);
        }
        player = new Player(job, slot, co).Normalised();
        if (player.Slot is "FR" or "FC" && !plan.HasSlot(player.Slot))
            Text(Dim, player.Slot == "FC"
                ? "This sheet has no fake melee column: you get D2's plan with Addle instead of Feint."
                : "This sheet has no double ranged column: only the shared extras are shown.");
        return changed;
    }

    public static string Clock(double seconds)
    {
        var sign = seconds < 0 ? "-" : "";
        seconds = Math.Abs(seconds);
        var tenths = Math.Round(seconds * 10) / 10;
        var rest = tenths % 60;
        return sign + (int)(tenths / 60) + ":" + rest.ToString(rest % 1 == 0 ? "00" : "00.0", CultureInfo.InvariantCulture);
    }

    /// <summary>Reads "1:22", "1:22.5" or plain seconds.</summary>
    public static bool TryClock(string text, out double seconds)
    {
        seconds = 0;
        var parts = text.Trim().Replace(',', '.').Split(':');
        if (parts.Length is < 1 or > 2 || !double.TryParse(parts[^1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out seconds))
            return false;
        if (parts.Length == 1)
            return true;
        if (seconds >= 60 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes))
            return false;
        seconds += minutes * 60;
        return true;
    }

    /// <summary>Plain text: notes from the sheets contain "%", which must not be read as a format.</summary>
    public static void Text(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
    }

    public static void Wrapped(string text)
    {
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
    }

    public static void Header(string text)
    {
        ImGui.Spacing();
        Text(Soon, text);
        ImGui.Separator();
    }

    public static void Tip(string text)
    {
        if (!ImGui.IsItemHovered())
            return;
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(Px(420));
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }
}
