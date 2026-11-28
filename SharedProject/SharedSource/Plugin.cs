#nullable enable
using Barotrauma;
using Barotrauma.Plugins;

namespace BotFabricate;

public partial class Plugin : IBarotraumaPlugin
{
    private static readonly IAIObjectiveRegistrar AIObjectiveRegistrar =
        PluginServiceProvider.GetService<IAIObjectiveRegistrar>();
    private static readonly ISettingsService Settings =
        PluginServiceProvider.GetService<ISettingsService>();

    public static RecipeListSetting? RecipeList { get; private set; }

    public void Init()
    {
        AIObjectiveRegistrar.RegisterObjectiveFactory(new FabricateObjectiveFactory());
        RecipeList = new RecipeListSetting("fabricaterecipes".ToIdentifier());
        Settings.RegisterSetting(RecipeList);

        InitProjectSpecific();
    }

    public partial void InitProjectSpecific();

    // Настройки грузятся ПОСЛЕ этого вызова (там же применяется сохранённый список) — здесь значение по умолчанию.
    public void OnContentLoaded() => OrderOptionsPatcher.Apply(RecipeList?.Value ?? "");

    public void Dispose() { }
}
