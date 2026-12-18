using System;
using System.Collections.Generic;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Memory;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace FadedCopyCheck;

/// <summary>
/// Appends the learned status to the ItemDetail tooltip. The string array and field indexes ItemDetail uses move between
/// game versions, so they are found at run time: the first time a faded copy is hovered, every string array is searched
/// for the one holding that item's name and description.
/// </summary>
public sealed unsafe class Tooltip : IDisposable
{
    private readonly Plugin plugin;
    private readonly Dictionary<uint, (string Name, string Description)> copyText = new();
    private readonly Dictionary<string, uint> copyByName = new(StringComparer.Ordinal);
    private bool warnedNotFound;
    private bool warnedCraft;
    private string lastError = "";

    /// <summary>A few tries in a row cover HoveredItem lagging behind the tooltip; after that, wait before searching again.</summary>
    private const int TriesBeforeWaiting = 3;
    private static readonly TimeSpan SearchWait = TimeSpan.FromSeconds(5);
    private int failedSearches;
    private DateTime searchAfter = DateTime.MinValue;

    /// <summary>Where ItemDetail keeps the name and description; -1 until found.</summary>
    public int ArrayIndex { get; private set; } = -1;
    public int NameField { get; private set; } = -1;
    public int DescriptionField { get; private set; } = -1;
    public string LastIssue { get; private set; } = "Hover a faded copy to set up the tooltip.";

    public Tooltip(Plugin plugin)
    {
        this.plugin = plugin;
        var items = Plugin.DataManager.GetExcelSheet<Item>();
        foreach (var id in plugin.Index.ByCopy.Keys)
        {
            var item = items.GetRow(id);
            var name = item.Name.ExtractText();
            copyText[id] = (name, item.Description.ExtractText());
            copyByName[name] = id;
        }
        Plugin.AddonLifecycle.RegisterListener(AddonEvent.PreRequestedUpdate, "ItemDetail", OnRequestedUpdate);
    }

    public void Dispose() =>
        Plugin.AddonLifecycle.UnregisterListener(AddonEvent.PreRequestedUpdate, "ItemDetail", OnRequestedUpdate);

    private void OnRequestedUpdate(AddonEvent type, AddonArgs args)
    {
        try
        {
            if (args is not AddonRequestedUpdateArgs update || update.StringArrayData == 0)
                return;
            var arrays = (StringArrayData**)update.StringArrayData;
            var count = ArrayCount();

            var copyId = HoveredCopy();
            if (ArrayIndex < 0)
            {
                if (copyId == 0 || DateTime.UtcNow < searchAfter)
                    return;
                Locate(arrays, count, copyId);
                if (ArrayIndex < 0)
                    return;
            }

            var strings = ArrayIndex < count ? arrays[ArrayIndex] : null;
            if (strings == null || strings->Size <= Math.Max(NameField, DescriptionField))
                return;

            // The tooltip's own name field is the authority on which item this is; HoveredItem can lag behind.
            var shownName = Read(strings, NameField).TextValue;
            if (!copyByName.TryGetValue(shownName.Trim(), out var shownCopy))
            {
                shownCopy = 0;
                foreach (var (name, id) in copyByName)
                    if (shownName.Contains(name, StringComparison.Ordinal)) { shownCopy = id; break; }
            }
            if (shownCopy == 0)
                return;

            var description = Read(strings, DescriptionField);
            if (description.Payloads.Count == 0)
                return; // unreadable or empty: don't overwrite the game's text
            if (description.TextValue.Contains(Plugin.Learned, StringComparison.Ordinal)
                || description.TextValue.Contains(Plugin.NotLearned, StringComparison.Ordinal))
                return; // already added on an earlier pass

            var builder = new SeStringBuilder().Append(description).Append("\n\n");
            plugin.AppendStatus(builder, plugin.Index.ByCopy[shownCopy]);
            if (plugin.Config.ShowCraft)
            {
                // Built separately so a problem here still leaves the learned line in place.
                var craft = new SeStringBuilder();
                try
                {
                    plugin.AppendCraft(craft, shownCopy, plugin.Index.ByCopy[shownCopy]);
                    builder.Append(craft.Build());
                }
                catch (Exception e)
                {
                    if (!warnedCraft)
                    {
                        warnedCraft = true;
                        Plugin.Log.Error(e, "Faded Copy Check: could not add the recipe lines");
                    }
                }
            }
            strings->SetValue(DescriptionField, builder.Build().EncodeWithNullTerminator(), false, true, false);
        }
        catch (Exception e)
        {
            LastIssue = $"Error: {e.Message}";
            if (lastError == e.Message)
                return; // this runs for every item hovered: log each problem once
            lastError = e.Message;
            Plugin.Log.Error(e, "Faded Copy Check: could not add the tooltip line");
        }
    }

    private uint HoveredCopy()
    {
        var id = (uint)(Plugin.GameGui.HoveredItem % 500_000); // strip HQ (+1,000,000) and collectable (+500,000)
        return copyText.ContainsKey(id) ? id : 0;
    }

    private static int ArrayCount()
    {
        var module = RaptureAtkModule.Instance();
        return module == null ? 0 : module->AtkArrayDataHolder.StringArrayCount;
    }

    private void Locate(StringArrayData** arrays, int count, uint copyId)
    {
        var (name, description) = copyText[copyId];
        var descStart = description.Length > 24 ? description[..24] : description;
        var remembered = plugin.Config.TooltipArray;
        var order = new List<int>();
        if (remembered >= 0 && remembered < count)
            order.Add(remembered);
        for (var a = 0; a < count; a++)
            if (a != remembered)
                order.Add(a);
        foreach (var a in order)
        {
            var arr = arrays[a];
            if (arr == null || arr->Size < 2 || arr->Size > 400)
                continue;
            int nameField = -1, descField = -1;
            for (var f = 0; f < arr->Size; f++)
            {
                var text = Read(arr, f).TextValue;
                if (text.Length == 0)
                    continue;
                if (nameField < 0 && text.Contains(name, StringComparison.Ordinal))
                    nameField = f;
                else if (descField < 0 && descStart.Length > 0 && text.Contains(descStart, StringComparison.Ordinal))
                    descField = f;
            }
            if (nameField >= 0 && descField >= 0)
            {
                (ArrayIndex, NameField, DescriptionField) = (a, nameField, descField);
                LastIssue = "";
                if (plugin.Config.TooltipArray != a)
                {
                    plugin.Config.TooltipArray = a;
                    plugin.Config.Save();
                }
                Plugin.Log.Information($"Faded Copy Check: ItemDetail text is in string array {a} (name field {nameField}, description field {descField})");
                return;
            }
        }
        if (++failedSearches >= TriesBeforeWaiting)
        {
            failedSearches = 0;
            searchAfter = DateTime.UtcNow + SearchWait;
        }
        LastIssue = $"Couldn't find the tooltip text for {name} in {count} string arrays.";
        if (!warnedNotFound)
        {
            warnedNotFound = true;
            Plugin.Log.Warning($"Faded Copy Check: {LastIssue}");
        }
    }

    /// <summary>Some arrays hold strings Dalamud's parser can't read; treat those as empty rather than failing.</summary>
    private static SeString Read(StringArrayData* arr, int field)
    {
        byte* p = arr->StringArray[field];
        if (p == null)
            return new SeString();
        try
        {
            return MemoryHelper.ReadSeStringNullTerminated((nint)p);
        }
        catch (Exception)
        {
            return new SeString();
        }
    }
}
