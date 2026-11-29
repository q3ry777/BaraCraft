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
            // не возвращаем null (игра пишет красную ошибку в консоль) — бот просто сообщает причину
            string name = ItemPrefab.Prefabs.TryGet(order.Option, out var prefab) ? prefab.Name.Value : order.Option.Value;
            return new AIObjectiveFabricateRefusal(FabricatorUtil.Msg("nofabricator", ("[item]", name)), character, objectiveManager, priorityModifier);
        }
        FabricatorUtil.Log($"order accepted: {character.Name} -> {amount} x '{order.Option}' at {fab.Item.Name}");
        return new AIObjectiveFabricate(fab, order.Option, amount, character, objectiveManager, priorityModifier);
    }
}

/// <summary>Приказ, который нельзя выполнить: бот говорит причину и сразу отменяет приказ.</summary>
public class AIObjectiveFabricateRefusal : AIObjective
{
    public override Identifier Identifier { get; set; } = "fabricaterefusal".ToIdentifier();
    protected override bool AllowInFriendlySubs => true;
    private readonly string message;
    private bool said;

    public AIObjectiveFabricateRefusal(string message, Character character, AIObjectiveManager manager, float priorityModifier = 1)
        : base(character, manager, priorityModifier)
    {
        this.message = message;
    }

    protected override void Act(float deltaTime)
    {
        if (!said) { said = true; FabricatorUtil.Say(character, message); }
        Abandon = true;
    }

    protected override bool CheckObjectiveState() => false;
}

public class AIObjectiveFabricate : AIObjective
{
    public override Identifier Identifier { get; set; } = "fabricateitem".ToIdentifier();
    protected override bool AllowInFriendlySubs => true;

    private enum Phase { Craft, Wait, Deposit }

    private readonly Fabricator fab;
    private readonly FabricationRecipe? recipe;
    private readonly int amount;

    private Phase phase = Phase.Craft;
    private AIObjectiveGoTo? gotoObjective;
    private AIObjectiveGoTo? depositGoto;
    private bool finished;
    private bool loggedWalking;

    private int produced;            // сколько штук сделано за всё время приказа
    private int cycleBefore;         // сколько таких предметов уже лежало в выходном слоте перед запуском порции
    private int cycles;              // защита от бесконечного цикла
    private string? lastContainerName;
    private float timeout = 180f;    // на дорогу и запуск (обновляется для каждой порции)
    private float depositTimeout = 60f;
    private float noPowerTime;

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

    private int CountProduct() =>
        fab.OutputContainer?.Inventory.AllItems.Count(i => i.Prefab == recipe!.TargetItem) ?? 0;

    protected override void Act(float deltaTime)
    {
        if (recipe == null) { FabricatorUtil.Log("recipe not found, abandoning"); Abandon = true; return; }

        switch (phase)
        {
            case Phase.Craft: CraftStep(deltaTime); break;
            case Phase.Wait: WaitStep(deltaTime); break;
            case Phase.Deposit: DepositStep(deltaTime); break;
        }
    }

    /// <summary>Дойти до фабрикатора и запустить очередную порцию (сколько осталось сделать).</summary>
    private void CraftStep(float deltaTime)
    {
        timeout -= deltaTime;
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

        // Количество порции — сколько ещё осталось сделать; серия идёт средствами самого фабрикатора.
        int remaining = amount - produced;
        if (!FabricatorUtil.TrySetAmountRemaining(fab, remaining)) { FabricatorUtil.Log("amountRemaining not found, crafting 1 item"); }

        // Выбираем фабрикатор так же, как это делает ванильная цель, — тогда он учитывает инвентарь бота как источник ингредиентов.
        character.SelectedCharacter = null;
        if (character.SelectedItem != fab.Item && character.SelectedSecondaryItem != fab.Item)
        {
            fab.Item.TryInteract(character, forceSelectKey: true);
            if (character.SelectedItem != fab.Item) { character.SelectedItem = fab.Item; }
        }

        cycleBefore = CountProduct();
        FabricatorUtil.StartMethod.Invoke(fab, new object?[] { recipe, character, true });
        if (fab.IsActive)
        {
            FabricatorUtil.Log($"started: {remaining} x '{recipe!.TargetItemPrefabIdentifier}'");
            noPowerTime = 0;
            phase = Phase.Wait;
        }
        else
        {
            // не запустилось: нет ингредиентов / питания / места / рецепта
            Finish(FabricatorUtil.Diagnose(fab, recipe!, character));
        }
    }

    /// <summary>Ждём конца порции. Фабрикатор останавливается, когда всё сделано, кончились ингредиенты или заполнился выходной слот.</summary>
    private void WaitStep(float deltaTime)
    {
        if (fab.IsActive)
        {
            // сторож: без питания крафт не движется — не стоим вечно
            noPowerTime = fab.HasPower ? 0 : noPowerTime + deltaTime;
            if (noPowerTime > 20)
            {
                FabricatorUtil.Say(character, FabricatorUtil.Msg("nopower"));
                Abandon = true;
            }
            return;
        }

        produced += System.Math.Max(0, CountProduct() - cycleBefore);
        depositTimeout = 60f;
        phase = Phase.Deposit;
    }

    /// <summary>Переложить готовые предметы из выходного слота в ящик, привязанный к фабрикатору; затем следующая порция или финиш.</summary>
    private void DepositStep(float deltaTime)
    {
        depositTimeout -= deltaTime;
        if (depositTimeout <= 0)
        {
            FabricatorUtil.Log("could not reach the linked container in time, items stay in the output slot");
            AfterDeposit();
            return;
        }

        var items = fab.OutputContainer?.Inventory.AllItems.Where(i => i.Prefab == recipe!.TargetItem).Distinct().ToList() ?? new List<Item>();
        if (items.Count == 0) { AfterDeposit(); return; }

        var target = FabricatorUtil.FindLinkedContainer(fab, character, items[0]);
        if (target == null)
        {
            FabricatorUtil.Log("no linked container with free space — items stay in the fabricator's output slot");
            AfterDeposit();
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
                    AfterDeposit();
                });
            return;
        }

        int moved = 0;
        foreach (var item in items)
        {
            var container = FabricatorUtil.FindLinkedContainer(fab, character, item);
            if (container == null) { break; }
            if (container.Inventory.TryPutItem(item, character)) { moved++; lastContainerName = container.Item.Name; }
        }
        FabricatorUtil.Log($"moved {moved} of {items.Count} item(s) to {target.Item.Name}");
        AfterDeposit();
    }

    private void AfterDeposit()
    {
        if (produced >= amount) { Finish(null); return; }
        if (++cycles >= 30) { Finish(FabricatorUtil.Msg("unknown")); return; }
        timeout = 180f;
        phase = Phase.Craft; // докручиваем: ещё одна порция (если ингредиенты есть, а слот освободился)
    }

    /// <summary>Итог: что сделано, где лежит и (если не всё) почему.</summary>
    private void Finish(string? reason)
    {
        string item = recipe!.TargetItem.Name.Value;
        string text;
        if (produced >= amount) { text = FabricatorUtil.Msg("done", ("[done]", produced.ToString()), ("[item]", item)); }
        else if (produced > 0)
        {
            text = FabricatorUtil.Msg("partial", ("[done]", produced.ToString()), ("[amount]", amount.ToString()), ("[item]", item));
            if (!string.IsNullOrEmpty(reason)) { text += " " + reason; }
        }
        else { text = reason ?? FabricatorUtil.Msg("unknown"); }

        if (produced > 0)
        {
            int left = CountProduct();
            if (left > 0) { text += " " + FabricatorUtil.Msg("leftinslot"); }
            else if (lastContainerName != null) { text += " " + FabricatorUtil.Msg("stored", ("[container]", lastContainerName)); }
        }

        FabricatorUtil.Say(character, text);
        finished = true;
        if (character.SelectedItem == fab.Item) { character.SelectedItem = null; }

        // Игра снимает приказ из очереди только по событию Abandoned (Completed подписан лишь у ванильных приказов),
        // поэтому в конце «отменяем» цель — так приказ снимается, и его можно выдать заново из списка экипажа.
        Abandon = true;
    }

    protected override bool CheckObjectiveState() => finished;
}
