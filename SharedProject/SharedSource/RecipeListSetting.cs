#nullable enable
using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace BotFabricate;

/// <summary>
/// Список рецептов для меню приказа: хранится как "id1,id2,...".
/// Менять может только хост (владелец) или клиент с правом ManageSettings; значение синхронизируется всем.
/// </summary>
public class RecipeListSetting : BaseSetting<string>
{
    public const int MaxLength = 4000;

    public RecipeListSetting(Identifier identifier) : base(identifier, "")
    {
        SyncMode = SettingSyncMode.ServerAuthority;
        ShowInUI = true;
        IsAllowedToSet = (_, client) =>
            client == null || client.IsOwner || client.HasPermission(ClientPermissions.ManageSettings);
    }

    public override void Load(XElement element)
    {
        Value = element.GetAttributeString("value", DefaultValue);
        OrderOptionsPatcher.Apply(Value);
    }

    public override void Save(XElement element) => element.SetAttributeValue("value", Value);

    public override void WriteMessage(IWriteMessage writeMessage) => writeMessage.WriteString(Value);

    public override void ReadMessage(IReadMessage readMessage)
    {
        var text = readMessage.ReadString();
        Value = text.Length > MaxLength ? text.Substring(0, MaxLength) : text;
        OrderOptionsPatcher.Apply(Value); // клиент применяет список, пришедший от сервера
    }

    public override void Set(string newValue)
    {
        string before = Value;
        base.Set(newValue);
        if (Value != before) { OrderOptionsPatcher.Apply(Value); }
    }

    public override void ResetToDefault()
    {
        base.ResetToDefault();
        OrderOptionsPatcher.Apply(Value);
    }

#if CLIENT
    private GUIListBox? list;
    private GUITextBlock? counter;
    private List<string> pending = new();
    private string lastSynced = "\u0000"; // заведомо не равно PendingValue — заставит синхронизироваться

    public override void CreateUI()
    {
        MainUI = new GUIFrame(new RectTransform((1.0f, 0.8f), null), style: null);
        var vertical = new GUILayoutGroup(new RectTransform(Vector2.One, MainUI.RectTransform), isHorizontal: false)
        {
            RelativeSpacing = 0.01f
        };

        new GUITextBlock(new RectTransform((1.0f, 0.06f), vertical.RectTransform), "Fabricate order: recipes in the menu");
        var search = new GUITextBox(new RectTransform((1.0f, 0.07f), vertical.RectTransform), "");
        list = new GUIListBox(new RectTransform((1.0f, 0.80f), vertical.RectTransform));
        counter = new GUITextBlock(new RectTransform((1.0f, 0.05f), vertical.RectTransform), "");

        foreach (var c in OrderOptionsPatcher.GetCandidates())
        {
            string id = c.Id.Value;
            new GUITickBox(new RectTransform((1.0f, 0.08f), list.Content.RectTransform) { MinSize = new Point(0, 24) }, c.Name)
            {
                UserData = id,
                OnSelected = tb =>
                {
                    if (tb.Selected) { if (!pending.Contains(id)) { pending.Add(id); } }
                    else { pending.Remove(id); }
                    PendingValue = string.Join(",", pending);
                    lastSynced = PendingValue;
                    return true;
                }
            };
        }

        search.OnTextChanged += (_, text) =>
        {
            foreach (var child in list.Content.Children)
            {
                var name = (child as GUITickBox)?.Text.Value ?? "";
                child.Visible = string.IsNullOrWhiteSpace(text) || name.Contains(text, System.StringComparison.CurrentCultureIgnoreCase);
            }
            return true;
        };

        MainUI.OnAddedToGUIUpdateList = _ =>
        {
            // подтянуть галочки, если PendingValue изменили снаружи (Apply/Revert/Reset/ответ сервера)
            if (PendingValue != lastSynced)
            {
                pending = OrderOptionsPatcher.Parse(PendingValue);
                foreach (var child in list.Content.Children)
                {
                    if (child is GUITickBox tb) { tb.Selected = pending.Contains((string)tb.UserData); }
                }
                lastSynced = PendingValue;
            }
            list.Enabled = CanClientEdit;
            counter.Text = $"Selected: {pending.Count}" + (CanClientEdit ? "" : " (only the host can change this)");
        };
    }
#endif
}
