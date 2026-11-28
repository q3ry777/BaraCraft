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
    private bool loggedWalking;
    private float timeout = 180f;

    public AIObjectiveFabricate(Fabricator fab, Identifier recipeItem, Character character, AIObjectiveManager manager, float priorityModifier = 1)
        : base(character, manager, priorityModifier)
    {
        this.fab = fab;
        recipe = FabricatorUtil.FindRecipe(fab, recipeItem);
    }

    // Та же проверка, что и в ванильных AIObjectiveOperateItem / внутри AIObjectiveGoTo.
    // Если проверки расходятся, бот "доходит", но считает, что взаимодействовать нельзя, и зацикливается на месте.
    private bool CanInteract() => character.CanInteractWith(fab.Item, out _, checkLinked: false, allowHiddenItems: true);

    protected override void Act(float deltaTime)
    {
        if (!started) { timeout -= deltaTime; } // таймаут — только на дорогу и запуск, а не на сам крафт
        if (recipe == null) { FabricatorUtil.Log("recipe not found, abandoning"); Abandon = true; return; }
        if (timeout <= 0) { FabricatorUtil.Log("timed out before crafting started, abandoning"); Abandon = true; return; }
        if (started) { return; } // ждём окончания крафта

        if (!CanInteract() || character.IsClimbing)
        {
            if (!loggedWalking) { loggedWalking = true; FabricatorUtil.Log($"{character.Name} is walking to {fab.Item.Name}"); }
            TryAddSubObjective(ref gotoObjective,
                () => new AIObjectiveGoTo(fab.Item, character, objectiveManager, minimumCloseEnoughDistance: 50)
                {
                    DialogueIdentifier = AIObjectiveGoTo.DialogCannotReachTarget,
                    TargetName = fab.Item.Name,
                    endNodeFilter = AIObjectiveGetItem.CreateEndNodeFilter(fab.Item),
                    requiredCondition = CanInteract
                },
                onCompleted: () => RemoveSubObjective(ref gotoObjective),
                onAbandon: () =>
                {
                    FabricatorUtil.Log($"{character.Name} cannot reach {fab.Item.Name}, abandoning");
                    Abandon = true;
                });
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

        // Выбираем фабрикатор так же, как это делает ванильная цель, — тогда он учитывает инвентарь бота как источник ингредиентов.
        character.SelectedCharacter = null;
        if (character.SelectedItem != fab.Item && character.SelectedSecondaryItem != fab.Item)
        {
            fab.Item.TryInteract(character, forceSelectKey: true);
            if (character.SelectedItem != fab.Item) { character.SelectedItem = fab.Item; }
        }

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
