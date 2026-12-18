using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Ipc.Exceptions;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace FadedCopyCheck;

/// <summary>How many of an item you have and where.</summary>
/// <param name="Retainers">Retainer name and count, for retainers holding any.</param>
/// <param name="RetainersKnown">False when Allagan Tools can't be asked, so retainers weren't checked.</param>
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
    private static readonly uint[] AllCategories = [1, 2, 3, 4];
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(5);

    private readonly Configuration config;
    private readonly Dictionary<uint, (DateTime At, Holding Holding)> cache = new();
    private DateTime checkedAt = DateTime.MinValue;
    private HashSet<ulong>? retainerIds;
    private DateTime namesCheckedAt = DateTime.MinValue;

    private const string TooOld = "Allagan Tools is too old (update it)";

    /// <summary>Why retainers can't be counted, or empty when Allagan Tools answers.</summary>
    public string Problem { get; private set; } = "";

    public Stock(Configuration config) => this.config = config;

    public Holding Get(uint itemId)
    {
        var now = DateTime.UtcNow;
        if (cache.TryGetValue(itemId, out var hit) && now - hit.At < CacheFor)
            return hit.Holding;
        RememberRetainerNames(now);
        var holding = FromAllagan(itemId, now) ?? FromGame(itemId);
        cache[itemId] = (now, holding);
        return holding;
    }

    /// <summary>Forgets every cached count, so the next ask is fresh (Rescan, logout).</summary>
    public void Clear()
    {
        cache.Clear();
        checkedAt = DateTime.MinValue;
        retainerIds = null;
    }

    private Holding? FromAllagan(uint itemId, DateTime now)
    {
        if (now - checkedAt >= CacheFor)
        {
            checkedAt = now;
            retainerIds = OwnedRetainers();
        }
        if (retainerIds == null)
            return null;
        try
        {
            var counts = Plugin.PluginInterface.GetIpcSubscriber<uint, bool, uint[], bool, Dictionary<ulong, uint>>("AllaganTools.GetItemCountsByCharacter");
            // Most items are held nowhere: one call settles those, and only held items need the split by place.
            var anywhere = counts.InvokeFunc(itemId, false, AllCategories, false);
            Problem = ""; // only a count that worked clears it, so a lasting problem is logged once
            if (anywhere.Values.All(n => n == 0))
                return new Holding(0, 0, [], true);

            var me = Plugin.PlayerState.ContentId;
            int Mine(uint[] categories) =>
                (int)counts.InvokeFunc(itemId, true, categories, false).Where(kv => kv.Key == me).Sum(kv => kv.Value);
            var owned = retainerIds;
            var retainers = counts.InvokeFunc(itemId, false, RetainerCategories, false)
                .Where(kv => kv.Value > 0 && owned.Contains(kv.Key))
                .Select(kv => (config.RetainerNames.GetValueOrDefault(kv.Key, "a retainer"), (int)kv.Value))
                .OrderByDescending(r => r.Item2)
                .ToList();
            return new Holding(Mine(BagCategories), Mine(SaddleCategories), retainers, true);
        }
        catch (Exception e)
        {
            retainerIds = null; // don't ask again for every other item; the next check is in a few seconds
            SetProblem(e is IpcNotReadyError ? TooOld : "Allagan Tools returned an error", e);
            return null;
        }
    }

    /// <summary>The active character's retainer ids, or null (with <see cref="Problem"/> set) when Allagan Tools can't be asked.</summary>
    private HashSet<ulong>? OwnedRetainers()
    {
        var pi = Plugin.PluginInterface;
        try
        {
            if (!pi.GetIpcSubscriber<bool>("AllaganTools.IsInitialized").InvokeFunc())
            {
                SetProblem("Allagan Tools is still loading");
                return null;
            }
        }
        catch (Exception e)
        {
            SetProblem(e is IpcNotReadyError ? "Allagan Tools not found" : "Allagan Tools returned an error", e);
            return null;
        }
        try
        {
            return pi.GetIpcSubscriber<bool, HashSet<ulong>>("AllaganTools.GetCharactersOwnedByActive").InvokeFunc(false);
        }
        catch (Exception e)
        {
            SetProblem(e is IpcNotReadyError ? TooOld : "Allagan Tools returned an error", e);
            return null;
        }
    }

    private void SetProblem(string problem, Exception? e = null)
    {
        if (Problem != problem)
            Plugin.Log.Information($"Faded Copy Check: {problem}; counting bags only{(e == null ? "" : $" ({e.GetType().Name}: {e.Message})")}");
        Problem = problem;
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
