using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Lumina.Excel.Sheets;

namespace FadedCopyCheck;

/// <summary>/fadedcopy window: a shopping list for the copies you hold, and every faded copy's learned status.</summary>
public sealed class MainWindow : Window
{
    private static readonly Vector4 Green = new(0.45f, 0.85f, 0.45f, 1);
    private static readonly Vector4 Red = new(1f, 0.45f, 0.45f, 1);
    private static readonly Vector4 Amber = new(1f, 0.75f, 0.3f, 1);
    private static readonly Vector4 Grey = new(0.62f, 0.62f, 0.62f, 1);

    private readonly Plugin plugin;
    private readonly (uint Id, string Name)[] copies;
    private readonly Dictionary<uint, string> copyNames;
    private bool onlyNotLearned;
    private string filter = "";

    private Planner? plan;
    private DateTime scannedAt;
    private string scanSource = "";

    public MainWindow(Plugin plugin) : base("Faded Copy Check###FadedCopyCheckMain")
    {
        this.plugin = plugin;
        var items = Plugin.DataManager.GetExcelSheet<Item>();
        copies = plugin.Index.ByCopy.Keys.Select(id => (id, items.GetRow(id).Name.ExtractText())).OrderBy(c => c.Item2).ToArray();
        copyNames = copies.ToDictionary(c => c.Id, c => c.Name);
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(520, 320), MaximumSize = new Vector2(1600, 1600) };
        Size = new Vector2(700, 600);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void OnOpen() => Scan();

    /// <summary>Counts every faded copy and material once (Allagan Tools when present) and plans the crafts.</summary>
    private void Scan()
    {
        if (!Plugin.ClientState.IsLoggedIn)
        {
            plan = null;
            return;
        }
        plan = new Planner(plugin.Index, id => plugin.Stock.Get(id).Total, Plugin.IsLearned);
        scannedAt = DateTime.Now;
        scanSource = plugin.Stock.Source == "game"
            ? "Allagan Tools not found: counted your bags and opened saddlebag only."
            : $"Counts from {plugin.Stock.Source}: bags, saddlebags and retainers.";
    }

    public override void Draw()
    {
        if (!ImGui.BeginTabBar("tabs"))
            return;
        if (ImGui.BeginTabItem("Shopping list"))
        {
            DrawShopping();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("All faded copies"))
        {
            DrawAll();
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    private void DrawShopping()
    {
        if (ImGui.Button("Rescan"))
            Scan();
        ImGui.SameLine();
        if (plan == null)
        {
            ImGui.TextColored(Grey, "Log in to scan.");
            return;
        }
        ImGui.TextColored(Grey, $"{scanSource} ({scannedAt:t})");

        if (plan.Held.Count == 0)
        {
            ImGui.TextUnformatted("You don't hold any faded copies.");
            return;
        }

        var blanks = plan.Materials.Where(m => m.Material.Kind == MaterialKind.BlankRoll).Sum(m => m.Need);
        var inks = plan.Materials.Where(m => m.Material.Kind == MaterialKind.Ink).Sum(m => m.Need);
        ImGui.Spacing();
        if (plan.Crafts.Count == 0)
            ImGui.TextUnformatted("None of your faded copies make a roll you haven't learned.");
        else
        {
            ImGui.TextUnformatted($"{plan.Crafts.Count} roll{S(plan.Crafts.Count)} to craft: you need {blanks} blank orchestrion roll{S(blanks)} and {inks} ink{S(inks)}.");
            var toBuy = plan.Materials.Sum(m => m.ToBuy);
            if (toBuy == 0)
                ImGui.TextColored(Green, "You already have everything (crystals not counted).");
        }

        if (plan.Materials.Count > 0 && ImGui.BeginTable("mats", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV))
        {
            ImGui.TableSetupColumn("Material");
            ImGui.TableSetupColumn("Need", ImGuiTableColumnFlags.WidthFixed, 45);
            ImGui.TableSetupColumn("Have", ImGuiTableColumnFlags.WidthFixed, 45);
            ImGui.TableSetupColumn("Short", ImGuiTableColumnFlags.WidthFixed, 45);
            ImGui.TableSetupColumn("Where you have it / how to get it");
            ImGui.TableHeadersRow();
            foreach (var m in plan.Materials)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(m.Material.Name);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(m.Need.ToString());
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(m.Have.ToString());
                ImGui.TableNextColumn();
                ImGui.TextColored(m.ToBuy > 0 ? Red : Green, m.ToBuy.ToString());
                ImGui.TableNextColumn();
                var where = Plugin.Where(plugin.Stock.Get(m.Material.ItemId));
                if (m.ToBuy > 0)
                    ImGui.TextWrapped(where.Length > 0 ? $"{where}; {Plugin.HowToGet(m.Material)}" : Plugin.HowToGet(m.Material));
                else
                    ImGui.TextColored(Green, where);
            }
            ImGui.EndTable();
        }

        if (plan.Crafts.Count > 0 && ImGui.CollapsingHeader($"Rolls to craft ({plan.Crafts.Count})", ImGuiTreeNodeFlags.DefaultOpen))
        {
            if (ImGui.BeginTable("crafts", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV))
            {
                ImGui.TableSetupColumn("Roll");
                ImGui.TableSetupColumn("Recipe");
                ImGui.TableSetupColumn("Blank roll and ink");
                ImGui.TableHeadersRow();
                foreach (var c in plan.Crafts.OrderBy(c => c.Roll.Craft.Level).ThenBy(c => c.Roll.Song))
                {
                    var craft = c.Roll.Craft;
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(c.Roll.Song);
                    if (c.CopiesUsed.Count > 1 && ImGui.IsItemHovered())
                        ImGui.SetTooltip(string.Join("\n", c.CopiesUsed.Select(id => copyNames[id])));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted($"{craft.Job} {craft.Level}");
                    var lvl = Plugin.JobLevel(craft.JobId);
                    if (lvl >= 0 && lvl < craft.Level)
                    {
                        ImGui.SameLine();
                        ImGui.TextColored(Red, $"(you: {lvl})");
                    }
                    if (craft.BookId != 0 && !Plugin.BookLearned(craft.BookId))
                    {
                        ImGui.SameLine();
                        ImGui.TextColored(Red, $"needs {craft.Book}");
                    }
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(string.Join(", ", craft.Materials
                        .Where(m => m.Kind is MaterialKind.BlankRoll or MaterialKind.Ink)
                        .Select(m => m.Name.Replace(" Orchestrion Roll", "").Replace("Enchanted ", ""))));
                }
                ImGui.EndTable();
            }
        }

        if (plan.Blocked.Count > 0 && ImGui.CollapsingHeader($"Waiting on more copies ({plan.Blocked.Count})"))
            foreach (var b in plan.Blocked)
                ImGui.TextColored(Amber, $"{b.Roll.Song}: still need {string.Join(", ", b.Missing.Select(id => copyNames[id]))}");

        if (plan.Kept.Count > 0 && ImGui.CollapsingHeader($"Keep for those rolls ({plan.Kept.Sum(s => s.Count)}): don't sell"))
            foreach (var (id, n) in plan.Kept.OrderBy(s => copyNames[s.CopyId]))
                ImGui.TextColored(Amber, $"{copyNames[id]} x{n}  ({Plugin.Where(plugin.Stock.Get(id))})");

        if (plan.Spare.Count > 0 && ImGui.CollapsingHeader($"Spare copies ({plan.Spare.Sum(s => s.Count)}): every roll they make is learned or already planned; safe to sell"))
            foreach (var (id, n) in plan.Spare.OrderBy(s => copyNames[s.CopyId]))
            {
                var where = Plugin.Where(plugin.Stock.Get(id));
                ImGui.TextColored(Grey, $"{copyNames[id]} x{n}  ({where})");
            }
    }

    private void DrawAll()
    {
        var tip = plugin.TooltipHook;
        if (tip.ArrayIndex >= 0)
            ImGui.TextColored(Grey, $"Tooltip: string array {tip.ArrayIndex}, name field {tip.NameField}, description field {tip.DescriptionField}");
        else
            ImGui.TextColored(Grey, tip.LastIssue);

        var showCraft = plugin.Config.ShowCraft;
        if (ImGui.Checkbox("Show recipe and materials in the tooltip", ref showCraft))
        {
            plugin.Config.ShowCraft = showCraft;
            plugin.Config.Save();
        }

        ImGui.Checkbox("Only not learned", ref onlyNotLearned);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(220);
        ImGui.InputTextWithHint("##filter", "Filter", ref filter, 64);

        if (!ImGui.BeginTable("copies", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerV))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("Faded copy");
        ImGui.TableSetupColumn("Roll");
        ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthFixed, 110);
        ImGui.TableHeadersRow();
        foreach (var (id, name) in copies)
        {
            if (filter.Length > 0 && !name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                continue;
            foreach (var roll in plugin.Index.ByCopy[id])
            {
                var learned = Plugin.IsLearned(roll);
                if (onlyNotLearned && learned)
                    continue;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(name);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(roll.CopiesNeeded > 1 ? $"{roll.Song} ({roll.CopiesNeeded}-copy recipe)" : roll.Song);
                ImGui.TableNextColumn();
                ImGui.TextColored(learned ? Green : Red, learned ? Plugin.Learned : Plugin.NotLearned);
            }
        }
        ImGui.EndTable();
    }

    private static string S(int n) => n == 1 ? "" : "s";
}
