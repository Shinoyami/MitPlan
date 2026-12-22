using System.Collections.Generic;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;
using MitPlan.Core;

namespace MitPlan.Game;

public sealed class Icons(ITextureProvider textures, IDataManager data)
{
    private readonly Dictionary<uint, uint> iconOf = [];

    public ImTextureID Of(Skill skill) => OfAction(skill.ActionId);

    public ImTextureID OfAction(uint action)
    {
        if (!iconOf.TryGetValue(action, out var icon))
            iconOf[action] = icon = data.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRowOrDefault(action)?.Icon ?? 0;
        return textures.GetFromGameIcon(new GameIconLookup(icon)).GetWrapOrEmpty().Handle;
    }
}
