using System;
using System.Collections.Generic;
using Dalamud.Configuration;

namespace FadedCopyCheck;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>Show the recipe and where the materials are, below the learned line.</summary>
    public bool ShowCraft { get; set; } = true;

    /// <summary>The string array ItemDetail used last time (27 on 2026-12-09); searched first. -1 = unknown.</summary>
    public int TooltipArray { get; set; } = 27;

    /// <summary>Retainer names by retainer id, remembered from the last time the game listed them.</summary>
    public Dictionary<ulong, string> RetainerNames { get; set; } = new();

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
