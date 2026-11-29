#nullable enable
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Plugins;
using System.Collections.Generic;
using System.Linq;

namespace BotFabricate;

public class FabricateObjectiveFactory : IOrderObjectiveFactory
{
    public AIObjective? CreateObjectiveFromOrder(AIObjectiveManager objectiveManager, Order order, Character character, float priorityModifier)
    {
        // приказы fabricate, fabricate5, fabricate10, fabricate20 — количество зашито в идентификаторе приказа
        if (!OrderOptionsPatcher.Amounts.TryGetValue(order.Identifier, out int amount)) { return null; }

        // Только фабрикаторы на подлодке игрока: целью приказа может оказаться фабрикатор станции — его игнорируем.
        // Если цель не задана/не подходит (нет рецепта, не та подлодка), берём ближайший подходящий.
        var fab = order.TargetItemComponent as Fabricator
                  ?? (order.TargetEntity as Item)?.GetComponent<Fabricator>();
        if (fab == null || !FabricatorUtil.IsOnPlayerSub(fab, character) || FabricatorUtil.FindRecipe(fab, order.Option) == null)
        {
            fab = FabricatorUtil.FindFabricator(character, order.Option);
        }
        if (fab == null)
        {
            FabricatorUtil.Log($"no fabricator with recipe '{order.Option}' found on the player's submarine");
            return null;
        }
        FabricatorUtil.Log($"order accepted: {character.Name} -> {amount} x '{order.Option}' at {fab.Item.Name}");
        return new AIObjectiveFabricate(fab, order.Option, amount, character, objectiveManager, priorityModifier);
    }
}

public class AIObjectiveFabricate : AIObjective
{
    public override Identifier Identifier { get; set; } = "fabricateitem".ToIdentifier();
    protected override bool AllowInFriendlySubs => true;

    private readonly Fabricator fab;
    private readonly FabricationRecipe? recipe;
    private readonly int amount;
    private AIObjectiveGoTo? gotoObjective;
    private AIObjectiveGoTo? depositGoto;
    private bool started;
    private bool depositDone;
    private bool loggedWalking;
    private float timeout = 180f;
    private float depositTimeout = 60f;

    public AIObjectiveFabricate(Fabricator fab, Identifier recipeItem, int amount, Character character, AIObjectiveManager manager, float priorityModifier = 1)
        : base(character, manager, priorityModifier)
    {
        this.fab = fab;
        this.amount = amount;
        recipe = FabricatorUtil.FindRecipe(fab, recipeItem);
    }

    // Та же проверка, что и в ванильных AIObjectiveOperateItem / внутри AIObjectiveGoTo.
    // Если проверки расходятся, бот "доходит", но считает, что взаимодействовать нельзя, и зацикливается на месте.
    private bool CanInteract(Item item) => character.CanInteractWith(item, out _, checkLinked: false, allowHiddenItems: true);

    private AIObjectiveGoTo CreateGoTo(Item target) =>
        new AIObjectiveGoTo(target, character, objectiveManager, minimumCloseEnoughDistance: 50)
        {
            DialogueIdentifier = AIObjectiveGoTo.DialogCannotReachTarget,
            TargetName = target.Name,
            endNodeFilter = AIObjectiveGetItem.CreateEndNodeFilter(target),
            requiredCondition = () => CanInteract(target)
        };

    protected override void Act(float deltaTime)
    {
        if (recipe == null) { FabricatorUtil.Log("recipe not found, abandoning"); Abandon = true; return; }

        if (started)
        {
            if (fab.IsActive) { return; } // ждём окончания крафта (таймаут на него не распространяется)
            DepositStep(deltaTime);
            return;
        }

        timeout -= deltaTime; // таймаут — только на дорогу и запуск
        if (timeout <= 0) { FabricatorUtil.Log("timed out before crafting started, abandoning"); Abandon = true; return; }

        if (!CanInteract(fab.Item) || character.IsClimbing)
        {
            if (!loggedWalking) { loggedWalking = true; FabricatorUtil.Log($"{character.Name} is walking to {fab.Item.Name}"); }
            TryAddSubObjective(ref gotoObjective,
                () => CreateGoTo(fab.Item),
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

        // Количество серии задаёт сам приказ (x1/x5/x10/x20).
        if (!FabricatorUtil.TrySetAmountRemaining(fab, amount)) { FabricatorUtil.Log("amountRemaining not found, crafting 1 item"); }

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
        else
        {
            FabricatorUtil.Log("crafting did not start (missing ingredients / no power / output slot full)");
            Abandon = true;
        }
    }

    /// <summary>После крафта: переложить готовые предметы из выходного слота в ящик, привязанный к фабрикатору.</summary>
    private void DepositStep(float deltaTime)
    {
        depositTimeout -= deltaTime;
        if (depositTimeout <= 0) { FabricatorUtil.Log("could not reach the linked container in time, items stay in the output slot"); FinishDeposit(); return; }

        var items = fab.OutputContainer?.Inventory.AllItems.Distinct().ToList() ?? new List<Item>();
        if (items.Count == 0) { FinishDeposit(); return; }

        var target = FabricatorUtil.FindLinkedContainer(fab, character, items[0]);
        if (target == null)
        {
            FabricatorUtil.Log("no linked container with free space — items stay in the fabricator's output slot");
            FinishDeposit();
            return;
        }

        if (!CanInteract(target.Item))
        {
            TryAddSubObjective(ref depositGoto,
                () => CreateGoTo(target.Item),
                onCompleted: () => RemoveSubObjective(ref depositGoto),
                onAbandon: () =>
                {
                    FabricatorUtil.Log($"{character.Name} cannot reach {target.Item.Name}, items stay in the output slot");
                    FinishDeposit();
                });
            return;
        }

        int moved = 0;
        foreach (var item in items)
        {
            var container = FabricatorUtil.FindLinkedContainer(fab, character, item);
            if (container == null) { break; }
            if (container.Inventory.TryPutItem(item, character)) { moved++; }
        }
        FabricatorUtil.Log($"moved {moved} of {items.Count} item(s) to {target.Item.Name}");
        FinishDeposit();
    }

    private void FinishDeposit()
    {
        depositDone = true;
        if (character.SelectedItem == fab.Item) { character.SelectedItem = null; }
    }

    protected override bool CheckObjectiveState() => started && !fab.IsActive && depositDone;
}
