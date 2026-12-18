using System;
using System.Collections.Generic;
using System.Linq;

namespace FadedCopyCheck;

/// <summary>A roll you can craft now from copies you hold.</summary>
public sealed record PlannedCraft(Roll Roll, IReadOnlyList<uint> CopiesUsed);

/// <summary>A blank roll or ink across all planned crafts.</summary>
/// <param name="Need">How many the planned crafts use.</param>
/// <param name="Have">How many you hold (bags, saddlebag, retainers).</param>
public sealed record MaterialNeed(Material Material, int Need, int Have)
{
    public int ToBuy => Math.Max(0, Need - Have);
}

/// <summary>An unlearned multi-copy roll you hold some, but not all, of the copies for.</summary>
public sealed record BlockedCraft(Roll Roll, IReadOnlyList<uint> Missing);

/// <summary>
/// Turns the faded copies you hold into the unlearned rolls they can make and the blank rolls and inks those take.
/// Each copy is used once: one-copy recipes are planned first (a copy goes to the first unlearned roll it makes,
/// a second copy of the same item to the next), then multi-copy recipes from whatever copies are left.
/// Copies left over after that only make rolls you already know (or are waiting on a multi-copy recipe) and are spare.
/// Crystals aren't counted.
/// </summary>
public sealed class Planner
{
    public IReadOnlyList<PlannedCraft> Crafts { get; }
    public IReadOnlyList<MaterialNeed> Materials { get; }
    public IReadOnlyList<BlockedCraft> Blocked { get; }
    /// <summary>
    /// Copies held that no planned craft uses and no waiting multi-copy roll needs: safe to sell.
    /// </summary>
    public IReadOnlyList<(uint CopyId, int Count)> Spare { get; }
    /// <summary>Copies held for a multi-copy roll that is still waiting on other copies: keep these.</summary>
    public IReadOnlyList<(uint CopyId, int Count)> Kept { get; }
    /// <summary>Every copy held, with how many.</summary>
    public IReadOnlyDictionary<uint, int> Held { get; }

    public Planner(RollIndex index, Func<uint, int> held, Func<Roll, bool> learned)
    {
        var have = new Dictionary<uint, int>();
        foreach (var copy in index.ByCopy.Keys)
        {
            var n = held(copy);
            if (n > 0)
                have[copy] = n;
        }
        Held = new Dictionary<uint, int>(have);

        var unlearned = index.ByCopy.Values.SelectMany(l => l)
            .DistinctBy(r => r.ItemId)
            .Where(r => !learned(r))
            .OrderBy(r => r.CopiesNeeded)
            .ThenBy(r => r.Song, StringComparer.Ordinal)
            .ToList();

        var crafts = new List<PlannedCraft>();
        var blocked = new List<BlockedCraft>();
        var kept = new Dictionary<uint, int>();
        var waiting = new List<(Roll Roll, List<uint> Copies)>();
        foreach (var roll in unlearned)
        {
            var copies = roll.Craft.Materials.Where(m => m.Kind == MaterialKind.FadedCopy).Select(m => m.ItemId).ToList();
            if (copies.All(c => have.GetValueOrDefault(c) > 0))
            {
                foreach (var c in copies)
                    have[c]--;
                crafts.Add(new PlannedCraft(roll, copies));
            }
            else
                waiting.Add((roll, copies));
        }
        // Only now reserve copies for rolls that can't be made yet, so they never take one a craftable roll needs.
        foreach (var (roll, copies) in waiting)
        {
            var missing = copies.Where(c => have.GetValueOrDefault(c) <= 0).ToList();
            if (missing.Count < copies.Count)
            {
                blocked.Add(new BlockedCraft(roll, missing));
                // The copies held toward it are kept, so they aren't listed as spare (and sold).
                foreach (var c in copies.Where(c => have.GetValueOrDefault(c) > 0))
                {
                    have[c]--;
                    kept[c] = kept.GetValueOrDefault(c) + 1;
                }
            }
        }

        Crafts = crafts;
        Blocked = blocked;
        Kept = kept.Select(kv => (kv.Key, kv.Value)).ToList();
        Spare = have.Where(kv => kv.Value > 0).Select(kv => (kv.Key, kv.Value)).ToList();
        Materials = crafts
            .SelectMany(c => c.Roll.Craft.Materials)
            .Where(m => m.Kind is MaterialKind.BlankRoll or MaterialKind.Ink or MaterialKind.Other)
            .GroupBy(m => m.ItemId)
            .Select(g => new MaterialNeed(g.First(), g.Sum(m => m.Amount), held(g.Key)))
            .OrderBy(m => m.Material.Kind)
            .ThenBy(m => m.Material.Name, StringComparer.Ordinal)
            .ToList();
    }
}
