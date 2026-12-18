using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Dalamud.Game.Command;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace FadedCopyCheck;

public sealed unsafe class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle AddonLifecycle { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private const string Command = "/fadedcopy";

    public const string Learned = "Already Learned";
    public const string NotLearned = "Not Learned";

    // UIForeground colours: green for learned, orange-red for not.
    private const ushort LearnedColour = 45;
    private const ushort NotLearnedColour = 14;

    public Configuration Config { get; }
    public RollIndex Index { get; }
    public Stock Stock { get; }
    public Tooltip TooltipHook { get; }

    private readonly WindowSystem windows = new("FadedCopyCheck");
    private readonly MainWindow mainWindow;

    public Plugin()
    {
        Config = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Index = new RollIndex(DataManager.Excel);
        Stock = new Stock(Config);
        Log.Information($"Faded Copy Check: {Index.ByCopy.Count} faded copies mapped to orchestrion rolls");

        TooltipHook = new Tooltip(this);
        mainWindow = new MainWindow(this);
        windows.AddWindow(mainWindow);
        PluginInterface.UiBuilder.Draw += windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi += OpenWindow;
        PluginInterface.UiBuilder.OpenConfigUi += OpenWindow;
        ClientState.Login += OnLogin;
        ClientState.Logout += OnLogout;

        CommandManager.AddHandler(Command, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open the faded copy list. \"/fadedcopy inv\" prints the copies in your inventory and saddlebags to chat.",
        });
    }

    public void Dispose()
    {
        CommandManager.RemoveHandler(Command);
        PluginInterface.UiBuilder.Draw -= windows.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= OpenWindow;
        PluginInterface.UiBuilder.OpenConfigUi -= OpenWindow;
        ClientState.Login -= OnLogin;
        ClientState.Logout -= OnLogout;
        windows.RemoveAllWindows();
        TooltipHook.Dispose();
    }

    private void OpenWindow() => mainWindow.IsOpen = true;

    private void OnLogin()
    {
        Stock.Clear();
        mainWindow.OnLogin();
    }

    private void OnLogout(int type, int code)
    {
        Stock.Clear();
        mainWindow.OnLogout();
    }

    public void AppendStatus(SeStringBuilder b, List<Roll> rolls)
    {
        if (rolls.Count == 1)
        {
            b.AddText("Orchestrion roll: ");
            AppendLearned(b, rolls[0]);
            return;
        }
        b.AddText("Orchestrion rolls this can make:");
        foreach (var roll in rolls)
        {
            b.AddText($"\n  {roll.Song}{(roll.CopiesNeeded > 1 ? $" ({roll.CopiesNeeded}-copy recipe)" : "")}: ");
            AppendLearned(b, roll);
        }
    }

    /// <summary>
    /// The recipe and where its materials are: one block per distinct recipe (copies whose rolls share a recipe print it once).
    /// The hovered copy itself isn't listed.
    /// </summary>
    public void AppendCraft(SeStringBuilder b, uint copyId, List<Roll> rolls)
    {
        var groups = rolls.GroupBy(r => r.Craft.Signature).ToList();
        var retainersUnknown = false;
        foreach (var group in groups)
        {
            var craft = group.First().Craft;
            b.AddText(groups.Count > 1 ? $"\nCraft ({string.Join(", ", group.Select(r => r.Song))}): " : "\nCraft: ");
            b.AddText($"{craft.Job} {craft.Level}{(craft.Stars > 0 ? $" ({craft.Stars} star{(craft.Stars > 1 ? "s" : "")})" : "")}");
            var myLevel = JobLevel(craft.JobId);
            if (myLevel >= 0 && myLevel < craft.Level)
                Coloured(b, NotLearnedColour, $" - your {craft.Job} is {myLevel}");
            if (craft.BookId != 0 && !BookLearned(craft.BookId))
                Coloured(b, NotLearnedColour, $" - needs {craft.Book}");

            foreach (var m in craft.Materials.Where(m => m.Kind != MaterialKind.Crystal && m.ItemId != copyId))
            {
                var have = Stock.Get(m.ItemId);
                retainersUnknown |= !have.RetainersKnown;
                b.AddText($"\n  {(m.Amount > 1 ? $"{m.Amount}x " : "")}{m.Name}: ");
                if (have.Total >= m.Amount)
                    Coloured(b, LearnedColour, Where(have));
                else
                {
                    Coloured(b, NotLearnedColour, have.Total == 0 ? "none" : $"only {have.Total} ({Where(have)})");
                    var buy = HowToGet(m);
                    if (buy.Length > 0)
                        b.AddText($" - {buy}");
                }
            }
        }
        if (retainersUnknown)
            b.AddText($"\n  (Retainers not checked: {Stock.Problem}.)");
    }

    public static string Where(Holding h)
    {
        var parts = new List<string>();
        if (h.Bags > 0) parts.Add($"{h.Bags} in bags");
        if (h.Saddlebag > 0) parts.Add($"{h.Saddlebag} in saddlebag");
        parts.AddRange(h.Retainers.Select(r => $"{r.Count} on {r.Name}"));
        return string.Join(", ", parts);
    }

    public static string HowToGet(Material m) => m.Kind switch
    {
        MaterialKind.FadedCopy => "",
        _ when m.VendorPrice > 0 => $"buy from a vendor ({m.VendorPrice.ToString("N0", CultureInfo.InvariantCulture)} gil)",
        _ when m.CraftedBy.Length > 0 => $"craft ({m.CraftedBy}) or buy on the market board",
        _ => "buy on the market board",
    };

    private static void Coloured(SeStringBuilder b, ushort colour, string text) =>
        b.AddUiForeground(colour).AddText(text).AddUiForegroundOff();

    public static int JobLevel(uint jobId)
    {
        var job = DataManager.GetExcelSheet<ClassJob>().GetRowOrDefault(jobId);
        return job == null || !ClientState.IsLoggedIn ? -1 : PlayerState.GetClassJobLevel(job.Value);
    }

    public static bool BookLearned(uint bookId)
    {
        var ui = UIState.Instance();
        return ui != null && ui->PlayerState.IsSecretRecipeBookUnlocked(bookId);
    }

    private static void AppendLearned(SeStringBuilder b, Roll roll)
    {
        var learned = IsLearned(roll);
        b.AddUiForeground(learned ? LearnedColour : NotLearnedColour)
         .AddText(learned ? Learned : NotLearned)
         .AddUiForegroundOff();
    }

    public static bool IsLearned(Roll roll)
    {
        var ui = UIState.Instance();
        return ui != null && ui->PlayerState.IsOrchestrionRollUnlocked(roll.OrchestrionId);
    }

    private void OnCommand(string command, string arguments)
    {
        if (!arguments.Trim().Equals("inv", StringComparison.OrdinalIgnoreCase))
        {
            mainWindow.Toggle();
            return;
        }
        if (!ClientState.IsLoggedIn)
        {
            Chat.Print("Faded Copy Check: log in to check your copies.");
            return;
        }
        var items = DataManager.GetExcelSheet<Item>();
        var found = new SortedDictionary<uint, int>();
        var inv = InventoryManager.Instance();
        var containers = new[]
        {
            InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4,
            InventoryType.SaddleBag1, InventoryType.SaddleBag2, InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2,
        };
        foreach (var c in containers)
        {
            var container = inv->GetInventoryContainer(c);
            if (container == null || !container->IsLoaded)
                continue;
            for (var i = 0; i < container->Size; i++)
            {
                var slot = container->GetInventorySlot(i);
                if (slot != null && Index.ByCopy.ContainsKey(slot->ItemId))
                    found[slot->ItemId] = found.GetValueOrDefault(slot->ItemId) + (int)slot->Quantity;
            }
        }

        if (found.Count == 0)
        {
            Chat.Print("Faded Copy Check: no faded copies in your inventory or saddlebags.");
            return;
        }
        foreach (var (id, qty) in found)
        {
            var b = new SeStringBuilder().AddText($"{items.GetRow(id).Name.ExtractText()} x{qty} - ");
            AppendStatus(b, Index.ByCopy[id]);
            Chat.Print(b.Build());
        }
    }
}
