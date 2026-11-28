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

/// <summary>Доступ к приватным членам Fabricator и поиск подходящего фабрикатора.</summary>
public static class FabricatorUtil
{
    private const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;
    public static readonly MethodInfo? StartMethod = typeof(Fabricator).GetMethod("StartFabricating", Flags);
    private static readonly FieldInfo? RecipesField = typeof(Fabricator).GetField("fabricationRecipes", Flags);
    private static readonly FieldInfo? AmountRemainingField = typeof(Fabricator).GetField("amountRemaining", Flags);

    /// <summary>
    /// Сколько штук сделать за один запуск. Фабрикатор сам повторяет цикл, пока amountRemaining &gt; 0 и хватает ингредиентов
    /// (ровно так же сервер ставит его, когда игрок жмёт кнопку в окне фабрикатора).
    /// </summary>
    public static bool TrySetAmountRemaining(Fabricator fab, int amount)
    {
        if (AmountRemainingField == null) { return false; }
        AmountRemainingField.SetValue(fab, amount);
        return true;
    }

    private static readonly IDebugConsole Console = PluginServiceProvider.GetService<IDebugConsole>();

    /// <summary>Пишет в консоль F3; префикс с именем мода добавляет игра.</summary>
    public static void Log(string text) => Console.NewMessage(text, Color.Cyan);

    public static IEnumerable<FabricationRecipe> GetRecipes(Fabricator fab) =>
        RecipesField?.GetValue(fab) is ImmutableDictionary<uint, FabricationRecipe> d
            ? d.Values
            : Enumerable.Empty<FabricationRecipe>();

    public static FabricationRecipe? FindRecipe(Fabricator fab, Identifier item) =>
        GetRecipes(fab).FirstOrDefault(r => r.TargetItemPrefabIdentifier == item);

    /// <summary>Ближайший к боту фабрикатор, у которого есть рецепт (на той же подлодке в приоритете).</summary>
    public static Fabricator? FindFabricator(Character character, Identifier item) =>
        Item.ItemList
            .Select(i => i.GetComponent<Fabricator>())
            .Where(f => f != null && FindRecipe(f, item) != null)
            .OrderBy(f => f!.Item.Submarine == character.Submarine ? 0 : 1)
            .ThenBy(f => Vector2.DistanceSquared(f!.Item.WorldPosition, character.WorldPosition))
            .FirstOrDefault();
}
