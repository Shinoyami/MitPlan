using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using MitPlan.Core;
using MitPlan.Game;
using MitPlan.Ui;

namespace MitPlan;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/mitplan";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commands;
    private readonly IFramework framework;
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private readonly IObjectTable objects;

    private readonly Configuration config;
    private readonly Session session;
    private readonly CombatWatcher watcher;
    private readonly Speaker speaker;
    private readonly WindowSystem windows = new("MitPlan");
    private readonly MainWindow main;
    private readonly SetupWindow setup;
    private readonly Overlay overlay;
    private readonly ICallGateProvider<string, bool> import;
    private readonly Downloads downloads = new();
    private readonly PullRecorder recorder;
    private readonly IClientState clientState;
    private readonly IChatGui chat;
    private uint duty, job, remembered;

    public Plugin(IDalamudPluginInterface pluginInterface, ICommandManager commands, IFramework framework, ICondition condition, IClientState clientState, IObjectTable objects,
        IDutyState dutyState, IChatGui chat, IDataManager data, ITextureProvider textures, IGameInteropProvider interop, IPluginLog log)
    {
        (this.pluginInterface, this.commands, this.framework, this.data, this.log, this.objects) = (pluginInterface, commands, framework, data, log, objects);
        (this.clientState, this.chat) = (clientState, chat);
        config = LoadConfig();
        session = new Session(config, Save, log);
        speaker = new Speaker(log);
        var icons = new Icons(textures, data);
        overlay = new Overlay(session, config, icons, speaker, Cooldown.Of, Save);
        watcher = new CombatWatcher(session, config, framework, condition, objects, dutyState, chat, data, interop, log);
        recorder = new PullRecorder(config, session, watcher, framework, condition, objects, dutyState, data, log, Path.Combine(pluginInterface.ConfigDirectory.FullName, "pulls"), () => Duty(CurrentCfc));
        main = new MainWindow(session, config, overlay, icons, Save, downloads, recorder, () => Duty(CurrentCfc), FindDuties, Duty);
        setup = new SetupWindow(session, objects);
        windows.AddWindow(main);
        windows.AddWindow(setup);
        windows.AddWindow(main.Timeline);

        import = pluginInterface.GetIpcProvider<string, bool>("MitPlan.ImportFightJson");
        import.RegisterFunc(ImportRecording);
        commands.AddHandler(Command, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open MitPlan. \"/mitplan p\" chooses job and role, \"/mitplan tl\" shows or hides the mechanic timeline, \"/mitplan log\" starts or stops logging.",
        });
        pluginInterface.UiBuilder.Draw += Draw;
        pluginInterface.UiBuilder.OpenMainUi += OpenMain;
        pluginInterface.UiBuilder.OpenConfigUi += OpenMain;
        framework.Update += WatchDuty;
        clientState.CfPop += OnDutyPop;
    }

    private static unsafe uint CurrentCfc => GameMain.Instance()->CurrentContentFinderConditionId;

    public void Dispose()
    {
        clientState.CfPop -= OnDutyPop;
        framework.Update -= WatchDuty;
        pluginInterface.UiBuilder.OpenConfigUi -= OpenMain;
        pluginInterface.UiBuilder.OpenMainUi -= OpenMain;
        pluginInterface.UiBuilder.Draw -= Draw;
        commands.RemoveHandler(Command);
        import.UnregisterFunc();
        recorder.Dispose();
        watcher.Dispose();
        windows.RemoveAllWindows();
        downloads.Dispose();
        speaker.Dispose();
    }

    private void Draw()
    {
        windows.Draw();
        overlay.Draw();
    }

    private void OpenMain() => main.IsOpen = true;

    /// <summary>The queue popped: the duty is known before anybody is inside.</summary>
    private void OnDutyPop(ContentFinderCondition row)
    {
        if (row.RowId != 0 && row.TerritoryType.RowId != 0)
            Remember(row);
    }

    /// <summary>Saves the duty for the list in "My Plans", also while logging is off.</summary>
    private void Remember(ContentFinderCondition row)
    {
        var here = Describe(row);
        if (here.Name.Length == 0 || config.SeenDuties.FirstOrDefault() == here)
            return;
        var first = config.SeenDuties.RemoveAll(x => x.Cfc == here.Cfc) == 0;
        config.SeenDuties.Insert(0, here);
        Save();
        // Only for players who are making something of it, not in every dungeon.
        if (first && config.Logging && session.ForDuty(here.Cfc) is null)
            chat.Print($"Saved {here.Name} (ID {here.Cfc}). To add your mit sheet, open /mitplan, Mit Plan List, My Plans.", "MitPlan");
    }

    private void Save() => pluginInterface.SavePluginConfig(config);

    /// <summary>Entering a fight that has a plan selects it and asks for job and role.</summary>
    private void WatchDuty(IFramework _)
    {
        var now = CurrentCfc;
        // Wait for the character to load, so the popup can suggest the right job.
        var me = objects.LocalPlayer;
        if (now != 0 && me is null)
            return;
        if (now != 0 && now != remembered && data.GetExcelSheet<ContentFinderCondition>().GetRowOrDefault(now) is { } row)
            Remember(row);
        remembered = now;
        // Changing job inside the fight asks again.
        var myJob = now == 0 ? 0 : me!.ClassJob.RowId;
        if (now == duty && myJob == job)
            return;
        var entered = now != duty;
        (duty, job) = (now, myJob);
        if (session.ForDuty(now) is not { } plan)
        {
            setup.IsOpen = false;
            return;
        }
        // A plan picked by hand inside stays until the player leaves.
        if ((entered || session.Plan.Cfc != now) && plan.Id != session.Plan.Id)
            session.Select(plan.Id);
        if (config.PopupOnEnter)
            setup.IsOpen = true;
    }

    private void OnCommand(string command, string arguments)
    {
        switch (arguments.Trim().ToLowerInvariant())
        {
            case "p":
                if (session.ForDuty(CurrentCfc) is { } plan && session.Plan.Cfc != plan.Cfc)
                    session.Select(plan.Id);
                setup.IsOpen = true;
                break;
            case "log":
                config.Logging = !config.Logging;
                Save();
                chat.Print(config.Logging ? "Logging started." : "Logging stopped.", "MitPlan");
                break;
            case "tl":
                overlay.ToggleTimeline();
                break;
            default:
                main.Toggle();
                break;
        }
    }

    private Duty? Duty(uint cfc) => cfc != 0 && data.GetExcelSheet<ContentFinderCondition>().GetRowOrDefault(cfc) is { } row ? Describe(row) : null;

    private static Duty Describe(ContentFinderCondition row)
    {
        var name = row.Name.ExtractText();
        // The game's own list has "the Unending Coil of Bahamut" in lower case.
        return new Duty(row.RowId, row.TerritoryType.RowId, name.Length > 0 ? char.ToUpperInvariant(name[0]) + name[1..] : "", row.ClassJobLevelSync > 0 ? row.ClassJobLevelSync : 100);
    }

    /// <summary>Duties by name or id, newest first.</summary>
    private List<Duty> FindDuties(string text)
    {
        text = text.Trim();
        var id = uint.TryParse(text, out var n) ? n : 0;
        return text.Length < 2 && id == 0 ? []
            : [.. data.GetExcelSheet<ContentFinderCondition>().Where(x => x.TerritoryType.RowId != 0 && (id != 0 ? x.RowId == id || x.TerritoryType.RowId == id : x.Name.ExtractText().Contains(text, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(x => x.RowId).Take(30).Select(Describe)];
    }

    private bool ImportRecording(string json)
    {
        try
        {
            var plan = RecorderImport.Read(json, session.Book, 100);
            if (plan is null)
                return false;
            plan.Level = Duty(plan.Cfc)?.Level ?? 100;
            session.AddCustom(plan);
            main.IsOpen = true;
            return true;
        }
        catch (Exception e)
        {
            log.Error(e, "Could not import the recording");
            return false;
        }
    }

    private Configuration LoadConfig()
    {
        Configuration? loaded = null;
        var file = pluginInterface.ConfigFile;
        try
        {
            if (file.Exists && StoredVersion(file.FullName) < Configuration.CurrentVersion)
                Backup(file, "before-v2");
            else
                loaded = pluginInterface.GetPluginConfig() as Configuration;
        }
        catch (Exception e)
        {
            log.Error(e, "The settings could not be read, starting with new ones");
            Backup(file, "unreadable");
        }
        loaded ??= new Configuration();
        loaded.Clamp();
        return loaded;
    }

    private static int StoredVersion(string path)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        return json.RootElement.TryGetProperty("Version", out var v) && v.TryGetInt32(out var n) ? n : 0;
    }

    private void Backup(FileInfo file, string why)
    {
        try
        {
            if (!file.Exists)
                return;
            var target = Path.Combine(pluginInterface.ConfigDirectory.FullName, $"MitPlan.{why}.json");
            if (!File.Exists(target))
                file.CopyTo(target);
            log.Information("Kept the old settings as {Target}", target);
        }
        catch (IOException e)
        {
            log.Warning(e, "Could not back up the old settings");
        }
    }
}
