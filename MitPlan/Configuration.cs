using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Configuration;
using MitPlan.Core;
using MitPlan.Game;

namespace MitPlan;

public enum AlertAudio { Off, Sound, SpeakSkill, SpeakCustom }

/// <summary>An uploaded plan: the player's own copy of it, and what was written about it.</summary>
public sealed class UploadedPlan
{
    public string Plan { get; set; } = "";
    public string About { get; set; } = "";
}

public sealed class Configuration : IPluginConfiguration
{
    public const int CurrentVersion = 20;
    public int Version { get; set; } = CurrentVersion;

    public string Job { get; set; } = "WAR";
    public string Slot { get; set; } = "MT";
    public string CoTank { get; set; } = "DRK";
    public string PlanId { get; set; } = "dmu";

    /// <summary>Changes to official plans from before 2.5, by plan id. They become plans of the player's own on the first start.</summary>
    public Dictionary<string, PlanEdits> Edits { get; set; } = [];
    public List<PlanData> CustomPlans { get; set; } = [];
    /// <summary>The player's own plan that goes before the official one, by duty.</summary>
    public Dictionary<uint, string> Priority { get; set; } = [];
    /// <summary>The plan last picked for each duty. It comes back on the next visit if there is no official plan.</summary>
    public Dictionary<uint, string> Chosen { get; set; } = [];

    /// <summary>The name shown with plans the player uploads. Empty to upload without one.</summary>
    public string UploadName { get; set; } = "";
    /// <summary>A random secret that stands for this player in the community list, so that nobody needs a login. Whoever has it can change the player's uploads.</summary>
    public string CommunityKey { get; set; } = "";
    /// <summary>What the player uploaded, by its number in the community list.</summary>
    public Dictionary<int, UploadedPlan> Uploads { get; set; } = [];
    /// <summary>The player's votes, 1 or -1, by the plan's number in the community list.</summary>
    public Dictionary<int, int> Votes { get; set; } = [];

    /// <summary>Write down what the enemies do in every pull. Only while the player wants it.</summary>
    public bool Logging { get; set; }
    /// <summary>Duties the player was in or queued for, newest first.</summary>
    public List<Duty> SeenDuties { get; set; } = [];

    public bool PopupOnEnter { get; set; } = true;
    public bool ShowOverlay { get; set; } = true;
    public bool LockOverlay { get; set; }
    public bool ShowPersonal { get; set; } = true;
    public bool ShowHealing { get; set; } = true;
    public bool HideWhenPressed { get; set; } = true;
    public bool ShowIcon { get; set; } = true;
    public bool ShowName { get; set; } = true;
    public bool ShowDescription { get; set; } = true;
    public bool ShowCountdown { get; set; } = true;
    public bool ShowNotes { get; set; } = true;
    public int UpcomingCount { get; set; } = 3;
    public float UpcomingSeconds { get; set; } = 20;
    public float MaxLead { get; set; } = 10;
    public float Linger { get; set; } = 2;
    public float IconSize { get; set; } = 36;
    public float TextScale { get; set; } = 1;
    public float Background { get; set; } = 0.7f;
    public Vector4 TextColor { get; set; } = Vector4.One;
    public AlertAudio Audio { get; set; }
    public string SpeakText { get; set; } = "Use {skill}";

    public bool ShowTimeline { get; set; }
    public float TimelineBackground { get; set; } = 0.7f;
    public int TimelineRows { get; set; } = 8;

    /// <summary>2.0.0.0 had one style instead of separate parts: 0 icon and name, 1 icon only, 2 name only. Read, never written.</summary>
    public int Style { set => (ShowIcon, ShowName) = (value != 2, value != 1); }

    /// <summary>2.0.0.0's name for <see cref="ShowDescription"/>. Read, never written.</summary>
    public bool ShowMechanic { set => ShowDescription = value; }

    public Player Player => new Player(Job, Slot, CoTank).Normalised();

    public void SetPlayer(Player player)
    {
        player = player.Normalised();
        (Job, Slot, CoTank) = (player.Job, player.Slot, player.CoTank);
    }

    public void Clamp()
    {
        Edits ??= [];
        CustomPlans ??= [];
        Priority ??= [];
        Chosen ??= [];
        UploadName ??= "";
        Uploads ??= [];
        Votes ??= [];
        foreach (var x in Uploads.Where(x => x.Value is null).ToList())
            Uploads.Remove(x.Key);
        if (CommunityKey is not { Length: 64 } || !CommunityKey.All(char.IsAsciiHexDigitLower))
            CommunityKey = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        SeenDuties ??= [];
        SeenDuties.RemoveAll(x => x is null || x.Cfc == 0);
        CustomPlans.RemoveAll(x => x is null || x.Phases is not { Count: > 0 });
        SetPlayer(new Player(Job ?? "", Slot ?? "", CoTank ?? ""));
        UpcomingCount = Math.Clamp(UpcomingCount, 0, 10);
        UpcomingSeconds = Math.Clamp(UpcomingSeconds, 5, 60);
        MaxLead = Math.Clamp(MaxLead, 3, 20);
        Linger = Math.Clamp(Linger, 0, 10);
        IconSize = Math.Clamp(IconSize, 16, 96);
        TextScale = Math.Clamp(TextScale, 0.5f, 3);
        Background = Math.Clamp(Background, 0, 1);
        TimelineBackground = Math.Clamp(TimelineBackground, 0, 1);
        TimelineRows = Math.Clamp(TimelineRows, 3, 20);
        SpeakText ??= "Use {skill}";
        if (!ShowIcon && !ShowName && !ShowDescription)
            ShowIcon = ShowName = true;
        Version = CurrentVersion;
    }
}
