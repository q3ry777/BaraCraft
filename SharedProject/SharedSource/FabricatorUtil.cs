#nullable enable
using Barotrauma;
using Barotrauma.Items.Components;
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
}
