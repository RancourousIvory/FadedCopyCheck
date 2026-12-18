using System.Collections.Generic;
using System.Linq;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace FadedCopyCheck;

/// <summary>An orchestrion roll a faded copy can be crafted into.</summary>
/// <param name="ItemId">The roll's Item row.</param>
/// <param name="OrchestrionId">The Orchestrion row the roll unlocks (Item.AdditionalData).</param>
/// <param name="Song">The song name from the Orchestrion sheet, in the client language.</param>
/// <param name="CopiesNeeded">How many different faded copies the recipe takes (1 for the usual one-copy recipe).</param>
/// <param name="Craft">The recipe that makes it.</param>
public sealed record Roll(uint ItemId, uint OrchestrionId, string Song, int CopiesNeeded, Craft Craft);

/// <summary>A roll recipe: who crafts it, at what level, from what.</summary>
/// <param name="JobId">ClassJob row of the crafter (always Alchemist today).</param>
/// <param name="Job">The crafter's abbreviation, e.g. ALC.</param>
/// <param name="BookId">SecretRecipeBook row needed, 0 if none.</param>
public sealed record Craft(uint RecipeId, uint JobId, string Job, int Level, int Stars, uint BookId, string Book, IReadOnlyList<Material> Materials)
{
    /// <summary>Same level and materials: two recipes that would print the same lines.</summary>
    public string Signature => $"{JobId}/{Level}/{Stars}/{BookId}/" + string.Join(",", Materials.Select(m => $"{m.Amount}x{m.ItemId}"));
}

/// <summary>One ingredient line.</summary>
/// <param name="VendorPrice">Gil price at an NPC vendor, 0 if no gil shop sells it.</param>
/// <param name="CraftedBy">Crafter and level that make it ("CRP 60"), or empty.</param>
/// <param name="Kind">What sort of ingredient it is, for how the tooltip prints it.</param>
public sealed record Material(uint ItemId, string Name, int Amount, MaterialKind Kind, uint VendorPrice, string CraftedBy);

public enum MaterialKind { BlankRoll, Ink, Crystal, FadedCopy, Other }

/// <summary>
/// Maps each faded copy to the rolls it makes, from the game's recipes, so it works in every client language.
/// A roll recipe is any recipe whose result has the orchestrion-unlock item action. In those recipes the faded copy
/// is the ingredient in the roll's own UI category that isn't itself a roll and isn't shared by many recipes
/// (the blank rolls are in the same category but go into every roll recipe).
/// </summary>
public sealed class RollIndex
{
    /// <summary>ItemAction.Action value for "learn an orchestrion roll".</summary>
    public const uint OrchestrionAction = 25183;
    /// <summary>A real faded copy goes into at most a couple of recipes; blank rolls go into hundreds.</summary>
    private const int MaxRecipesPerCopy = 4;
    /// <summary>ItemUICategory rows: crystals/shards/clusters, and the category the inks share with other catalysts.</summary>
    private const uint CrystalCategory = 59;
    private const uint CatalystCategory = 54;

    private readonly Dictionary<uint, List<Roll>> byCopy = new();

    public IReadOnlyDictionary<uint, List<Roll>> ByCopy => byCopy;

    public RollIndex(ExcelModule excel)
    {
        var recipes = excel.GetSheet<Recipe>();
        var orchestrion = excel.GetSheet<Orchestrion>();
        var classJobs = excel.GetSheet<ClassJob>();

        var rollRecipes = recipes
            .Where(r => r.ItemResult.RowId != 0 && r.ItemResult.IsValid && IsRoll(r.ItemResult.Value))
            .ToList();
        if (rollRecipes.Count == 0)
            return;

        // An ingredient counts as a copy candidate when it sits in a roll's UI category and isn't a roll itself.
        bool Candidate(Item ing, Item result) =>
            ing.RowId != 0 && ing.ItemUICategory.RowId == result.ItemUICategory.RowId && !IsRoll(ing);

        var uses = new Dictionary<uint, int>();
        foreach (var r in rollRecipes)
            foreach (var ing in Ingredients(r).Select(p => p.Item).Where(i => Candidate(i, r.ItemResult.Value)).Distinct())
                uses[ing.RowId] = uses.GetValueOrDefault(ing.RowId) + 1;
        bool IsCopy(Item ing, Item result) => Candidate(ing, result) && uses[ing.RowId] <= MaxRecipesPerCopy;

        // An item has a vendor price only when a gil shop that some NPC opens sells it (same rule as Leve Mammet's
        // VendorIndex.Prices): a few gil shops are opened by no NPC, and nobody can buy from them.
        var opened = NpcGilShops(excel);
        var vendorItems = new HashSet<uint>();
        foreach (var shop in excel.GetSubrowSheet<GilShopItem>())
            if (opened.Contains(shop.RowId))
                foreach (var entry in shop)
                    vendorItems.Add(entry.Item.RowId);
        var madeBy = new Dictionary<uint, string>();
        foreach (var r in recipes)
            if (r.ItemResult.RowId != 0 && !madeBy.ContainsKey(r.ItemResult.RowId) && r.RecipeLevelTable.IsValid)
                madeBy[r.ItemResult.RowId] = $"{JobAbbreviation(classJobs, r)} {r.RecipeLevelTable.Value.ClassJobLevel}";

        foreach (var r in rollRecipes)
        {
            var result = r.ItemResult.Value;
            var copies = Ingredients(r).Where(p => IsCopy(p.Item, result)).Select(p => p.Item.RowId).Distinct().ToList();
            var materials = Ingredients(r).Select(p =>
            {
                var kind = IsCopy(p.Item, result) ? MaterialKind.FadedCopy
                    : p.Item.ItemUICategory.RowId == result.ItemUICategory.RowId ? MaterialKind.BlankRoll
                    : p.Item.ItemUICategory.RowId == CrystalCategory ? MaterialKind.Crystal
                    : p.Item.ItemUICategory.RowId == CatalystCategory ? MaterialKind.Ink
                    : MaterialKind.Other;
                var price = vendorItems.Contains(p.Item.RowId) ? p.Item.PriceMid : 0;
                return new Material(p.Item.RowId, p.Item.Name.ExtractText(), p.Amount, kind, price, madeBy.GetValueOrDefault(p.Item.RowId, ""));
            }).ToList();
            var level = r.RecipeLevelTable.IsValid ? r.RecipeLevelTable.Value : default;
            var book = r.SecretRecipeBook.RowId != 0 && r.SecretRecipeBook.IsValid ? r.SecretRecipeBook.Value.Name.ExtractText() : "";
            var craft = new Craft(r.RowId, JobId(r), JobAbbreviation(classJobs, r), level.ClassJobLevel, level.Stars,
                                  r.SecretRecipeBook.RowId, book, materials);

            var orchId = result.AdditionalData.RowId;
            var song = orchestrion.HasRow(orchId) ? orchestrion.GetRow(orchId).Name.ExtractText() : result.Name.ExtractText();
            foreach (var copy in copies)
            {
                if (!byCopy.TryGetValue(copy, out var list))
                    byCopy[copy] = list = new List<Roll>();
                if (list.All(x => x.ItemId != result.RowId))
                    list.Add(new Roll(result.RowId, orchId, song, copies.Count, craft));
            }
        }

        // Show the one-copy recipe(s) first, then by song name.
        foreach (var list in byCopy.Values)
            list.Sort((a, b) => a.CopiesNeeded != b.CopiesNeeded ? a.CopiesNeeded.CompareTo(b.CopiesNeeded) : string.CompareOrdinal(a.Song, b.Song));
    }

    private const uint GilShopFirst = 0x40000, GilShopLast = 0x4FFFF;
    private const uint CustomTalkFirst = 0xB0000, CustomTalkLast = 0xBFFFF;
    private const uint TopicSelectFirst = 0x320000, TopicSelectLast = 0x32FFFF;
    private const uint PreHandlerFirst = 0x360000, PreHandlerLast = 0x36FFFF;

    /// <summary>
    /// Gil shops some NPC opens: directly (ENpcData), through a menu (TopicSelect), a pre-handler (PreHandler) or a
    /// talk script (CustomTalk). A copy of the walk in Leve Mammet's VendorIndex; port fixes between the two.
    /// </summary>
    public static HashSet<uint> NpcGilShops(ExcelModule excel)
    {
        var topics = excel.GetSheet<TopicSelect>();
        var pre = excel.GetSheet<PreHandler>();
        var talk = excel.GetSheet<CustomTalk>();
        var opened = new HashSet<uint>();
        void Walk(uint data, int depth)
        {
            if (depth > 3) return;
            if (data is >= GilShopFirst and <= GilShopLast)
                opened.Add(data);
            else if (data is >= TopicSelectFirst and <= TopicSelectLast && topics.TryGetRow(data, out var ts))
                foreach (var s in ts.Shop) Walk(s.RowId, depth + 1);
            else if (data is >= PreHandlerFirst and <= PreHandlerLast && pre.TryGetRow(data, out var ph))
                Walk(ph.Target.RowId, depth + 1);
            else if (data is >= CustomTalkFirst and <= CustomTalkLast && talk.TryGetRow(data, out var ct))
                foreach (var s in ct.Script)
                    if (s.ScriptArg is >= GilShopFirst and <= GilShopLast) opened.Add(s.ScriptArg);
        }
        foreach (var npc in excel.GetSheet<ENpcBase>())
            foreach (var d in npc.ENpcData)
                if (d.RowId != 0) Walk(d.RowId, 0);
        return opened;
    }

    public static bool IsRoll(Item item) =>
        item.ItemAction.RowId != 0 && item.ItemAction.IsValid && item.ItemAction.Value.Action.RowId == OrchestrionAction;

    /// <summary>CraftType rows 0-7 are CRP..CUL, which are ClassJob rows 8-15.</summary>
    private static uint JobId(Recipe r) => r.CraftType.RowId + 8;

    private static string JobAbbreviation(ExcelSheet<ClassJob> jobs, Recipe r) =>
        jobs.HasRow(JobId(r)) ? jobs.GetRow(JobId(r)).Abbreviation.ExtractText() : "";

    private static IEnumerable<(Item Item, int Amount)> Ingredients(Recipe r) =>
        r.Ingredient.Zip(r.AmountIngredient)
            .Where(p => p.First.RowId != 0 && p.First.IsValid && p.Second > 0)
            .Select(p => (p.First.Value, (int)p.Second));
}
