#nullable enable
using Barotrauma;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;

namespace BotFabricate;

public readonly record struct RecipeCandidate(Identifier Id, LocalizedString Name, ImmutableArray<Identifier> Stations, Sprite? Icon);

/// <summary>
/// Подменяет список опций приказов "fabricate*" на выбранные рецепты. Приказов несколько — по одному на количество
/// (x1, x5, x10, x20): сначала игрок выбирает приказ (количество), затем рецепт.
/// ВАЖНО: опция в сети передаётся индексом, поэтому на сервере и у клиентов список должен быть одинаковым
/// (он приходит одной настройкой с сервера).
/// </summary>
public static class OrderOptionsPatcher
{
    /// <summary>Идентификатор приказа → сколько штук делать.</summary>
    public static readonly ImmutableDictionary<Identifier, int> Amounts = new Dictionary<Identifier, int>
    {
        ["fabricate".ToIdentifier()] = 1,
        ["fabricate5".ToIdentifier()] = 5,
        ["fabricate10".ToIdentifier()] = 10,
        ["fabricate20".ToIdentifier()] = 20,
    }.ToImmutableDictionary();

    private static readonly Identifier[] Stations = { "fabricator".ToIdentifier(), "medicalfabricator".ToIdentifier() };
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    private sealed record Originals(
        ImmutableArray<Identifier> Options,
        ListDictionary<Identifier, LocalizedString> Names,
        ImmutableDictionary<Identifier, ImmutableArray<Identifier>>? Targets,
        ImmutableDictionary<Identifier, Sprite> Sprites);

    private static readonly Dictionary<Identifier, Originals> originals = new();

    /// <summary>Все предметы, у которых есть рецепт в обычном или медицинском фабрикаторе.</summary>
    public static List<RecipeCandidate> GetCandidates()
    {
        var result = new List<RecipeCandidate>();
        foreach (var prefab in ItemPrefab.Prefabs)
        {
            var stations = prefab.FabricationRecipes.Values
                .SelectMany(r => r.SuitableFabricatorIdentifiers)
                .Where(s => Stations.Contains(s))
                .Distinct().ToImmutableArray();
            if (stations.IsEmpty) { continue; }
#if CLIENT
            Sprite? icon = prefab.InventoryIcon ?? prefab.Sprite;
#else
            Sprite? icon = prefab.Sprite;
#endif
            result.Add(new RecipeCandidate(prefab.Identifier, prefab.Name, stations, icon));
        }
        return result.OrderBy(c => c.Name.Value, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static List<string> Parse(string value) =>
        value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
             .Distinct().ToList();

    public static void Apply(string value)
    {
        var known = GetCandidates().ToDictionary(c => c.Id);
        foreach (var orderId in Amounts.Keys)
        {
            if (!OrderPrefab.Prefabs.ContainsKey(orderId)) { continue; }
            ApplyTo(OrderPrefab.Prefabs[orderId], value, known);
        }
    }

    private static void ApplyTo(OrderPrefab prefab, string value, Dictionary<Identifier, RecipeCandidate> known)
    {
        if (!originals.TryGetValue(prefab.Identifier, out var orig))
        {
            orig = new Originals(
                prefab.Options,
                prefab.OptionNames,
                (ImmutableDictionary<Identifier, ImmutableArray<Identifier>>?)Field("OptionTargetItems").GetValue(prefab),
                prefab.OptionSprites);
            originals[prefab.Identifier] = orig;
        }

        var chosen = Parse(value).Select(s => s.ToIdentifier()).Where(known.ContainsKey).ToList();
        if (chosen.Count == 0)
        {
            // ничего не выбрано — показываем запасные опции из Orders.xml, но с названиями и иконками предметов
            chosen = orig.Options.Where(known.ContainsKey).ToList();
        }
        if (chosen.Count == 0)
        {
            Set(prefab, "Options", orig.Options);
            Set(prefab, "AllOptions", orig.Options.Concat(prefab.HiddenOptions).ToImmutableArray());
            Set(prefab, "OptionNames", orig.Names);
            Set(prefab, "OptionTargetItems", orig.Targets);
            Set(prefab, "OptionSprites", orig.Sprites);
            return;
        }

        var options = chosen.ToImmutableArray();
        var names = chosen.Select(id => known[id].Name).ToList();
        var targets = chosen.ToImmutableDictionary(id => id, id => known[id].Stations);
        // ВАЖНО: узел опции в радиальном меню рисуется ТОЛЬКО если у опции есть иконка (название — лишь в подсказке),
        // поэтому для каждого рецепта берём иконку самого предмета.
        var sprites = chosen.Where(id => known[id].Icon != null)
                            .ToImmutableDictionary(id => id, id => known[id].Icon!);

        Set(prefab, "Options", options);
        Set(prefab, "AllOptions", options.Concat(prefab.HiddenOptions).ToImmutableArray());
        Set(prefab, "OptionNames", new ListDictionary<Identifier, LocalizedString>(names, options.Length, i => options[i]));
        Set(prefab, "OptionTargetItems", targets);
        Set(prefab, "OptionSprites", sprites);
    }

    private static FieldInfo Field(string name) =>
        typeof(OrderPrefab).GetField(name, Flags) ?? throw new MissingFieldException(nameof(OrderPrefab), name);

    private static void Set(OrderPrefab prefab, string field, object? value) => Field(field).SetValue(prefab, value);
}
