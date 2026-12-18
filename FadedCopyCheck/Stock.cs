using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace FadedCopyCheck;

/// <summary>How many of an item you have and where.</summary>
/// <param name="Retainers">Retainer name and count, for retainers holding any.</param>
/// <param name="RetainersKnown">False when Allagan Tools isn't there to ask, so retainers weren't checked.</param>
public sealed record Holding(int Bags, int Saddlebag, IReadOnlyList<(string Name, int Count)> Retainers, bool RetainersKnown)
{
    public int Total => Bags + Saddlebag + Retainers.Sum(r => r.Count);
}

/// <summary>
/// Item counts for the tooltip. Retainers and saddlebags come from Allagan Tools (it remembers every retainer's
/// inventory); without it, only what the game has loaded now is counted: bags, and the saddlebag once opened.
/// </summary>
public sealed unsafe class Stock
{
    // Allagan Tools InventoryCategory values.
    private static readonly uint[] BagCategories = [1];       // CharacterBags
    private static readonly uint[] SaddleCategories = [2, 3]; // CharacterSaddleBags, CharacterPremiumSaddleBags
    private static readonly uint[] RetainerCategories = [4];  // RetainerBags
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(5);

    private readonly Configuration config;
    private readonly Dictionary<uint, (DateTime At, Holding Holding)> cache = new();
    private DateTime namesCheckedAt = DateTime.MinValue;

    public string Source { get; private set; } = "";

    public Stock(Configuration config) => this.config = config;

    public Holding Get(uint itemId)
    {
        var now = DateTime.UtcNow;
        if (cache.TryGetValue(itemId, out var hit) && now - hit.At < CacheFor)
            return hit.Holding;
        RememberRetainerNames(now);
        var holding = FromAllagan(itemId) ?? FromGame(itemId);
        cache[itemId] = (now, holding);
        return holding;
    }

    private Holding? FromAllagan(uint itemId)
    {
        try
        {
            var pi = Plugin.PluginInterface;
            if (!pi.GetIpcSubscriber<bool>("AllaganTools.IsInitialized").InvokeFunc())
                return null;
            var counts = pi.GetIpcSubscriber<uint, bool, uint[], bool, Dictionary<ulong, uint>>("AllaganTools.GetItemCountsByCharacter");
            var me = Plugin.PlayerState.ContentId;
            int Mine(uint[] categories) =>
                (int)counts.InvokeFunc(itemId, true, categories, false).Where(kv => kv.Key == me).Sum(kv => kv.Value);

            var retainerIds = pi.GetIpcSubscriber<bool, HashSet<ulong>>("AllaganTools.GetCharactersOwnedByActive").InvokeFunc(false);
            var retainers = counts.InvokeFunc(itemId, false, RetainerCategories, false)
                .Where(kv => kv.Value > 0 && retainerIds.Contains(kv.Key))
                .Select(kv => (config.RetainerNames.GetValueOrDefault(kv.Key, "a retainer"), (int)kv.Value))
                .OrderByDescending(r => r.Item2)
                .ToList();
            Source = "Allagan Tools";
            return new Holding(Mine(BagCategories), Mine(SaddleCategories), retainers, true);
        }
        catch (Exception e)
        {
            if (Source != "game")
                Plugin.Log.Information($"Faded Copy Check: Allagan Tools not available ({e.GetType().Name}); counting bags only");
            Source = "game";
            return null;
        }
    }

    private static Holding FromGame(uint itemId)
    {
        var inv = InventoryManager.Instance();
        if (inv == null)
            return new Holding(0, 0, [], false);
        int Count(params InventoryType[] types)
        {
            var n = 0;
            foreach (var t in types)
            {
                var c = inv->GetInventoryContainer(t);
                if (c == null || !c->IsLoaded)
                    continue;
                for (var i = 0; i < c->Size; i++)
                {
                    var slot = c->GetInventorySlot(i);
                    if (slot != null && slot->ItemId == itemId)
                        n += (int)slot->Quantity;
                }
            }
            return n;
        }
        return new Holding(
            Count(InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4),
            Count(InventoryType.SaddleBag1, InventoryType.SaddleBag2, InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2),
            [], false);
    }

    /// <summary>The game only lists retainers after a summoning bell; keep the names for later sessions.</summary>
    private void RememberRetainerNames(DateTime now)
    {
        if (now - namesCheckedAt < TimeSpan.FromSeconds(30))
            return;
        namesCheckedAt = now;
        var rm = RetainerManager.Instance();
        if (rm == null)
            return;
        var changed = false;
        foreach (ref var r in rm->Retainers)
        {
            if (r.RetainerId == 0)
                continue;
            var name = r.NameString;
            if (name.Length > 0 && config.RetainerNames.GetValueOrDefault(r.RetainerId) != name)
            {
                config.RetainerNames[r.RetainerId] = name;
                changed = true;
            }
        }
        if (changed)
            config.Save();
    }
}
