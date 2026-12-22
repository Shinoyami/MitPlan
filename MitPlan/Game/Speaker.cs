using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Dalamud.Plugin.Services;

namespace MitPlan.Game;

/// <summary>Reads callouts aloud with the Windows voice, one after another, off the game thread.</summary>
public sealed partial class Speaker : IDisposable
{
    private readonly BlockingCollection<string> queue = new(8);
    private readonly IPluginLog log;
    private Thread? thread;

    public Speaker(IPluginLog log) => this.log = log;

    public static void Beep() => MessageBeep(0x30);

    public void Say(string text)
    {
        if (thread == null)
        {
            thread = new Thread(Run) { IsBackground = true, Name = "MitPlan voice" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        queue.TryAdd(text);
    }

    public void Dispose()
    {
        queue.CompleteAdding();
        // The voice may be mid-word; the plugin cannot unload while its thread still runs.
        thread?.Join(3000);
        queue.Dispose();
    }

    private void Run()
    {
        object? voice = null;
        try
        {
            if (Type.GetTypeFromProgID("SAPI.SpVoice") is not { } type)
                return;
            voice = Activator.CreateInstance(type);
            foreach (var text in queue.GetConsumingEnumerable())
                if (!queue.IsAddingCompleted)
                    type.InvokeMember("Speak", BindingFlags.InvokeMethod, null, voice, [text, 0]);
        }
        catch (Exception e)
        {
            log.Warning(e, "The Windows voice is not available");
        }
        finally
        {
            if (voice != null && Marshal.IsComObject(voice))
                Marshal.FinalReleaseComObject(voice);
        }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MessageBeep(uint type);
}
