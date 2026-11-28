#nullable enable
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Plugins;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;

namespace BotFabricate;

public class FabricateObjectiveFactory : IOrderObjectiveFactory
{
    public AIObjective? CreateObjectiveFromOrder(AIObjectiveManager objectiveManager, Order order, Character character, float priorityModifier)
    {
        if (order.Identifier != "fabricate") { return null; }

        // Barotrauma may not resolve TargetItemComponent for this order.
        // Fall back to the target Item and retrieve its Fabricator component directly.
        Fabricator? fab = order.TargetItemComponent as Fabricator
            ?? (order.TargetEntity as Item)?.GetComponent<Fabricator>();

        if (fab == null) { return null; }

        return new AIObjectiveFabricate(fab, order.Option, character, objectiveManager, priorityModifier);
    }
}

public class AIObjectiveFabricate : AIObjective
{
    public override Identifier Identifier { get; set; } = "fabricateitem".ToIdentifier();
    protected override bool AllowInFriendlySubs => true;

    // StartFabricating and fabricationRecipes are private in vanilla; use reflection.
    private static readonly BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly MethodInfo StartMethod = typeof(Fabricator).GetMethod("StartFabricating", Flags)!;
    private static readonly FieldInfo RecipesField = typeof(Fabricator).GetField("fabricationRecipes", Flags)!;

    private readonly Fabricator fab;
    private readonly FabricationRecipe? recipe;
    private AIObjectiveGoTo? gotoObjective;
    private bool started;
    private float timeout = 180f;

    public AIObjectiveFabricate(Fabricator fab, Identifier recipeItem, Character character, AIObjectiveManager manager, float priorityModifier = 1)
        : base(character, manager, priorityModifier)
    {
        this.fab = fab;
        var recipes = (ImmutableDictionary<uint, FabricationRecipe>)RecipesField.GetValue(fab)!;
        recipe = recipes.Values.FirstOrDefault(r => r.TargetItemPrefabIdentifier == recipeItem);
    }

    protected override void Act(float deltaTime)
    {
        timeout -= deltaTime;
        if (recipe == null || timeout <= 0) { Abandon = true; return; }
        if (subObjectives.Any()) { return; }
        if (started) { return; } // Wait for fabrication to finish.

        if (!character.CanInteractWith(fab.Item))
        {
            TryAddSubObjective(ref gotoObjective,
                constructor: () => new AIObjectiveGoTo(fab.Item, character, objectiveManager, priorityModifier: PriorityModifier),
                onAbandon: () => Abandon = true);
            return;
        }

        // The fabricator can take ingredients from its input slot, linked containers,
        // and the bot's inventory.
        character.SelectedItem = fab.Item;
        StartMethod.Invoke(fab, new object?[] { recipe, character, true });
        started = fab.IsActive;
        if (!started) { Abandon = true; } // Missing ingredients, power, or output space.
    }

    protected override bool CheckObjectiveState() => started && !fab.IsActive;
}
