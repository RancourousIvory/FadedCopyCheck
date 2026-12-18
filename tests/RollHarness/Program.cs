// Usage: RollHarness [sqpack dir]  — exits 1 if any check fails.
using System;
using System.Linq;
using System.Collections.Generic;
using FadedCopyCheck;
using Lumina;
using Lumina.Excel.Sheets;

var sqpack = args.Length > 0 ? args[0] : @"C:\Program Files (x86)\SquareEnix\FINAL FANTASY XIV - A Realm Reborn\game\sqpack";
var gd = new GameData(sqpack);
var items = gd.GetExcelSheet<Item>()!;
var index = new RollIndex(gd.Excel);
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}"); if (!ok) failures++; }

// English names are only the yardstick here; the index itself never looks at names.
var named = items.Where(i => i.Name.ExtractText().StartsWith("Faded Copy of ", StringComparison.Ordinal)).Select(i => i.RowId).ToHashSet();
var mapped = index.ByCopy.Keys.ToHashSet();
Check(named.SetEquals(mapped), $"index holds exactly the {named.Count} 'Faded Copy of' items (got {mapped.Count}; extra: {string.Join(", ", mapped.Except(named).Select(id => items.GetRow(id).Name.ExtractText()))}; missing: {string.Join(", ", named.Except(mapped).Select(id => items.GetRow(id).Name.ExtractText()))})");

var mismatched = index.ByCopy.Where(kv => kv.Value.Count == 0 || kv.Value.Any(r => r.OrchestrionId == 0)).ToList();
Check(mismatched.Count == 0, "every copy maps to at least one roll with an Orchestrion id");

var horde = items.First(i => i.Name.ExtractText() == "Faded Copy of Revenge of the Horde");
var hr = index.ByCopy[horde.RowId];
Check(hr.Count == 1 && hr[0].Song == "Revenge of the Horde" && hr[0].CopiesNeeded == 1, $"Revenge of the Horde -> {string.Join(", ", hr)}");

var stoa = items.First(i => i.Name.ExtractText() == "Faded Copy of the Jade Stoa");
Check(index.ByCopy[stoa.RowId].Count == 2, $"Jade Stoa makes two rolls: {string.Join(", ", index.ByCopy[stoa.RowId].Select(r => r.Song))}");

var hc = hr[0].Craft;
string Mats(Craft c) => string.Join(", ", c.Materials.Select(m => $"{m.Amount}x {m.Name} [{m.Kind}{(m.VendorPrice > 0 ? $", vendor {m.VendorPrice}" : "")}{(m.CraftedBy.Length > 0 ? $", {m.CraftedBy}" : "")}]"));
Check(hc.Job == "ALC" && hc.Level == 60 && hc.BookId != 0, $"Horde recipe: {hc.Job} {hc.Level}, {hc.Stars} stars, book '{hc.Book}'");
Check(hc.Materials.Any(m => m.Kind == MaterialKind.BlankRoll && m.Name == "Blank Grade 3 Orchestrion Roll" && m.CraftedBy == "CRP 60" && m.VendorPrice == 0)
      && hc.Materials.Any(m => m.Kind == MaterialKind.Ink && m.Name == "Enchanted Aurum Regis Ink" && m.VendorPrice > 0)
      && hc.Materials.Count(m => m.Kind == MaterialKind.Crystal) == 2
      && hc.Materials.Count(m => m.Kind == MaterialKind.FadedCopy) == 1, "Horde materials: " + Mats(hc));
var answers = items.First(i => i.Name.ExtractText() == "Faded Copy of Answers");
var ac = index.ByCopy[answers.RowId][0].Craft;
Check(ac.Materials.Count(m => m.Kind == MaterialKind.FadedCopy) == 3, "Answers takes three copies: " + Mats(ac));
var every = index.ByCopy.Values.SelectMany(l => l).ToList();
Check(every.All(r => r.Craft.Materials.Count(m => m.Kind == MaterialKind.BlankRoll) == 1 && r.Craft.Materials.Count(m => m.Kind == MaterialKind.Ink) == 1 && r.Craft.Level > 0),
      "every roll recipe has one blank roll, one ink and a level");
Console.WriteLine("Inks: " + string.Join("; ", every.SelectMany(r => r.Craft.Materials).Where(m => m.Kind == MaterialKind.Ink).DistinctBy(m => m.ItemId).Select(m => $"{m.Name} ({(m.VendorPrice > 0 ? $"vendor {m.VendorPrice}" : m.CraftedBy)})")));

// Planner on made-up holdings.
uint Id(string name) => items.First(i => i.Name.ExtractText() == name).RowId;
var stoaId = Id("Faded Copy of the Jade Stoa"); var thunder = Id("Faded Copy of Thunderer");
var raven = Id("Faded Copy of Rise of the White Raven"); var answersId = Id("Faded Copy of Answers");
var blank3 = Id("Blank Grade 3 Orchestrion Roll"); var aurum = Id("Enchanted Aurum Regis Ink"); var pall = Id("Enchanted Palladium Ink");

// 2 Horde copies (1 is spare), 1 Stoa copy (two unlearned rolls, only one can be made), 1 blank roll on hand.
var holding = new Dictionary<uint, int> { [horde.RowId] = 2, [stoaId] = 1, [blank3] = 1 };
var p1 = new Planner(index, id => holding.GetValueOrDefault(id), _ => false);
Check(p1.Crafts.Count == 2 && p1.Crafts.Any(c => c.Roll.Song == "Revenge of the Horde"), $"plan 1 crafts: {string.Join(", ", p1.Crafts.Select(c => c.Roll.Song))}");
Check(p1.Spare.SequenceEqual(new[] { (horde.RowId, 1) }), $"plan 1 spare: {string.Join(", ", p1.Spare)}");
var b3 = p1.Materials.Single(m => m.Material.ItemId == blank3);
Check(b3.Need == 2 && b3.Have == 1 && b3.ToBuy == 1, $"plan 1 blank grade 3: need {b3.Need} have {b3.Have} buy {b3.ToBuy}");
Check(p1.Materials.Single(m => m.Material.ItemId == aurum).Need == 1 && p1.Materials.Single(m => m.Material.ItemId == pall).Need == 1, "plan 1 inks: 1 Aurum Regis, 1 Palladium");
Check(p1.Materials.All(m => m.Material.Kind != MaterialKind.Crystal), "no crystals in the shopping list");

// Horde learned: its copies are all spare and nothing is needed for them.
var p2 = new Planner(index, id => holding.GetValueOrDefault(id), r => r.Song == "Revenge of the Horde");
Check(p2.Crafts.Count == 1 && p2.Spare.Any(s => s.CopyId == horde.RowId && s.Count == 2), "plan 2: learned Horde -> 2 spare copies, 1 craft");

// Answers needs Thunderer + Raven + Answers; Thunderer and Raven go to their own rolls first.
var h3 = new Dictionary<uint, int> { [thunder] = 2, [raven] = 2, [answersId] = 1 };
var p3 = new Planner(index, id => h3.GetValueOrDefault(id), _ => false);
Check(p3.Crafts.Select(c => c.Roll.Song).OrderBy(x => x).SequenceEqual(new[] { "Answers", "Rise of the White Raven", "Thunderer" }) && p3.Spare.Count == 0,
      $"plan 3: own rolls then Answers: {string.Join(", ", p3.Crafts.Select(c => c.Roll.Song))}");
var h4 = new Dictionary<uint, int> { [thunder] = 1, [answersId] = 1 };
var p4 = new Planner(index, id => h4.GetValueOrDefault(id), _ => false);
Check(p4.Blocked.Count == 1 && p4.Blocked[0].Roll.Song == "Answers" && p4.Blocked[0].Missing.Count == 2,
      $"plan 4: Answers waits on {string.Join(", ", p4.Blocked.SelectMany(b => b.Missing).Select(id => items.GetRow(id).Name.ExtractText()))}");

// Thunderer's own roll learned, Answers waiting on Raven: the Thunderer and Answers copies are kept, not spare.
var p5 = new Planner(index, id => h4.GetValueOrDefault(id), r => r.Song == "Thunderer");
Check(p5.Blocked.Count == 1 && p5.Spare.Count == 0 && p5.Kept.Sum(k => k.Count) == 2,
      $"plan 5: copies for a waiting Answers are kept (kept {string.Join(", ", p5.Kept)}; spare {string.Join(", ", p5.Spare)})");

Console.WriteLine();
foreach (var (id, rolls) in index.ByCopy.Where(kv => kv.Value.Count > 1 || kv.Value[0].CopiesNeeded > 1).OrderBy(kv => kv.Key))
    Console.WriteLine($"  {items.GetRow(id).Name.ExtractText()}: {string.Join(" | ", rolls.Select(r => $"{r.Song} [orch {r.OrchestrionId}, {r.CopiesNeeded} copies]"))}");
Console.WriteLine(failures == 0 ? "\nAll checks passed." : $"\n{failures} check(s) failed.");
return failures == 0 ? 0 : 1;
