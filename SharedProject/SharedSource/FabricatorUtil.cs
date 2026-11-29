#nullable enable
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;

namespace BotFabricate;

/// <summary>Доступ к приватным членам Fabricator, поиск фабрикатора и ящика для готовых предметов.</summary>
public static class FabricatorUtil
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;
    public static readonly MethodInfo? StartMethod = typeof(Fabricator).GetMethod("StartFabricating", Flags);
    private static readonly FieldInfo? RecipesField = typeof(Fabricator).GetField("fabricationRecipes", Flags);
    private static readonly FieldInfo? AmountRemainingField = typeof(Fabricator).GetField("amountRemaining", Flags);

    private static readonly IDebugConsole Console = PluginServiceProvider.GetService<IDebugConsole>();

    /// <summary>Пишет в консоль F3; префикс с именем мода добавляет игра.</summary>
    public static void Log(string text) => Console.NewMessage(text, Color.Cyan);

    /// <summary>
    /// Сколько штук сделать за один запуск. Фабрикатор сам повторяет цикл, пока amountRemaining &gt; 0 и хватает ингредиентов
    /// (ровно так же сервер ставит его, когда игрок жмёт кнопку в окне фабрикатора).
    /// </summary>
    public static bool TrySetAmountRemaining(Fabricator fab, int amount)
    {
        if (AmountRemainingField == null) { return false; }
        fab.AmountToFabricate = amount; // ползунок в окне тоже покажет число (значение ограничено игрой 1..99)
        AmountRemainingField.SetValue(fab, fab.AmountToFabricate);
        return true;
    }

    public static IEnumerable<FabricationRecipe> GetRecipes(Fabricator fab) =>
        RecipesField?.GetValue(fab) is ImmutableDictionary<uint, FabricationRecipe> d
            ? d.Values
            : Enumerable.Empty<FabricationRecipe>();

    public static FabricationRecipe? FindRecipe(Fabricator fab, Identifier item) =>
        GetRecipes(fab).FirstOrDefault(r => r.TargetItemPrefabIdentifier == item);

    /// <summary>Фабрикатор стоит на подлодке игрока (а не на аванпосте/станции, не на вражеской или диком судне).</summary>
    public static bool IsOnPlayerSub(Fabricator fab, Character character) =>
        fab.Item.Submarine is { } sub && sub.Info != null && sub.Info.IsPlayer && sub.TeamID == character.TeamID;

    /// <summary>Ближайший к боту фабрикатор с нужным рецептом — только на подлодке игрока.</summary>
    public static Fabricator? FindFabricator(Character character, Identifier item) =>
        Item.ItemList
            .Select(i => i.GetComponent<Fabricator>())
            .Where(f => f != null && IsOnPlayerSub(f, character) && FindRecipe(f, item) != null)
            .OrderBy(f => f!.Item.Submarine == character.Submarine ? 0 : 1)
            .ThenBy(f => Vector2.DistanceSquared(f!.Item.WorldPosition, character.WorldPosition))
            .FirstOrDefault();

    /// <summary>
    /// Ящик, привязанный к фабрикатору в редакторе подлодки (тот же список, откуда фабрикатор берёт ингредиенты),
    /// в который помещается предмет.
    /// </summary>
    public static ItemContainer? FindLinkedContainer(Fabricator fab, Character character, Item item) =>
        fab.Item.linkedTo
            .OfType<Item>()
            .Where(i => i != fab.Item && i.GetComponent<Fabricator>() == null && i.GetComponent<Deconstructor>() == null)
            .Select(i => i.GetComponent<ItemContainer>())
            .Where(c => c != null && c.HasRequiredItems(character, addMessage: false) && c.Inventory.CanBePut(item))
            .OrderBy(c => Vector2.DistanceSquared(c!.Item.WorldPosition, character.WorldPosition))
            .FirstOrDefault();

    // ---------------------------------------------------------------- реплики бота

    /// <summary>Локализованный текст мода (ключи botfabricate.* в Content/Texts) с подстановкой [переменных].</summary>
    public static string Msg(string key, params (string name, string value)[] vars)
    {
        LocalizedString text = TextManager.Get("botfabricate." + key);
        foreach (var (name, value) in vars) { text = text.Replace(name.ToIdentifier(), value); }
        return text.Value;
    }

    /// <summary>Бот говорит фразу (пузырь над головой и чат) и дублируем её в консоль F3.</summary>
    public static void Say(Character character, string text)
    {
        Log($"{character.Name}: {text}");
        character.Speak(text, ChatMessageType.Default, 0.0f, "botfabricate".ToIdentifier(), 0.0f);
    }

    /// <summary>Чего не хватает для рецепта (приблизительно повторяет проверку фабрикатора): «Сталь ×2, Пластик ×1».</summary>
    public static string MissingIngredients(Fabricator fab, FabricationRecipe recipe, Character character)
    {
        var pool = new List<Item>();
        pool.AddRange(fab.InputContainer.Inventory.AllItems);
        foreach (var linked in fab.Item.linkedTo.OfType<Item>())
        {
            var container = linked.GetComponent<ItemContainer>();
            if (container == null || !container.HasRequiredItems(character, addMessage: false)) { continue; }
            var deconstructor = linked.GetComponent<Deconstructor>();
            if (deconstructor != null) { container = deconstructor.OutputContainer; }
            pool.AddRange(container.Inventory.AllItems);
        }
        if (character.Inventory != null) { pool.AddRange(character.Inventory.AllItems); }
        for (int i = 0; i < pool.Count; i++) // вложенные контейнеры, как в игре
        {
            var nested = pool[i].GetComponent<ItemContainer>();
            if (nested != null) { pool.AddRange(nested.Inventory.AllItems); }
        }

        var used = new HashSet<Item>();
        var missing = new List<string>();
        foreach (var req in recipe.RequiredItems.OrderBy(r => r.ItemPrefabs.Count()))
        {
            int have = 0;
            foreach (var item in pool)
            {
                if (have >= req.Amount) { break; }
                if (used.Contains(item) || !req.MatchesItem(item) || !req.IsConditionSuitable(item.ConditionPercentage)) { continue; }
                used.Add(item);
                have++;
            }
            if (have < req.Amount) { missing.Add($"{req.FirstMatchingPrefab?.Name.Value ?? "?"} ×{req.Amount - have}"); }
        }
        return string.Join(", ", missing);
    }

    /// <summary>Почему крафт не запускается / остановился — фраза для игрока.</summary>
    public static string Diagnose(Fabricator fab, FabricationRecipe recipe, Character character)
    {
        string item = recipe.TargetItem.Name.Value;
        if (fab.MissingRequiredRecipe(recipe, character)) { return Msg("norecipe", ("[item]", item)); }
        if (!fab.HasPower) { return Msg("nopower"); }
        if (fab.OutputContainer != null && !fab.OutputContainer.Inventory.CanProbablyBePut(recipe.TargetItem))
        {
            return Msg("outputfull", ("[item]", item));
        }
        string missing = MissingIngredients(fab, recipe, character);
        return missing.Length > 0 ? Msg("missing", ("[list]", missing)) : Msg("unknown");
    }
}
