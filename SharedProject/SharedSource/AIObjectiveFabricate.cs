#nullable enable
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Plugins;
using System.Linq;

namespace BotFabricate;

public class FabricateObjectiveFactory : IOrderObjectiveFactory
{
    public AIObjective? CreateObjectiveFromOrder(AIObjectiveManager objectiveManager, Order order, Character character, float priorityModifier)
    {
        if (order.Identifier != "fabricate") { return null; }

        // Цель приказа может быть не задана или быть не тем фабрикатором (обычный/медицинский) —
        // тогда берём любой фабрикатор с нужным рецептом, ближайший к боту.
        var fab = order.TargetItemComponent as Fabricator
                  ?? (order.TargetEntity as Item)?.GetComponent<Fabricator>();
        if (fab == null || FabricatorUtil.FindRecipe(fab, order.Option) == null)
        {
            fab = FabricatorUtil.FindFabricator(character, order.Option);
        }
        if (fab == null)
        {
            FabricatorUtil.Log($"no fabricator with recipe '{order.Option}' found (target: {order.TargetItemComponent?.GetType().Name ?? "none"})");
            return null;
        }
        FabricatorUtil.Log($"order accepted: {character.Name} -> '{order.Option}' at {fab.Item.Name}");
        return new AIObjectiveFabricate(fab, order.Option, character, objectiveManager, priorityModifier);
    }
}

public class AIObjectiveFabricate : AIObjective
{
    public override Identifier Identifier { get; set; } = "fabricateitem".ToIdentifier();
    protected override bool AllowInFriendlySubs => true;

    private readonly Fabricator fab;
    private readonly FabricationRecipe? recipe;
    private AIObjectiveGoTo? gotoObjective;
    private bool started;
    private float timeout = 180f;

    public AIObjectiveFabricate(Fabricator fab, Identifier recipeItem, Character character, AIObjectiveManager manager, float priorityModifier = 1)
        : base(character, manager, priorityModifier)
    {
        this.fab = fab;
        recipe = FabricatorUtil.FindRecipe(fab, recipeItem);
    }

    protected override void Act(float deltaTime)
    {
        if (!started) { timeout -= deltaTime; } // таймаут — только на дорогу и запуск, а не на сам крафт
        if (recipe == null) { FabricatorUtil.Log("recipe not found, abandoning"); Abandon = true; return; }
        if (timeout <= 0) { FabricatorUtil.Log("timed out, abandoning"); Abandon = true; return; }
        if (subObjectives.Any()) { return; }
        if (started) { return; } // Wait for fabrication to finish.

        if (!character.CanInteractWith(fab.Item))
        {
            TryAddSubObjective(ref gotoObjective,
                constructor: () => new AIObjectiveGoTo(fab.Item, character, objectiveManager, priorityModifier: PriorityModifier),
                onAbandon: () => Abandon = true);
            return;
        }

        if (FabricatorUtil.StartMethod == null)
        {
            FabricatorUtil.Log("Fabricator.StartFabricating not found (game version changed?)");
            Abandon = true;
            return;
        }

        // Количество берём из ползунка в окне фабрикатора (его задаёт игрок; значение синхронизируется с сервером).
        int amount = fab.AmountToFabricate;
        if (!FabricatorUtil.TrySetAmountRemaining(fab, amount)) { amount = 1; }

        // с выбранным фабрикатором он берёт ингредиенты и из инвентаря бота, и из связанных шкафов
        character.SelectedItem = fab.Item;
        FabricatorUtil.StartMethod.Invoke(fab, new object?[] { recipe, character, true });
        started = fab.IsActive;
        if (started) { FabricatorUtil.Log($"started: {amount} x '{recipe.TargetItemPrefabIdentifier}'"); }
        if (!started)
        {
            FabricatorUtil.Log("crafting did not start (missing ingredients / no power / output slot full)");
            Abandon = true;
        }
    }

    protected override bool CheckObjectiveState() => started && !fab.IsActive;
}
